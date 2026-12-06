using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class ItemLauncher
{
    public static void Open(string path)
    {
        Open(path, Start, message => MessageBox.Show(message, "无法打开项目"));
    }

    internal static void Open(string path, Action<string> launch, Action<string> showError)
    {
        var ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        ThreadPool.QueueUserWorkItem(delegate {
            try { launch(path); }
            catch (Exception error)
            {
                string message = error.Message;
                try { ui.Post(delegate { showError(message); }, null); }
                // The organizer may exit while Windows is resolving a network path.
                catch (InvalidAsynchronousStateException) { }
                catch (InvalidOperationException) { }
            }
        });
    }

    private static void Start(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("找不到原项目。");
        using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
    }
}
