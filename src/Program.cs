using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--restore-view")
        {
            int owner;
            long hwnd;
            if (int.TryParse(args[1], out owner) && owner > 0 && long.TryParse(args[2], out hwnd))
            {
                try
                {
                    using (var process = System.Diagnostics.Process.GetProcessById(owner))
                        while (!process.WaitForExit(1500))
                            if (!DesktopView.IsNativeWindow(new IntPtr(hwnd))) return;
                }
                catch (ArgumentException) { }
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (DesktopView.RestoreWindow(new IntPtr(hwnd), new IntPtr(owner))) break;
                    Thread.Sleep(200);
                }
            }
            return;
        }
        string smoke = args.Length == 2 && args[0] == "--smoke" ? args[1] : null;
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (smoke != null)
            {
                using (var sample = new Organizer(null, new OrganizerData { Groups = { new Group { Name = "分组甲" }, new Group { Name = "分组乙" } } }, null))
                {
                    string result = sample.Smoke();
                    Application.DoEvents();
                    File.WriteAllText(smoke, result);
                }
                return;
            }
            using (var mutex = new Mutex(false, @"Local\DesktopLayoutOrganizer.Lock"))
            using (var activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DesktopLayoutOrganizer.Show"))
            {
                bool owner;
                try { owner = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owner = true; }
                if (!owner)
                {
                    activation.Set();
                    return;
                }
                try
                {
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "DesktopLayoutOrganizer");
                    var file = new DataFile(Path.Combine(folder, "layout.xml"));
                    var data = file.Load();
                    try
                    {
                        if (data.StartWithWindows && !StartupRegistration.Enabled)
                            StartupRegistration.SetEnabled(true);
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                    catch (IOException) { }
                    bool quietStart = args.Length == 1 && args[0] == "--startup";
                    using (var context = new Organizer(file, data, activation, quietStart))
                        Application.Run(context);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
        catch (Exception error)
        {
            if (smoke != null)
            {
                File.WriteAllText(smoke, "FAIL " + error);
                Environment.ExitCode = 1;
            }
            else
                MessageBox.Show(error.Message, "多屏桌面整理器启动失败");
        }
    }
}






