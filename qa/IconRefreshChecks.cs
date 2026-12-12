using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class IconRefreshChecks
{
    private static readonly List<string> results = new List<string>();
    private static int failures;
    private const string Grouped = @"C:\qa\grouped.txt", Loose = @"C:\qa\loose.txt";
    private static readonly string[] Group = { Grouped };
    private static readonly Point First = new Point(20, 30), Second = new Point(160, 30);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder b, int bytes, out int needed);

    [STAThread] private static int Main(string[] args)
    {
        try
        {
            int n;
            var desk = new StringBuilder(256);
            if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 512, out n) || !desk.ToString().StartsWith("GalleryQa"))
                throw new InvalidOperationException("A private test desktop is required.");
            results.Add("PASS private desktop " + desk);
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run("brief empty inventory, retry and marquee", BriefEmpty);
            Run("transient COM and accessibility failures", TransientFailures);
            Run("region lost without an event", MissingRegion);
            Run("region loss coinciding with an empty refresh inventory", MissingDuringRefresh);
            Run("partial inventories and visible files moving into holes", PartialAndMoved);
            Run("stale accessibility positions with unchanged captions", StaleVisualRows);
            Run("marquee never targets the wrong loose file during a refresh", StaleMarquee);
            Run("identical captions remain selectable by verified position", DuplicateLabels);
            Run("missing loose-file position and bounded duplicate-label ambiguity", IncompletePositions);
            Run("bounded failure and explicit restoration", BoundedAndRestore);
            Run("native region comparison on a local test HWND", NativeRegion);
            Run("native refresh events on private test HWNDs", NativeEvents);
            Run("idle desktop audit and stale result handling", BackgroundAudit);
            Run("organize on the external display that contains the grids", () => ExternalFolder(false, false));
            Run("creating and renaming a folder on the higher-DPI laptop keeps existing external icons in place", () => ExternalFolder(true, false));
            Run("a delayed Explorer move after folder creation is reconciled", () => ExternalFolder(true, true));
        }
        catch (Exception error) { results.Add(error.ToString()); failures++; }
        File.WriteAllLines(Path.Combine(args[0], args[1] + ".txt"), results, Encoding.UTF8);
        return failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try { test(); results.Add("PASS " + name); }
        catch (Exception error) { failures++; results.Add("FAIL " + name + " — " + error); }
    }

    private static void Check(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
        results.Add("  " + detail);
    }

    private sealed class Fake : IDesktopIconView
    {
        internal Rectangle Desktop = new Rectangle(-100, 80, 900, 600);
        internal Func<Point, Size> RowSize = point => new Size(46, 54);
        internal bool AllowArrange;
        internal int PositionCalls;
        internal DesktopView.DesktopItem[] Shell;
        internal DesktopView.VisualRow[] Visual;
        internal Rectangle[] Holes = new Rectangle[0];
        internal bool RegionPresent, FailItems, FailVisual, InvalidChild, RefuseClear;
        internal int MaskCalls, ClearCalls, Selections, ItemReads;
        internal string[] Selected = new string[0];

        internal Fake() { Full(false); }
        internal void Full(bool swapped)
        {
            Shell = new[] { Item(0, Grouped, swapped ? Second : First), Item(1, Loose, swapped ? First : Second) };
            SyncVisual();
        }
        private static DesktopView.DesktopItem Item(int index, string path, Point position)
        { return new DesktopView.DesktopItem { Index = index, Name = Path.GetFileName(path), Path = path, Position = position }; }
        internal void Empty() { Shell = new DesktopView.DesktopItem[0]; SyncVisual(); }
        internal void LooseOnly(Point point) { Shell = new[] { Item(0, Loose, point) }; SyncVisual(); }
        internal void SyncVisual()
        {
            Visual = Shell.Select(item => new DesktopView.VisualRow { Name = item.Name, Bounds = new Rectangle(
                Point.Add(item.Position.Value, new Size(Desktop.Location)), RowSize(item.Position.Value)) }).ToArray();
        }
        internal bool Hides(Point point) { return RegionPresent && Holes.Any(hole => hole.Contains(point)); }
        public bool OwnsMask { get; private set; }
        public bool HasAppliedRegion() { return OwnsMask && RegionPresent; }
        public bool IsAlive { get { return true; } }
        public IntPtr ListWindow { get { return new IntPtr(123); } }
        public int ListCount() { return Shell.Length; }
        public Rectangle WindowBounds() { return Desktop; }
        public DesktopView.DesktopItem[] Items(int count)
        {
            ItemReads++;
            if (FailItems) throw new COMException("simulated transient PIDL inventory failure");
            return Shell.Select(i => new DesktopView.DesktopItem { Name = i.Name, Path = i.Path, Index = i.Index, Position = i.Position }).ToArray();
        }
        public DesktopView.VisualRow[] VisualRows(int count)
        {
            if (InvalidChild) throw new ArgumentException("Simulated IAccessible.get_accName E_INVALIDARG");
            if (FailVisual) throw new COMException("simulated accessibility delay");
            return Visual;
        }
        public bool AutoArrangeEnabled() { return !AllowArrange; }
        public Point IconSpacing() { return new Point(75, 75); }
        public bool PositionIcons(DesktopIconLayout.Placement[] moves, int count, Func<bool> allowed)
        {
            if (!AllowArrange || count != Shell.Length) throw new Exception("Unexpected positioning request.");
            if (allowed != null && !allowed()) return false;
            PositionCalls++;
            foreach (var move in moves)
            {
                var item = Shell[move.Item.Index];
                if (item.Path != move.Item.Path) throw new Exception("Wrong shell item identity.");
                item.Position = move.Position;
            }
            SyncVisual();
            return true;
        }
        public HashSet<int> SelectedIndices() { return new HashSet<int>(Shell.Where(i => Selected.Contains(i.Path)).Select(i => i.Index)); }
        public void SetSelectedIcons(DesktopView.DesktopItem[] items, int count) { Selections++; Selected = items.Select(i => i.Path).ToArray(); }
        public void Mask(Size size, IEnumerable<Rectangle> cutouts)
        { MaskCalls++; OwnsMask = RegionPresent = true; Holes = cutouts.ToArray(); }
        public bool ClearMask()
        {
            ClearCalls++;
            if (RefuseClear) return false;
            OwnsMask = RegionPresent = false;
            Holes = new Rectangle[0];
            return true;
        }
        public void ResetAccessibility() { }
        public void Dispose() { }
    }

    private static DesktopIconFilter Ready(Fake view)
    {
        var filter = new DesktopIconFilter(() => view);
        filter.Apply(Group, 0);
        if (!view.Hides(First) || view.Hides(Second) || filter.SelectionSnapshot == null)
            throw new Exception("Expected the baseline to hide only the collected item.");
        return filter;
    }

    private static void ExternalFolder(bool externalPrimary, bool delayed)
    {
        var external = new Display { Id = "external", Dpi = 96, Primary = externalPrimary,
            Bounds = new Rectangle(externalPrimary ? 0 : -600, externalPrimary ? 0 : 150, 600, 450) };
        var laptop = new Display { Id = "laptop", Dpi = 144, Primary = !externalPrimary,
            Bounds = new Rectangle(externalPrimary ? 600 : 0, externalPrimary ? -150 : 0, 900, 600) };
        external.Work = external.Bounds;
        laptop.Work = laptop.Bounds;
        var topology = new Topology(new[] { laptop, external });
        var v = new Fake { AllowArrange = true, Desktop = Rectangle.Union(external.Bounds, laptop.Bounds) };
        var origin = new Size(v.Desktop.Location);
        Func<Point, bool> onExternal = p => external.Work.Contains(Point.Add(p, origin));
        if (!delayed)
            v.RowSize = p => onExternal(p) ? new Size(46, 54) : new Size(91, 102);
        var bounds = external.Work;
        var grid = new Rectangle(bounds.X + 300, bounds.Y, 300, 450);
        var reserved = new[] { grid };
        var initial = Enumerable.Range(0, 18).Select(i => new DesktopView.DesktopItem {
            Index = i, Path = i == 17 ? Grouped : @"C:\qa\loose-" + i, Name = i == 17 ? "grouped.txt" : "loose-" + i,
            Position = Point.Subtract(new Point(bounds.Left + 10 + (i == 17 ? 4 : i / 6) * 75,
                bounds.Top + 2 + (i == 17 ? 0 : i % 6) * 75), origin)
        }).ToArray();
        v.Shell = initial;
        v.SyncVisual();
        using (var filter = new DesktopIconFilter(() => v))
        {
            Action<long> sync = now => { filter.ViewChanged(); filter.Apply(Group, now, topology, () => true, v.ListWindow, reserved); };
            sync(0);
            var old = initial.Where(i => i.Path != Grouped).ToDictionary(i => i.Path, i => i.Position.Value);
            Check(old.Values.All(onExternal), "all current visible icons are on the grid display");
            var newPosition = Point.Subtract(new Point(laptop.Work.Left + 10, laptop.Work.Top + 2), origin);
            var folder = new DesktopView.DesktopItem { Index = initial.Length, Path = @"C:\qa\New folder", Name = "New folder", Position = newPosition };
            v.Shell = initial.Concat(new[] { folder }).ToArray();
            v.SyncVisual();
            sync(180);
            Check(onExternal(folder.Position.Value) && initial.Where(i => i.Path != Grouped).All(i => i.Position == old[i.Path]),
                "a new folder on the laptop fills a free external slot without moving existing visible icons");
            if (delayed)
            {
                folder.Position = newPosition;
                v.SyncVisual();
                sync(1200);
                Check(onExternal(folder.Position.Value), "an Explorer move after the initial pack is repaired despite unchanged item count/names");
            }
            folder.Path = @"C:\qa\My folder";
            folder.Name = "My folder";
            v.SyncVisual();
            sync(1900);
            var visible = v.Shell.Where(i => i.Path != Grouped).Select(i => i.Position.Value).ToArray();
            Check(visible.All(onExternal) && visible.Distinct().Count() == visible.Length &&
                initial.Where(i => i.Path != Grouped).All(i => i.Position == old[i.Path]) &&
                visible.All(p => !grid.Contains(Point.Add(p, origin)) && !v.Hides(p)) &&
                v.Hides(initial.Last().Position.Value), "rename preserves unique, visible slots outside the grid; grouped item stays hidden");
            int moves = v.PositionCalls;
            sync(4800);
            Check(v.PositionCalls == moves, "no extra positioning on a settled desktop");
        }
    }

    private static void BriefEmpty()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            var previous = f.SelectionSnapshot;
            int clears = v.ClearCalls, masks = v.MaskCalls;
            v.Empty(); f.ViewChanged(); f.Apply(Group, 30); f.Apply(Group, 75);
            Check(v.Hides(First) && !v.Hides(Second) && clears == v.ClearCalls && f.NeedsRetry, "zero-count gap keeps the original verified region");
            Check(f.SelectionSnapshot == null, "stale marquee hit targets are suspended during refresh");
            f.ApplyDesktopSelection(previous, v.Desktop, false, false);
            Check(v.Selections == 0, "marquee started on an older snapshot does not alter selection");
            v.Full(false); f.Apply(Group, 110);
            Check(!f.NeedsRetry && f.SelectionSnapshot != null && v.MaskCalls == masks && v.ClearCalls == clears,
                "the unchanged inventory recovers without removing or repainting its holes");
            f.ApplyDesktopSelection(f.SelectionSnapshot, v.Desktop, false, false);
            Check(v.Selected.SequenceEqual(new[] { Loose }), "recovered marquee selects the loose file and excludes the grouped file");
        }
    }

    private static void TransientFailures()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.FailItems = true; f.ViewChanged(); f.Apply(Group, 25);
            Check(v.Hides(First) && f.NeedsRetry && f.SelectionSnapshot == null, "short shell COM failure retains the verified hole");
            v.FailItems = false; f.Apply(Group, 65);
            Check(!f.NeedsRetry && f.SelectionSnapshot != null && v.ClearCalls == 0, "shell inventory retry restores hit targets without flashing");
            v.FailVisual = true; f.ViewChanged(); f.Apply(Group, 110); f.Apply(Group, 650);
            Check(v.Hides(First) && f.NeedsRetry, "when shell identities/positions still match, temporary MSAA lag retains the hole");
            v.FailVisual = false; f.Apply(Group, 760);
            Check(!f.NeedsRetry && f.SelectionSnapshot != null && v.ClearCalls == 0, "MSAA recovery does not clear the region");
            v.InvalidChild = true;
            f.ViewChanged();
            f.Apply(Group, 950);
            Check(f.NeedsRetry && f.SelectionSnapshot == null && v.Hides(First),
                "accName E_INVALIDARG during desktop refresh is retried without opening a modal exception dialog");
            v.InvalidChild = false;
            f.Apply(Group, 990);
            Check(!f.NeedsRetry && f.SelectionSnapshot != null && v.ClearCalls == 0,
                "the next complete desktop scan restores normal input after an invalid MSAA child");
        }
    }

    private static void MissingRegion()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.RegionPresent = false;
            Check(v.OwnsMask && !v.HasAppliedRegion(), "Explorer can discard the region while the ownership marker survives");
            f.Apply(Group, 90);
            Check(v.MaskCalls == 2 && v.ClearCalls == 0 && v.Hides(First) && !v.Hides(Second),
                "routine poll detects the missing region and reapplies it before the full scan deadline");
        }
    }

    private static void PartialAndMoved()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.LooseOnly(Second); f.ViewChanged(); f.Apply(Group, 40);
            Check(v.Hides(First) && v.ClearCalls == 0 && f.NeedsRetry, "temporary omission of the grouped row keeps a safe, unoccupied hole");
            v.LooseOnly(First); f.ViewChanged(); f.Apply(Group, 70);
            Check(!v.Hides(First), "a visible item moved into that hole is immediately exposed");
            v.Full(true); f.ViewChanged(); f.Apply(Group, 100);
            Check(!v.Hides(First) && v.Hides(Second), "recovered rows build a new hole at the collected item's new location");
        }
    }

    private static void MissingDuringRefresh()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.RegionPresent = false;
            v.Empty();
            f.ViewChanged(); f.Apply(Group, 35);
            Check(f.NeedsRetry && f.SelectionSnapshot == null,
                "a reset region and a rebuilding list keep the short retry active even without another shell event");
            v.Full(false);
            f.Apply(Group, 75);
            Check(!f.NeedsRetry && v.Hides(First) && !v.Hides(Second),
                "the immediate retry repairs the region as soon as the original inventory becomes available");
        }
    }

    private static void StaleVisualRows()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            var outdated = v.Visual;
            v.Full(true); v.Visual = outdated;
            f.ViewChanged(); f.Apply(Group, 35);
            Check(!v.Hides(First), "conflicting PIDL and old MSAA locations never keep a hole over the newly moved loose file");
            Check(f.NeedsRetry, "clearing an unsafe old hole keeps a short retry pending for the grouped file");
            v.SyncVisual(); f.Apply(Group, 80);
            Check(v.Hides(Second) && !v.Hides(First), "matching shell and accessibility locations restore the new mask");
        }
    }

    private static void BoundedAndRestore()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.Empty(); f.ViewChanged(); f.Apply(Group, 30); f.Apply(Group, 5000);
            Check(!v.OwnsMask && f.SelectionSnapshot == null && !f.NeedsRetry, "a genuinely empty desktop eventually releases the old region");
            v.Full(false); f.ViewChanged(); f.Apply(Group, 5050);
            Check(v.Hides(First), "new stable items are filtered again after the release");
            v.RefuseClear = true;
            Check(!f.Restore() && v.OwnsMask, "a failed cleanup can be retried with the same view");
            v.RefuseClear = false;
            Check(f.Restore() && !v.OwnsMask && f.SelectionSnapshot == null, "retrying explicit restoration clears both the mask and selection snapshot");
            f.Apply(Group, 5300);
        }
        Check(!v.OwnsMask && !v.RegionPresent, "disposing the filter restores all icons");
    }

    private static void StaleMarquee()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            const string next = @"C:\qa\other.txt";
            var third = new Point(300, 30);
            v.Shell = v.Shell.Concat(new[] { new DesktopView.DesktopItem { Index = 2, Name = "other.txt", Path = next, Position = third } }).ToArray();
            v.SyncVisual(); f.ViewChanged(); f.Apply(Group, 30);
            v.Shell[1].Position = third;
            v.Shell[2].Position = Second;
            f.ViewChanged(); f.Apply(Group, 65);
            var area = new Rectangle(v.Desktop.X + Second.X, v.Desktop.Y + Second.Y, 46, 54);
            if (f.SelectionSnapshot != null) f.ApplyDesktopSelection(f.SelectionSnapshot, area, false, false);
            Check(!v.Selected.Contains(Loose), "old accessibility rows cannot redirect selection onto a file that moved outside the selection box");
            v.SyncVisual(); f.ViewChanged(); f.Apply(Group, 120);
            Check(f.SelectionSnapshot != null, "valid marquee snapshot is available after the visual rows settle");
            f.ApplyDesktopSelection(f.SelectionSnapshot, area, false, false);
            Check(v.Selected.SequenceEqual(new[] { next }), "marquee selects the correct loose file at its final position");
        }
    }

    private static void DuplicateLabels()
    {
        var v = new Fake();
        foreach (var item in v.Shell) item.Name = "同名项目";
        v.SyncVisual();
        using (var f = Ready(v))
        {
            Check(f.SelectionSnapshot.Targets.Length == 1 && f.SelectionSnapshot.Targets[0].Item.Path == Loose,
                "duplicate labels keep one visible target by matching the shell position to the native row");
            v.Shell[0].Position = Second;
            v.Shell[1].Position = First;
            v.SyncVisual(); f.ViewChanged(); f.Apply(Group, 35);
            Check(v.Hides(Second) && !v.Hides(First), "only the grouped file remains hidden after same-name items swap positions");
        }
    }

    private static void IncompletePositions()
    {
        var v = new Fake();
        using (var f = Ready(v))
        {
            v.Shell[1].Position = null;
            f.ViewChanged(); f.Apply(Group, 35);
            Check(f.SelectionSnapshot == null && f.NeedsRetry, "a loose file without a PIDL position suppresses the marquee snapshot and requests a short retry");
            v.Shell[1].Position = Second; f.Apply(Group, 75);
            Check(f.SelectionSnapshot != null && !f.NeedsRetry, "the retry recovers the selection targets without a second notification");

            foreach (var item in v.Shell) item.Name = "同名";
            v.SyncVisual();
            v.Visual[1].Bounds = v.Visual[0].Bounds;
            f.ViewChanged(); f.Apply(Group, 120);
            Check(!v.RegionPresent && f.SelectionSnapshot == null && f.NeedsRetry, "ambiguous duplicate rows with no usable cutout trigger a short retry");
            f.Apply(Group, 200);
            Check(f.NeedsRetry, "a repeated ambiguous sample within the grace period still requests a retry");
            f.Apply(Group, 520);
            Check(!f.NeedsRetry && !v.RegionPresent && f.SelectionSnapshot == null, "persistent ambiguity stops rapid retries and leaves both files visible");
        }
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int x, int y, int r, int b);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string key, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string key);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint kind, IntPtr window, int objectId, int child);

    private static void NativeRegion()
    {
        using (var form = new Form())
        using (var list = new ListView { Dock = DockStyle.Fill })
        {
            form.Controls.Add(list); form.Show();
            // Use only the production region comparison, with a HWND created here. Do not connect to Explorer or start its watchdog.
            var view = (DesktopView)FormatterServices.GetUninitializedObject(typeof(DesktopView));
            const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(DesktopView).GetField("list", fields).SetValue(view, list.Handle);
            string key = (string)typeof(DesktopView).GetField("OwnerProperty", BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue();
            IntPtr wanted = CreateRectRgn(2, 2, 102, 102);
            if (wanted == IntPtr.Zero) throw new Exception("Could not allocate local HRGN.");
            typeof(DesktopView).GetField("expectedRegion", fields).SetValue(view, wanted);
            try
            {
                if (!SetProp(list.Handle, key, new IntPtr(Process.GetCurrentProcess().Id))) throw new Exception("Could not set test HWND property.");
                AssignRegion(list.Handle, 102);
                Check(view.HasAppliedRegion(), "GetWindowRgn recognises an equal native region");
                AssignRegion(list.Handle, 99);
                Check(!view.HasAppliedRegion(), "an unequal native region with the same type is detected");
                if (SetWindowRgn(list.Handle, IntPtr.Zero, true) == 0) throw new Exception("Local reset failed.");
                Check(view.OwnsMask && !view.HasAppliedRegion(), "removing the native region is detected despite the surviving owner property");
            }
            finally { RemoveProp(list.Handle, key); view.Dispose(); }
        }
    }

    private static void AssignRegion(IntPtr w, int right)
    {
        IntPtr r = CreateRectRgn(2, 2, right, 102);
        if (r == IntPtr.Zero) throw new Exception("Local region allocation failed.");
        if (SetWindowRgn(w, r, true) == 0) { DeleteObject(r); throw new Exception("Local window rejected the region."); }
    }

    private static void NativeEvents()
    {
        using (var form = new Form())
        using (var list = new ListView())
        using (var other = new ListView())
        {
            form.Controls.AddRange(new Control[] { list, other }); form.Show(); Pump(80);
            int calls = 0;
            using (var refresh = new DesktopIconRefresh(delegate { calls++; }))
            {
                refresh.Watch(list.Handle);
                NotifyWinEvent(0x8004, other.Handle, -4, 0); NotifyWinEvent(0x8006, list.Handle, -4, 1);
                Pump(140);
                Check(calls == 0, "unrelated windows and selection-only events are ignored");
                for (int i = 0; i < 6; i++) NotifyWinEvent(0x8004, list.Handle, -4, 0);
                UntilCallback(() => calls > 0);
                Pump(100);
                Check(calls == 1, "native reorder burst on the tracked HWND produces one reconciliation");
                refresh.Watch(other.Handle);
                NotifyWinEvent(0x800b, list.Handle, -4, 1); Pump(100);
                Check(calls == 1, "a replaced view no longer schedules scans");
                NotifyWinEvent(0x800b, other.Handle, -4, 1);
                UntilCallback(() => calls > 1);
                Check(calls == 2, "a real location event on the replacement window reaches the handler");
                refresh.Schedule();
            }
            Pump(130); Check(calls == 2, "disposing the observer cancels its pending timer");
        }
    }

    private static void BackgroundAudit()
    {
        var main = new Fake(); var readOnly = new Fake();
        var uiThread = Thread.CurrentThread.ManagedThreadId;
        int workerThread = 0, callbacks = 0;
        using (var started = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var filter = Ready(main))
        using (var audit = new DesktopIconAudit(delegate {
            workerThread = Thread.CurrentThread.ManagedThreadId;
            started.Set();
            if (!release.WaitOne(3500)) throw new InvalidOperationException("Blocked idle audit.");
            return readOnly;
        }, delegate { callbacks++; filter.ViewChanged(); }))
        {
            var oldSelection = filter.SelectionSnapshot;
            int initialReads = main.ItemReads;
            filter.Apply(Group, 3100, audit: audit);
            Check(started.WaitOne(800) && workerThread != uiThread, "idle verification runs on another apartment");
            bool handled = false;
            using (var timer = new System.Windows.Forms.Timer { Interval = 25 })
            {
                timer.Tick += delegate { handled = true; };
                timer.Start();
                UntilCallback(() => handled);
                Check(handled && filter.SelectionSnapshot == oldSelection, "UI runs while Explorer is busy and verified selection stays usable");
            }
            main.LooseOnly(First);
            main.FailItems = true;
            main.RefuseClear = true;
            filter.Apply(Group, 6100, audit: audit);
            Check(filter.SelectionSnapshot == null, "an unavailable region lock disables stale selection immediately");
            main.RefuseClear = false;
            filter.Apply(Group, 7000, audit: audit);
            Check(filter.SelectionSnapshot == null && !main.RegionPresent && main.ItemReads == initialReads,
                "a stalled Explorer audit yields stale targets without a synchronous enumeration");
            // A missed native event will be detected by the worker. Its answer never writes an old mask.
            readOnly.Empty();
            release.Set();
            UntilCallback(() => callbacks != 0);
            Check(callbacks == 1 && main.MaskCalls == 1, "changed background inventory asks for a fresh UI scan without writing a mask");
            main.Full(false);
            main.FailItems = false;
            filter.Apply(Group, 7350, audit: audit);
            Check(filter.SelectionSnapshot != oldSelection && !filter.NeedsRetry, "the current native inventory is reconciled");
        }
    }

    private static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(5); } while (clock.ElapsedMilliseconds < milliseconds);
        Application.DoEvents();
    }

    private static void UntilCallback(Func<bool> received)
    {
        var clock = Stopwatch.StartNew();
        while (!received() && clock.ElapsedMilliseconds < 1500) Pump(10);
    }
}
