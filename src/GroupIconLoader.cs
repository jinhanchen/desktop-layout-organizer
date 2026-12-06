using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Threading;
using UiTimer = System.Windows.Forms.Timer;

internal sealed class GroupIconLoader : IDisposable
{
    private sealed class Request
    {
        internal WeakReference<GroupWindow> Owner;
        internal string Path;
        internal Bitmap Image;
    }

    private const int Capacity = 128;
    private readonly BlockingCollection<Request> work = new BlockingCollection<Request>(Capacity);
    private readonly List<Request> completed = new List<Request>();
    private readonly HashSet<WeakReference<GroupWindow>> deferred = new HashSet<WeakReference<GroupWindow>>();
    private readonly UiTimer timer = new UiTimer { Interval = 32 };
    private readonly Func<string, Bitmap> read;
    private Thread worker;
    private System.Windows.Forms.WindowsFormsSynchronizationContext ui;
    private int outstanding;
    private volatile bool disposed;

    internal GroupIconLoader() : this(delegate(string path) {
        using (var shell = ShellIcons.Read(path)) return shell == null ? null : shell.ToBitmap();
    }) { }

    internal GroupIconLoader(Func<string, Bitmap> read)
    {
        this.read = read;
        timer.Tick += delegate { Publish(); };
    }

    internal bool TryRequest(WeakReference<GroupWindow> owner, string path)
    {
        if (disposed) return false;
        if (outstanding == Capacity)
        {
            deferred.Add(owner);
            return false;
        }
        if (worker == null)
        {
            ui = SynchronizationContext.Current as System.Windows.Forms.WindowsFormsSynchronizationContext ??
                new System.Windows.Forms.WindowsFormsSynchronizationContext();
            worker = new Thread(Load) { IsBackground = true, Name = "Desktop group icons" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        outstanding++;
        work.Add(new Request { Owner = owner, Path = path });
        return true;
    }

    private void Load()
    {
        try
        {
            foreach (var request in work.GetConsumingEnumerable())
            {
                if (disposed) continue;
                GroupWindow owner;
                if (request.Owner.TryGetTarget(out owner))
                {
                    try { request.Image = read(request.Path); }
                    catch (System.IO.IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Runtime.InteropServices.ExternalException) { }
                    catch (ArgumentException) { }
                    catch (OutOfMemoryException) { } // GDI+ also uses this for invalid icon images.
                }
                bool notify = false;
                lock (completed)
                {
                    if (!disposed)
                    {
                        notify = completed.Count == 0;
                        completed.Add(request);
                    }
                    else if (request.Image != null) request.Image.Dispose();
                }
                if (notify)
                {
                    try { ui.Post(delegate { if (!disposed) timer.Start(); }, null); }
                    catch (InvalidAsynchronousStateException) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        finally { work.Dispose(); }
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
            GroupWindow owner;
            if (request.Owner.TryGetTarget(out owner))
            {
                owner.AcceptIcon(request.Path, request.Image);
                if (request.Image != null) repaint.Add(request.Owner);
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
