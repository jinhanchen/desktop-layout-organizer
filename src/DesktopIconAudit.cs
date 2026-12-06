using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Diagnostics;
using System.Threading;

// Periodic verification is read-only. A difference tells the UI thread to reconcile
// against a fresh Explorer view; the worker never applies a region or moves icons.
internal sealed class DesktopIconAudit : IDisposable
{
    private readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
    private readonly Func<IDesktopIconView> connect;
    private readonly Action invalidate;
    private Thread worker;
    private IDesktopIconView reader;
    private int busy, overdue;
    private long startedAt;
    internal bool IsRunning { get { return Volatile.Read(ref busy) != 0; } }
    private volatile bool disposed;

    internal DesktopIconAudit(Func<IDesktopIconView> connect, Action invalidate)
    {
        this.connect = connect;
        this.invalidate = invalidate;
    }

    internal bool TimedOut(long now)
    {
        if (!IsRunning || now - startedAt < 2500) return false;
        Interlocked.Exchange(ref overdue, 1);
        return true;
    }

    internal bool Queue(long now, IntPtr window, Rectangle bounds, DesktopView.DesktopItem[] items,
        DesktopView.VisualRow[] visual, Point? spacing, bool autoArrange)
    {
        var ui = SynchronizationContext.Current;
        if (disposed || ui == null || visual == null) return false;
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return true;
        startedAt = now;
        if (worker == null)
        {
            worker = new Thread(Run) { Name = "Desktop icon verification", IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        work.Add(delegate {
            bool same = false;
            try
            {
                if (reader != null && (!reader.IsAlive || reader.ListWindow != window)) CloseReader();
                if (reader == null) reader = connect();
                same = reader.ListWindow == window && reader.WindowBounds() == bounds && reader.ListCount() == items.Length &&
                    (!autoArrange || reader.AutoArrangeEnabled()) &&
                    (!spacing.HasValue || (!reader.AutoArrangeEnabled() && reader.IconSpacing() == spacing.Value)) &&
                    DesktopIconFilter.SameIconPositions(items, reader.Items(items.Length)) &&
                    SameRows(visual, reader.VisualRows(items.Length));
            }
            catch (Exception error) { Trace.WriteLine(error); CloseReader(); }
            finally { Interlocked.Exchange(ref busy, 0); }
            bool wasOverdue = Interlocked.Exchange(ref overdue, 0) != 0;
            if ((!same || wasOverdue) && !disposed)
            {
                try { ui.Post(delegate { if (!disposed) invalidate(); }, null); }
                catch (System.ComponentModel.InvalidAsynchronousStateException) { }
                catch (InvalidOperationException) { /* The UI thread is exiting. */ }
            }
        });
        return true;
    }

    private static bool SameRows(DesktopView.VisualRow[] before, DesktopView.VisualRow[] after)
    {
        if (before.Length != after.Length) return false;
        for (int i = 0; i < before.Length; i++)
            if (before[i].Name != after[i].Name || before[i].Bounds != after[i].Bounds) return false;
        return true;
    }

    private void CloseReader()
    {
        if (reader != null) reader.Dispose();
        reader = null;
    }

    private void Run()
    {
        try
        {
            foreach (var verify in work.GetConsumingEnumerable())
                if (!disposed) verify();
        }
        finally { CloseReader(); work.Dispose(); }
    }

    public void Dispose()
    {
        disposed = true;
        if (worker == null) work.Dispose();
        else work.CompleteAdding();
    }
}
