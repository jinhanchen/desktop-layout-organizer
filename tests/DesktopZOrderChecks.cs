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
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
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
            CheckLogon(Path.Combine(args[0], args[1] + "-login.xml"));
            CheckRefreshRecovery(Path.Combine(args[0], args[1] + "-refresh.xml"));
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

            using (var logonHelper = new Form())
            {
                var helper = logonHelper.Handle;
                Require(SetWindowPos(helper, GetWindow(host.Handle, 3), 0, 0, 0, 0, 0x0213) &&
                    !IsWindowVisible(helper) && GetWindow(host.Handle, 3) == helper,
                    "Could not put a hidden logon window directly above the desktop.");
                Refresh(organizer);
                CheckOrder("quiet startup with a hidden logon window", organizer, firstPage, above, host.Handle);
                Require(GetWindow(host.Handle, 3) == helper,
                    "A hidden logon window displaced an already valid desktop layout.");
                results.Add("PASS hidden logon window does not become an insertion anchor");
            }

            using (var indicator = new DesktopIndicator())
            {
                indicator.Show();
                Require(SetWindowPos(indicator.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0213) &&
                    IsWindowVisible(indicator.Handle) && Below(host.Handle, indicator.Handle),
                    "Could not place a visible nonactivating tool below the desktop.");
                Refresh(organizer);
                CheckOrder("visible input indicator below the desktop", organizer, firstPage, above, host.Handle);

                // Windows can raise a Run dialog or folder window while its input indicator is present.
                using (var dialog = new OrdinaryApplication())
                {
                    Refresh(organizer);
                    CheckOrder("shell dialog opens while the indicator is present", organizer, firstPage,
                        above.Concat(new[] { dialog.Handle }).ToList(), host.Handle);
                }
                Refresh(organizer);
                CheckOrder("return after the shell dialog closes", organizer, firstPage, above, host.Handle);

                var lastGrid = Field<List<GroupWindow>>(organizer, "windows").Last().Handle;
                Require(SetWindowPos(indicator.Handle, lastGrid, 0, 0, 0, 0, 0x0213) &&
                    Below(lastGrid, indicator.Handle) && Below(indicator.Handle, host.Handle),
                    "Could not put the tool between the grids and the desktop.");
                Refresh(organizer);
                CheckOrder("visible tool above the desktop stays above the grids", organizer, firstPage,
                    above.Concat(new[] { indicator.Handle }).ToList(), host.Handle);
            }

            using (var overlay = new DesktopIndicator(true))
            {
                overlay.Show();
                const int overlayStyle = 0x08080020, toolStyle = 0x80;
                Require((GetWindowLong(overlay.Handle, -20) & (overlayStyle | toolStyle)) == overlayStyle &&
                    SetWindowPos(overlay.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0213) &&
                    IsWindowVisible(overlay.Handle) && Below(host.Handle, overlay.Handle),
                    "Could not reproduce a visible click-through helper under the desktop.");
                using (var dialog = new OrdinaryApplication())
                {
                    Refresh(organizer);
                    CheckOrder("open Run above a desktop raised over a click-through helper", organizer, firstPage,
                        above.Concat(new[] { dialog.Handle }).ToList(), host.Handle);
                }
                Refresh(organizer);
                CheckOrder("close Run while the click-through helper is still present", organizer, firstPage, above, host.Handle);
            }

            CheckShellInsertionPoint(organizer, host.Handle);

            // A background helper can have WS_EX_NOACTIVATE without being a
            // tool window or a click-through overlay. Explorer can leave it
            // beneath the desktop while dismissing the Refresh menu.
            using (var helper = new DesktopIndicator(plain: true))
            {
                helper.Show();
                Require((GetWindowLong(helper.Handle, -20) & 0x080000a0) == 0x08000000 &&
                    SetWindowPos(helper.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0213) &&
                    IsWindowVisible(helper.Handle) && Below(host.Handle, helper.Handle),
                    "Could not place a nonactivating window behind the desktop.");
                Refresh(organizer);
                CheckOrder("desktop refresh with a nonactivating background window", organizer, firstPage, above, host.Handle);
                foreach (var grid in Field<List<GroupWindow>>(organizer, "windows"))
                    Require(SetWindowPos(grid.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0213) &&
                        Below(host.Handle, grid.Handle), "Could not displace grids behind the desktop.");
                using (var dialog = new OrdinaryApplication())
                {
                    Refresh(organizer);
                    CheckOrder("recover displaced grids below Run", organizer, firstPage,
                        above.Concat(new[] { dialog.Handle }).ToList(), host.Handle);
                }
                Refresh(organizer);
                CheckOrder("dismiss Run after desktop refresh", organizer, firstPage, above, host.Handle);
            }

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
                    Thread.Sleep(1050);
                    Refresh(organizer);
                    CheckOrder("long application overlap keeps the same desktop windows ready", organizer, firstPage,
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

    private static void CheckLogon(string path)
    {
        Require(Program.IsLogon(new[] { "--STARTUP" }) && !Program.IsLogon(new string[0]),
            "Interactive and logon commands must remain distinct.");
        var group = new Group { Name = "Login", Paths = { Application.ExecutablePath } };
        var data = new OrganizerData { UseDesktopLayer = true, HideGroupedIcons = false, Groups = { group } };
        using (var ready = new ManualResetEvent(false))
        using (var app = new Organizer(new DataFile(path), data, null, true))
        {
            var window = Field<List<GroupWindow>>(app, "windows").Single();
            Require(!window.Visible && Field<NotifyIcon>(app, "tray").Visible &&
                Field<SettingsWindow>(app, "manager") == null, "Logon must wait for Explorer in the tray.");
            int reads = 0;
            var reader = new DesktopInventoryReader(delegate {
                if (Interlocked.Increment(ref reads) == 1) return null;
                ready.WaitOne(12000);
                return new[] {
                    new DesktopView.DesktopItem { Name = "Grouped", Path = Application.ExecutablePath },
                    new DesktopView.DesktopItem { Name = "Loose", Path = typeof(string).Assembly.Location }
                };
            });
            typeof(Organizer).GetField("desktopInventory", PrivateInstance).SetValue(app, reader);
            using (var host = new DesktopFixture())
            {
                host.AddList();
                var clock = Stopwatch.StartNew();
                while (Volatile.Read(ref reads) < 2 && clock.ElapsedMilliseconds < 8000)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                Require(reads >= 2 && !window.Visible, "Groups appeared before the filtered desktop, or no automatic retry.");
                bool ordered = false;
                window.VisibleChanged += delegate {
                    if (!window.Visible) return;
                    var layer = Field<DesktopLayerWindow>(app, "desktopLayer");
                    if (layer == null || !layer.Visible) return;
                    var list = (ListView)layer.Controls[0];
                    ordered = list.Items.Count == 1 && list.Items[0].Text == "Loose";
                };
                ready.Set();
                clock.Restart();
                while (!window.Visible && clock.ElapsedMilliseconds < 4000)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                Require(window.Visible && window.HasPresentedLayer && ordered &&
                    Field<SettingsWindow>(app, "manager") == null && !File.Exists(path),
                    "Expected a filtered desktop and a group without click, manager or layout write.");
                results.Add("PASS delayed Explorer, failed inventory retry, deduplication before group presentation and tray-only logon");
                var desktop = Field<DesktopLayerWindow>(app, "desktopLayer");
                var rows = (ListView)desktop.Controls[0];
                string reference = typeof(string).Assembly.Location;
                app.AddPaths(group, new[] { reference });
                Require(rows.Items.Count == 0 && group.Paths.Contains(reference) && File.Exists(reference),
                    "Dropping into a group left a duplicate until the next timer tick.");
                app.RemovePath(group, reference);
                desktop.SetItems(new[] { new DesktopView.DesktopItem { Name = "Loose", Path = reference } },
                    System.Drawing.Point.Empty);
                Require(app.ChangeMembership(null, group, new[] { reference }, null) && rows.Items.Count == 0,
                    "Manager assignment left a duplicate until the next timer tick.");
                results.Add("PASS immediate duplicate removal on drop and manager assignment");
            }
        }
    }

    private static void PumpUntil(Func<bool> completed, string operation)
    {
        var clock = Stopwatch.StartNew();
        while (!completed() && clock.ElapsedMilliseconds < 4000)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Require(completed(), "Timeout during " + operation);
    }

    private static void CheckRefreshRecovery(string path)
    {
        var data = new OrganizerData { UseDesktopLayer = true, Groups = { new Group { Name = "Recovery" } } };
        using (var reading = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var app = new Organizer(new DataFile(path), data, null, true))
        using (var host = new DesktopFixture())
        {
            Field<System.Windows.Forms.Timer>(app, "timer").Stop();
            var grid = Field<List<GroupWindow>>(app, "windows").Single();
            string response = "First";
            var reader = new DesktopInventoryReader(delegate {
                var name = Volatile.Read(ref response);
                if (name == null) return null;
                if (name == "Retired") { reading.Set(); release.WaitOne(5000); }
                return new[] { new DesktopView.DesktopItem { Name = name, Path = Application.ExecutablePath } };
            });
            typeof(Organizer).GetField("desktopInventory", PrivateInstance).SetValue(app, reader);
            Action sync = () => typeof(Organizer).GetMethod("SyncDesktopIcons", PrivateInstance)
                .Invoke(app, new object[] { true });
            Func<bool> idle = () => Field<Delegate>(app, "desktopLayerRead") == null;
            Func<DesktopLayerWindow> layer = () => Field<DesktopLayerWindow>(app, "desktopLayer");
            host.AddList();
            Refresh(app);
            PumpUntil(() => grid.Visible && idle(), "first desktop");
            var original = layer();
            var bounds = grid.Bounds;
            ShowWindow(grid.Handle, 0); // Explorer can change WS_VISIBLE outside WinForms.
            Require(!IsWindowVisible(grid.Handle), "Could not hide native grid window.");
            Refresh(app);
            results.Add((IsWindowVisible(grid.Handle) ? "PASS" : "FAIL") + " native grid visibility restored");
            using (var panel = new Form())
            {
                panel.Show();
                panel.Activate();
                ShowWindow(grid.Handle, 7); // SW_SHOWMINNOACTIVE
                Require(IsIconic(grid.Handle) && GetActiveWindow() == panel.Handle, "Could not minimize grid behind panel.");
                Refresh(app);
                Require(!IsIconic(grid.Handle) && grid.Bounds == bounds, "Minimized grid did not recover in place.");
                Require(GetActiveWindow() == panel.Handle && Below(panel.Handle, grid.Handle) &&
                    Below(grid.Handle, host.Handle), "Grid restoration changed focus or window order.");
                results.Add("PASS minimized grid restored in place without stealing focus");
            }

            var transition = Field<DisplayTransition>(app, "transition");
            var active = Field<Topology>(app, "active");
            transition.MarkChanged(0);
            transition.Observe(active, active, 0, false);
            sync();
            results.Add((grid.Visible && layer() == original ? "PASS" : "FAIL") + " screen-change hint retains desktop");
            transition.Observe(active, active, 1500, false);
            sync();
            PumpUntil(() => grid.Visible && idle(), "resume after display change");

            original = layer();
            response = null;
            for (int i = 0; i < 6; i++)
            {
                sync();
                PumpUntil(idle, "short Explorer failure");
            }
            results.Add((grid.Visible && layer() == original ? "PASS" : "FAIL") + " failed refresh burst retains desktop");
            response = "Retired";
            sync();
            Require(reading.WaitOne(2000), "Old inventory did not start.");
            host.ReplaceList();
            response = "Current";
            Refresh(app);
            try { PumpUntil(() => grid.Visible && idle(), "replacement Explorer list before old read returns"); }
            finally { release.Set(); }
            var rows = (ListView)layer().Controls[0];
            results.Add((rows.Items.Count == 1 && rows.Items[0].Text == "Current" ? "PASS" : "FAIL") +
                " replacement list rejects stale inventory");
            response = null;
            sync();
            PumpUntil(idle, "first persistent failure");
            typeof(Organizer).GetField("desktopReadFailureSince", PrivateInstance).SetValue(app,
                Field<Stopwatch>(app, "clock").ElapsedMilliseconds - 3000);
            sync();
            PumpUntil(idle, "persistent failure fallback");
            Require(layer() == null && !grid.Visible, "Stale desktop blocked Explorer after a sustained failure.");
            response = "Recovered";
            Field<System.Windows.Forms.Timer>(app, "timer").Start();
            PumpUntil(() => grid.Visible && layer() != null, "automatic recovery after persistent failure");
            host.Dispose();
            Refresh(app);
            Require(!grid.Visible && layer() == null, "Orphaned desktop after Explorer shutdown.");
            using (var replacement = new DesktopFixture())
            {
                replacement.AddList();
                PumpUntil(() => grid.Visible && layer() != null, "Explorer host recreation");
                Require(Below(grid.Handle, replacement.Handle) && grid.Bounds == bounds &&
                    ((ListView)layer().Controls[0]).Items[0].Text == "Recovered", "Replacement desktop stale or behind host.");
            }
            results.Add("PASS persistent failure fallback and automatic recovery across Explorer restart");
            Require(!File.Exists(path), "Recovery rewrote the layout.");
        }
    }

    private static void CheckShellInsertionPoint(Organizer organizer, IntPtr host)
    {
        using (var boundary = new Form { TopMost = true })
        using (var helper = new Form())
        {
            boundary.Show();
            Require(SetWindowPos(helper.Handle, GetWindow(host, 3), 0, 0, 0, 0, 0x0213) &&
                GetWindow(host, 3) == helper.Handle && !IsWindowVisible(helper.Handle),
                "The native test needs an ordinary shell-owned sibling immediately above the desktop.");
            var groups = new HashSet<IntPtr>(Field<List<GroupWindow>>(organizer, "windows")
                .Select(window => window.Handle));
            var resolve = typeof(Platform).GetMethod("DesktopInsertionPoint", BindingFlags.NonPublic | BindingFlags.Static);
            Require(resolve != null, "The organizer has no shell-sibling fallback.");
            var anchor = (IntPtr)resolve.Invoke(null, new object[] { host, boundary.Handle, groups });
            Require(anchor == helper.Handle && (GetWindowLong(anchor, -20) & 8) == 0,
                "The fallback must use the shell-owned non-topmost window without promoting the grids.");
            results.Add("PASS Show Desktop fallback selects the non-topmost shell sibling");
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

    private static bool Below(IntPtr upper, IntPtr lower)
    {
        for (var window = GetWindow(upper, 2); window != IntPtr.Zero; window = GetWindow(window, 2))
            if (window == lower) return true;
        return false;
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private sealed class DesktopIndicator : Form
    {
        private readonly bool clickThrough;
        private readonly bool plain;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                if (!plain) parameters.ExStyle |= clickThrough ? 0x20 : 0x80; // WS_EX_TRANSPARENT or WS_EX_TOOLWINDOW
                return parameters;
            }
        }

        internal DesktopIndicator(bool clickThrough = false, bool plain = false)
        {
            this.clickThrough = clickThrough;
            this.plain = plain;
            StartPosition = FormStartPosition.Manual;
            Bounds = new System.Drawing.Rectangle(32, 32, 160, 42);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = clickThrough || plain;
            if (clickThrough) Opacity = 0.99;
        }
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
                if (RegisterClass(ref cls) == 0 && Marshal.GetLastWin32Error() != 1410) throw new Win32Exception();
            }
            Handle = CreateWindowEx(0, "WorkerW", "QA desktop host", 0x90000000, 0, 0, 800, 600,
                IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (Handle == IntPtr.Zero || CreateWindowEx(0, "SHELLDLL_DefView", "", 0x50000000, 0, 0, 800, 600,
                Handle, IntPtr.Zero, instance, IntPtr.Zero) == IntPtr.Zero) throw new Win32Exception();
            Require(Platform.DesktopHost() == Handle, "Organizer did not discover the synthetic desktop host.");
        }

        public void AddList()
        {
            if (CreateWindowEx(0, "SysListView32", "", 0x50000000, 0, 0, 800, 600,
                Platform.DesktopViewWindow(Handle), IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero) == IntPtr.Zero)
                throw new Win32Exception();
        }

        public void ReplaceList()
        {
            var old = Platform.DesktopIconWindow(Handle);
            Require(DestroyWindow(old), "Could not destroy old desktop list.");
            AddList();
            Require(Platform.DesktopIconWindow(Handle) != old, "Expected replacement list.");
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
