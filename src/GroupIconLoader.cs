using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Threading;
using UiTimer = System.Windows.Forms.Timer;

internal sealed class GroupIconLoader : IDisposable
{
    internal sealed class Request
    {
        internal WeakReference<GroupWindow> Owner;
        internal Action<string, Bitmap> DesktopResult;
        internal string Path;
        internal int Pixels;
        internal Bitmap Image;
        internal bool Retried;
    }

    private const int Capacity = 128;
    private readonly BlockingCollection<Request> work = new BlockingCollection<Request>(Capacity);
    private readonly List<Request> completed = new List<Request>();
    private readonly HashSet<WeakReference<GroupWindow>> deferred = new HashSet<WeakReference<GroupWindow>>();
    private readonly UiTimer timer = new UiTimer { Interval = 32 };
    private readonly Func<string, int, Bitmap> read;
    private Thread worker;
    private readonly int maxWorkers;
    private int running;
    private System.Windows.Forms.WindowsFormsSynchronizationContext ui;
    private int outstanding;
    private volatile bool disposed;

    internal GroupIconLoader() : this(ShellIcons.ReadBitmap,
        Environment.ProcessorCount >= 8 ? 4 : Math.Min(3, Environment.ProcessorCount)) { }

    internal GroupIconLoader(Func<string, int, Bitmap> read, int maxWorkers = 1)
    {
        this.read = read;
        this.maxWorkers = maxWorkers;
        timer.Tick += delegate { Publish(); };
    }

    internal Request TryRequest(WeakReference<GroupWindow> owner, string path, int pixels)
    {
        if (disposed) return null;
        if (outstanding == Capacity)
        {
            deferred.Add(owner);
            return null;
        }
        var request = new Request { Owner = owner, Path = path, Pixels = pixels };
        Enqueue(request);
        return request;
    }

    internal void RequestDesktopBatch(string[] paths, int pixels, Action<string, Bitmap> result)
    {
        if (disposed) return;
        if (paths.Length > Capacity - outstanding) throw new ArgumentOutOfRangeException("paths");
        foreach (var path in paths)
            Enqueue(new Request { DesktopResult = result, Path = path, Pixels = pixels });
    }

    private void Enqueue(Request request)
    {
        if (worker == null)
        {
            ui = SynchronizationContext.Current as System.Windows.Forms.WindowsFormsSynchronizationContext ??
                new System.Windows.Forms.WindowsFormsSynchronizationContext();
            worker = StartWorker();
        }
        else if (running < maxWorkers && work.Count >= running * 6) StartWorker();
        outstanding++;
        work.Add(request);
    }

    private Thread StartWorker()
    {
        var thread = new Thread(Load) { IsBackground = true, Name = "Desktop group icons" };
        thread.SetApartmentState(ApartmentState.STA);
        Interlocked.Increment(ref running);
        thread.Start();
        return thread;
    }

    private void Load()
    {
        try
        {
            foreach (var request in work.GetConsumingEnumerable())
            {
                if (disposed) continue;
                GroupWindow owner;
                bool retry = false;
                if (request.DesktopResult != null || request.Owner.TryGetTarget(out owner))
                {
                    try
                    {
                        request.Image = read(request.Path, request.Pixels);
                        retry = request.Image == null;
                    }
                    catch (System.IO.IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Runtime.InteropServices.ExternalException) { retry = true; }
                    catch (ArgumentException) { }
                    catch (OutOfMemoryException) { } // GDI+ also uses this for invalid icon images.
                }
                bool notify = false;
                lock (completed)
                {
                    if (!disposed)
                    {
                        // A busy Shell may still be initializing its image list. Let
                        // other icons finish before retrying once. Keep the existing
                        // outstanding slot and serialize with shutdown.
                        if (retry && !request.Retried && maxWorkers > 1)
                        {
                            request.Retried = true;
                            if (work.TryAdd(request)) continue;
                        }
                        completed.Add(request);
                        notify = completed.Count == 1 || completed.Count == Volatile.Read(ref outstanding);
                    }
                    else if (request.Image != null) request.Image.Dispose();
                }
                if (notify)
                {
                    try { ui.Post(ResultsAvailable, null); }
                    catch (InvalidAsynchronousStateException) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        finally { if (Interlocked.Decrement(ref running) == 0) work.Dispose(); }
    }

    // A first frame can consume icons already decoded during wallpaper preparation
    // without waiting for a timer or repainting any other window from inside Paint.
    internal void TakeReady(GroupWindow window, WeakReference<GroupWindow> owner)
    {
        lock (completed)
        {
            for (int i = completed.Count - 1; i >= 0; i--)
            {
                var result = completed[i];
                if (result.Owner != owner) continue;
                completed.RemoveAt(i);
                outstanding--;
                window.AcceptIcon(result);
            }
        }
    }

    private void ResultsAvailable(object state)
    {
        if (disposed) return;
        int count;
        lock (completed) count = completed.Count;
        // Batch intermediate paints, but never hold the final images for another tick.
        if (count == 0) return;
        if (count == outstanding) Publish();
        else timer.Start();
    }

    private void Publish()
    {
        timer.Stop();
        Request[] ready;
        lock (completed)
        {
            if (completed.Count == 0) return;
            ready = completed.ToArray();
            completed.Clear();
        }
        outstanding -= ready.Length;
        var repaint = new HashSet<WeakReference<GroupWindow>>(deferred);
        deferred.Clear();
        foreach (var request in ready)
        {
            if (request.DesktopResult != null)
            {
                using (request.Image)
                    if (!disposed) request.DesktopResult(request.Path, request.Image);
                continue;
            }
            GroupWindow owner;
            if (request.Owner.TryGetTarget(out owner))
            {
                if (owner.AcceptIcon(request)) repaint.Add(request.Owner);
            }
            else if (request.Image != null) request.Image.Dispose();
        }
        foreach (var target in repaint)
        {
            GroupWindow owner;
            if (target.TryGetTarget(out owner) && owner.Visible) owner.RefreshPanel();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        timer.Dispose();
        deferred.Clear();
        lock (completed)
        {
            disposed = true;
            foreach (var request in completed) if (request.Image != null) request.Image.Dispose();
            completed.Clear();
        }
        if (worker == null) work.Dispose();
        else work.CompleteAdding();
    }
}
