using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

// All subscriptions belong to the UI thread. Closing/reopening the manager while
// Explorer is slow shares the active read without retaining the closed form.
internal sealed class DesktopInventoryReader
{
    private readonly Func<DesktopView.DesktopItem[]> read;
    private Action<DesktopView.DesktopItem[]> listeners;
    private bool reading;
    private int generation;

    internal DesktopInventoryReader(Func<DesktopView.DesktopItem[]> read) { this.read = read; }

    internal void Request(Action<DesktopView.DesktopItem[]> completed)
    {
        listeners += completed;
        if (reading) return;
        reading = true;
        int started = generation;
        var ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        var worker = new Thread(delegate()
        {
            DesktopView.DesktopItem[] result = null;
            try { result = read(); }
            catch (Exception error) { Trace.WriteLine(error); }
            try
            {
                ui.Post(delegate {
                    if (started != generation) return;
                    reading = false;
                    var notify = listeners;
                    listeners = null;
                    if (notify != null) notify(result);
                }, null);
            }
            catch (InvalidAsynchronousStateException) { }
            catch (InvalidOperationException) { }
        }) { IsBackground = true, Name = "Desktop inventory" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    // A replacement Explorer list cannot share the previous list's in-flight
    // result. Keep any manager subscribers and let the new list read immediately.
    internal void Invalidate()
    {
        if (!reading) return;
        generation++;
        reading = false;
        if (listeners != null) Request(null);
    }

    internal void Forget(Action<DesktopView.DesktopItem[]> completed) { listeners -= completed; }
}
