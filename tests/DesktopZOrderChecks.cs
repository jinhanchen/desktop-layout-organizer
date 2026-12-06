using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class DesktopZOrderChecks
{
    private static readonly List<string> results = new List<string>();
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static string desktopName;

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int bytes, out int needed);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        bool child = args.Length == 2 && args[0] == "--ordinary";
        try
        {
            var name = new StringBuilder(256);
            int needed;
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out needed)
                && name.ToString().StartsWith("GalleryQa", StringComparison.Ordinal), "Run through the private desktop runner.");
            desktopName = name.ToString();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            if (child)
            {
                Require(desktopName == args[1], "The ordinary window must run on the same private desktop.");
                using (var form = new Form { Text = "Ordinary QA application" }) Application.Run(form);
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run();
            return results.Any(line => line.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
        }
        catch (Exception error) { results.Add("FAIL " + error); return 1; }
        finally
        {
            if (!child && args.Length == 2)
                File.WriteAllLines(Path.Combine(args[0], args[1] + ".txt"), results, Encoding.UTF8);
        }
    }

    private static void Run()
    {
        Require(Platform.DesktopHost() == IntPtr.Zero, "Expected an empty private desktop.");
        var topology = Platform.ReadTopology();
        var screen = topology.Displays.First();
        var first = new Group { Name = "First" };
        var second = new Group { Name = "Second" };
        var next = new Group { Name = "Next page" };
        var saved = new NamedLayout { Name = "Page zero", Positions = {
            new Position { GroupId = first.Id, MonitorId = screen.Id, X = 12, Y = 12, Width = 150, Height = 150 },
            new Position { GroupId = second.Id, MonitorId = screen.Id, X = 196, Y = 12, Width = 150, Height = 150 },
            new Position { GroupId = next.Id, MonitorId = screen.Id, X = 12, Y = 12, Width = 150, Height = 150, Page = 1 } } };
        // The page switch is temporary so the saved template can exercise restoration to the first page.
        var data = new OrganizerData { AutoSaveLayout = false, Groups = { first, second, next }, NamedLayouts = { saved } };
        data.ApplyNamedLayout(topology.ProfileKey, saved, topology);
        using (var host = new DesktopFixture())
        using (var existing = new OrdinaryApplication())
        using (var organizer = new Organizer(null, data, null, true))
        {
            Field<System.Windows.Forms.Timer>(organizer, "timer").Stop();
            var above = new List<IntPtr> { existing.Handle };
            var firstPage = new[] { first, second };
            CheckOrder("quiet startup with an existing application", organizer, firstPage, above, host.Handle);

            // Exercise the real tray Open handler with a real settings form backed by an empty fixture inventory.
            using (var panel = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
            {
                typeof(Organizer).GetField("manager", PrivateInstance).SetValue(organizer, panel);
                panel.Show();
                Refresh(organizer);
                above.Add(panel.Handle);
                CheckOrder("panel and ordinary application already open", organizer, firstPage, above, host.Handle);
                panel.WindowState = FormWindowState.Minimized;
                var tray = Field<ContextMenuStrip>(organizer, "trayMenu");
                tray.Items.Cast<ToolStripItem>().Single(item => item.Text.StartsWith("打开管理面板")).PerformClick();
                Require(panel.WindowState == FormWindowState.Normal && IsWindowVisible(panel.Handle), "The management panel did not open.");
                CheckOrder("open the management panel", organizer, firstPage, above, host.Handle);

                var pages = Field<ToolStripMenuItem>(organizer, "pages");
                Require(pages.DropDownItems.Count == 2, "Expected a two-page fixture.");
                // Model a regular app directly behind the management panel, with the desktop groups behind both.
                if (!SetWindowPos(existing.Handle, panel.Handle, 0, 0, 0, 0, 0x0213)) throw new Win32Exception();
                CheckOrder("applications before page switch", organizer, firstPage, above, host.Handle);
                pages.DropDownItems[1].PerformClick();
                CheckOrder("switch pages and show a new group window", organizer, new[] { next }, above, host.Handle);

                organizer.RestoreLayout(saved);
                CheckOrder("restore a saved layout with the panel open", organizer, firstPage, above, host.Handle);

                using (var later = new OrdinaryApplication())
                {
                    above.Add(later.Handle);
                    Refresh(organizer);
                    CheckOrder("refresh with a newly opened ordinary application", organizer, firstPage, above, host.Handle);
                    // A replacement WorkerW can appear ahead of applications before Explorer finishes positioning it.
                    if (!SetWindowPos(host.Handle, GetWindow(existing.Handle, 3), 0, 0, 0, 0, 0x0213)) throw new Win32Exception();
                    Require(GetWindow(existing.Handle, 3) == host.Handle, "Could not raise the fixture host ahead of the application.");
                    Refresh(organizer);
                    CheckOrder("desktop host temporarily ahead of an application", organizer, firstPage,
                        above.Concat(new[] { host.Handle }).ToList(), IntPtr.Zero);
                    if (!SetWindowPos(host.Handle, IntPtr.Zero, -30000, -30000, 1, 1, 0x0214)) throw new Win32Exception();
                    Refresh(organizer);
                    CheckOrder("offscreen replacement host above applications", organizer, firstPage,
                        above.Concat(new[] { host.Handle }).ToList(), IntPtr.Zero);
                    if (!SetWindowPos(host.Handle, new IntPtr(1), 0, 0, 800, 600, 0x0210)) throw new Win32Exception();
                    Refresh(organizer);
                    CheckOrder("desktop host returns below applications", organizer, firstPage, above, host.Handle);
                    CheckTemporaryTopmost(organizer, firstPage, above, host.Handle);
                    host.Dispose();
                    Require(Platform.DesktopHost() == IntPtr.Zero, "The fixture desktop host still exists.");
                    Refresh(organizer);
                    CheckOrder("desktop host temporarily missing", organizer, firstPage, above, IntPtr.Zero);
                    pages.DropDownItems[1].PerformClick();
                    CheckOrder("show a new group while the desktop host is missing", organizer, new[] { next }, above, IntPtr.Zero);
                }
            }
        }
    }

    private static T Field<T>(Organizer organizer, string name)
    {
        return (T)typeof(Organizer).GetField(name, PrivateInstance).GetValue(organizer);
    }

    private static void Refresh(Organizer organizer)
    {
        typeof(Organizer).GetMethod("RefreshVisibility", PrivateInstance).Invoke(organizer, null);
    }

    private static void CheckTemporaryTopmost(Organizer organizer, Group[] expected, IList<IntPtr> above, IntPtr host)
    {
        var toggle = Field<ToolStripMenuItem>(organizer, "forceItem");
        var timer = Field<System.Windows.Forms.Timer>(organizer, "timer");
        var elapsed = Stopwatch.StartNew();
        toggle.PerformClick();
        var groups = Field<List<GroupWindow>>(organizer, "windows");
        Require(toggle.Checked && groups.All(window => (GetWindowLong(window.Handle, -20) & 8) != 0),
            "Explicit temporary mode did not set the native topmost style.");
        results.Add("PASS explicit temporary mode makes the groups topmost");
        timer.Start();
        try
        {
            while (toggle.Checked && elapsed.ElapsedMilliseconds < 10500)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
        }
        finally { timer.Stop(); }
        results.Add((!toggle.Checked && elapsed.ElapsedMilliseconds >= 7900 ? "PASS" : "FAIL") +
            " temporary topmost expires after eight seconds (" + elapsed.ElapsedMilliseconds + " ms)");
        CheckOrder("normal order after temporary mode", organizer, expected, above, host);
        if (toggle.Checked) toggle.PerformClick();
    }

    private static void CheckOrder(string operation, Organizer organizer, Group[] expected, IList<IntPtr> above, IntPtr host)
    {
        var groups = Field<List<GroupWindow>>(organizer, "windows");
        Require(expected.Length == groups.Count && expected.All(item => groups.Any(form => form.Group == item)),
            "Unexpected groups after " + operation);
        // Enumerate the native top-level Z order, including windows in the separate fixture processes.
        var order = new List<IntPtr>();
        for (var handle = GetTopWindow(IntPtr.Zero); handle != IntPtr.Zero; handle = GetWindow(handle, 2))
        {
            Require(!order.Contains(handle), "The top-level window list changed during enumeration.");
            order.Add(handle);
        }
        Require(above.All(handle => IsWindowVisible(handle) && order.Contains(handle)), "Missing ordinary or management window.");
        Require(host == IntPtr.Zero || order.Contains(host), "Desktop host absent from Z order.");
        foreach (var group in groups)
        {
            bool shown = group.IsHandleCreated && IsWindowVisible(group.Handle);
            int rank = shown ? order.IndexOf(group.Handle) : -1;
            bool valid = shown && rank >= 0 && (GetWindowLong(group.Handle, -20) & 8) == 0 &&
                above.All(handle => order.IndexOf(handle) < rank) && (host == IntPtr.Zero || rank < order.IndexOf(host));
            results.Add(string.Format("{0} {1} / {2} (app/panel ranks {3}, grid {4}, desktop {5})",
                valid ? "PASS" : "FAIL", operation, group.Group.Name, string.Join(",", above.Select(handle => order.IndexOf(handle))),
                rank, order.IndexOf(host)));
        }
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private sealed class OrdinaryApplication : IDisposable
    {
        private readonly Process process;
        public IntPtr Handle { get; private set; }

        public OrdinaryApplication()
        {
            process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--ordinary " + desktopName) {
                UseShellExecute = false });
            try
            {
                var clock = Stopwatch.StartNew();
                while (!process.HasExited && clock.ElapsedMilliseconds < 6000)
                {
                    process.Refresh();
                    Handle = process.MainWindowHandle;
                    if (Handle != IntPtr.Zero && IsWindowVisible(Handle)) return;
                    Thread.Sleep(20);
                }
                throw new InvalidOperationException("Could not start the ordinary application on the private desktop.");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(1500)) { process.Kill(); process.WaitForExit(); }
            }
            process.Dispose();
        }
    }

    // Windows does not start Explorer on a new desktop. Register only the two class names used for host discovery.
    private sealed class DesktopFixture : IDisposable
    {
        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        private static readonly WindowProc procedure = DefWindowProc;
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint style;
            public WindowProc procedure;
            public int classBytes, windowBytes;
            public IntPtr instance, icon, cursor, background;
            public string menuName, className;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass cls);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle,
            string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string module);
        public IntPtr Handle { get; private set; }

        public DesktopFixture()
        {
            var instance = GetModuleHandle(null);
            foreach (var name in new[] { "WorkerW", "SHELLDLL_DefView" })
            {
                var cls = new WindowClass { className = name, instance = instance, procedure = procedure };
                if (RegisterClass(ref cls) == 0) throw new Win32Exception();
            }
            Handle = CreateWindowEx(0, "WorkerW", "QA desktop host", 0x90000000, 0, 0, 800, 600,
                IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (Handle == IntPtr.Zero || CreateWindowEx(0, "SHELLDLL_DefView", "", 0x50000000, 0, 0, 800, 600,
                Handle, IntPtr.Zero, instance, IntPtr.Zero) == IntPtr.Zero) throw new Win32Exception();
            Require(Platform.DesktopHost() == Handle, "Organizer did not discover the synthetic desktop host.");
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
