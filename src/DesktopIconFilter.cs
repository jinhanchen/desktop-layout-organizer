using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;
using Accessibility;

internal interface IDesktopIconView : IDisposable
{
    bool OwnsMask { get; }
    bool HasAppliedRegion();
    bool IsAlive { get; }
    IntPtr ListWindow { get; }
    int ListCount();
    Rectangle WindowBounds();
    DesktopView.DesktopItem[] Items(int count);
    DesktopView.VisualRow[] VisualRows(int count);
    bool AutoArrangeEnabled();
    Point IconSpacing();
    bool PositionIcons(DesktopIconLayout.Placement[] placements, int count, Func<bool> canPosition);
    HashSet<int> SelectedIndices();
    void SetSelectedIcons(DesktopView.DesktopItem[] items, int count);
    void Mask(Size size, IEnumerable<Rectangle> cutouts);
    bool ClearMask();
    void ResetAccessibility();
}

internal sealed class DesktopIconFilter : IDisposable
{
    private IDesktopIconView view;
    private readonly Func<IDesktopIconView> connect;
    internal DesktopIconFilter() : this(DesktopView.Connect) { }
    internal DesktopIconFilter(Func<IDesktopIconView> connect) { this.connect = connect; }
    internal void ViewChanged() { nextScan = 0; }
    internal bool NeedsRetry { get { return refreshFailureSince.HasValue || retryVisual; } }
    private HashSet<string> desired = new HashSet<string>(GroupItems.PathComparer);
    private int previousCount = -1;
    private long nextScan;
    private long? refreshFailureSince, visualMismatchSince;
    private bool retryVisual, waitingForAudit;
    private Rectangle[] rectangles = new Rectangle[0];
    private Rectangle previousBounds;
    private DesktopView.DesktopItem[] previousItems;
    private DesktopView.VisualRow[] previousRows;
    private string arrangedGeometry;
    private DesktopView.DesktopItem[] arrangedSnapshot;
    private bool arrangementPending;
    private Point arrangedSpacing;
    private bool shellAutoArrange;
    private string scannedGeometry;
    internal DesktopMarquee.Snapshot SelectionSnapshot { get; private set; }

    public void Apply(IEnumerable<string> groupedPaths, long now, Topology arrangement = null,
        Func<bool> canPosition = null, IntPtr expectedWindow = default(IntPtr),
        Rectangle[] groupBounds = null, DesktopIconAudit audit = null)
    {
        var requested = new HashSet<string>(groupedPaths, GroupItems.PathComparer);
        bool changed = !desired.SetEquals(requested);
        desired = requested;
        if (changed || arrangement == null) arrangedGeometry = null;
        if (desired.Count == 0 && (!changed || arrangement == null))
        {
            Restore();
            return;
        }
        if (view != null && (!view.IsAlive || (expectedWindow != IntPtr.Zero && expectedWindow != view.ListWindow)))
        {
            if (!Restore()) return;
        }
        if (audit != null && audit.TimedOut(now))
        {
            // Explorer missed a full audit interval. Yield stale hit targets while it
            // recovers; retry just the native region if the recovery lock was busy.
            SelectionSnapshot = null;
            if (rectangles.Length != 0 && view != null && view.ClearMask()) rectangles = new Rectangle[0];
            waitingForAudit = true;
            return;
        }
        if (waitingForAudit)
        {
            waitingForAudit = false;
            nextScan = 0;
        }
        string geometry = arrangement == null ? null : arrangement.GeometryKey + ":" +
            string.Join(";", (groupBounds ?? new Rectangle[0]).OrderBy(bounds => bounds.Left)
                .ThenBy(bounds => bounds.Top).ThenBy(bounds => bounds.Width).ThenBy(bounds => bounds.Height));
        bool canAudit = audit != null && nextScan != 0 && !visualMismatchSince.HasValue && !refreshFailureSince.HasValue &&
            (arrangement == null || shellAutoArrange || (!arrangementPending && arrangedGeometry == geometry));
        if ((now < nextScan || canAudit) && !changed && view != null && scannedGeometry == geometry)
        {
            try
            {
                if (previousCount == view.ListCount() && previousBounds == view.WindowBounds() &&
                    (rectangles.Length == 0 || view.HasAppliedRegion()))
                {
                    if (now < nextScan) return;
                    if (canAudit && audit.Queue(now, view.ListWindow, previousBounds, previousItems, previousRows,
                        arrangement == null || shellAutoArrange ? (Point?)null : arrangedSpacing,
                        arrangement != null && shellAutoArrange))
                    {
                        nextScan = now + 2500;
                        return;
                    }
                }
            }
            catch (InvalidOperationException) { Recover(now, false, true); return; }
        }

        // Explorer can temporarily expose an empty/incomplete inventory during F5.
        // Keep the verified holes across a short gap only until new identities/positions contradict them.
        bool holdLastMask = false, uncertain = !changed;
        try
        {
            if (view == null) view = connect();
            if (expectedWindow != IntPtr.Zero && expectedWindow != view.ListWindow)
                throw new InvalidOperationException("Explorer has not connected to the current desktop view.");
            int count = view.ListCount();
            Rectangle desktop = view.WindowBounds();
            uncertain = uncertain && desktop == previousBounds;
            if (count == 0 && previousCount > 0 && uncertain && rectangles.Length > 0)
            {
                Recover(now, false, true);
                return;
            }
            var items = view.Items(count);
            holdLastMask = !changed && desktop == previousBounds && SameIconPositions(previousItems, items);
            uncertain = false;
            if (arrangement != null)
                items = ArrangeVisibleIcons(arrangement, geometry, desktop, items, canPosition, groupBounds, ref holdLastMask);
            var visual = ReadVisualRows(count);
            var labels = StringComparer.OrdinalIgnoreCase;
            if (!items.Select(item => item.Name).OrderBy(name => name, labels)
                .SequenceEqual(visual.Select(row => row.Name).OrderBy(name => name, labels), labels))
                throw new InvalidOperationException("Desktop captions are not synchronized.");

            bool verifiedPositions = false, staleRows = false;
            var selected = new HashSet<DesktopView.VisualRow>();
            foreach (var group in items.Where(item => !string.IsNullOrEmpty(item.Name))
                .GroupBy(item => item.Name, labels))
            {
                var rows = visual.Where(row => labels.Equals(row.Name, group.Key)).ToArray();
                var picked = group.Where(item => item.Path != null && desired.Contains(item.Path)).ToArray();
                if (picked.Length == rows.Length)
                {
                    selected.UnionWith(rows);
                }
                else if (picked.Length > 0)
                {
                    if (!verifiedPositions)
                    {
                        holdLastMask = false;
                        VerifyPositions(desktop, items);
                        verifiedPositions = true;
                    }
                    // Two desktop items can show the same name. Match the shell PIDL's
                    // exact icon position to the native accessibility rectangle.
                    var assigned = new HashSet<DesktopView.VisualRow>();
                    var match = new Dictionary<DesktopView.DesktopItem, DesktopView.VisualRow>();
                    foreach (var item in group)
                    {
                        if (!item.Position.HasValue) break;
                        var position = item.Position.Value;
                        position.Offset(desktop.Left, desktop.Top);
                        var candidates = rows.Where(row => Rectangle.Inflate(row.Bounds, 8, 8).Contains(position)).ToArray();
                        if (candidates.Length != 1 || !assigned.Add(candidates[0])) break;
                        match.Add(item, candidates[0]);
                    }
                    if (assigned.Count == rows.Length)
                        foreach (var item in picked) selected.Add(match[item]);
                    else staleRows = true;
                }
            }
            // MSAA captions and positions may belong to different refresh frames. A visible
            // shell item at an old cutout always wins, even when the caption set is identical.
            var visibleAnchors = items.Where(i => i.Position.HasValue && (i.Path == null || !desired.Contains(i.Path)))
                .Select(i => Point.Add(i.Position.Value, new Size(desktop.Left, desktop.Top))).ToArray();
            var pickedAnchors = items.Where(i => i.Position.HasValue && i.Path != null && desired.Contains(i.Path))
                .ToLookup(i => i.Name, i => Point.Add(i.Position.Value, new Size(desktop.Left, desktop.Top)), labels);
            staleRows |= selected.RemoveWhere(row => row.Bounds.Width <= 0 || row.Bounds.Height <= 0 ||
                visibleAnchors.Any(pt => row.Bounds.Contains(pt)) ||
                !pickedAnchors[row.Name].Any(pt => Rectangle.Inflate(row.Bounds, 8, 8).Contains(pt))) > 0;
            var protectedBounds = visual.Where(row => !selected.Contains(row)).Select(row => row.Bounds).ToArray();
            var hiddenRows = new HashSet<DesktopView.VisualRow>(selected.Where(row =>
                row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                !protectedBounds.Any(other => other.IntersectsWith(row.Bounds))));
            var cut = hiddenRows.Select(row => row.Bounds)
                .Select(bounds => new Rectangle(bounds.X - desktop.X, bounds.Y - desktop.Y, bounds.Width, bounds.Height))
                .OrderBy(bounds => bounds.Top).ThenBy(bounds => bounds.Left).ToArray();
            if (!staleRows && !changed && count < previousCount && cut.Length < rectangles.Length && desktop == previousBounds &&
                !visibleAnchors.Any(pt => rectangles.Any(hole => hole.Contains(pt.X - desktop.X, pt.Y - desktop.Y))) &&
                !protectedBounds.Any(row => rectangles.Any(hole => new Rectangle(hole.X + desktop.X, hole.Y + desktop.Y,
                    hole.Width, hole.Height).IntersectsWith(row))))
            {
                // Missing rows can return at their old locations as Explorer finishes rebuilding.
                Recover(now, false, true);
                return;
            }
            if (!cut.SequenceEqual(rectangles) || previousBounds.Size != desktop.Size || (cut.Length > 0 && !view.HasAppliedRegion()))
            {
                if (cut.Length == 0)
                {
                    if (!view.ClearMask()) throw new InvalidOperationException("Explorer did not clear the desktop icon region.");
                }
                else
                {
                    if (!verifiedPositions)
                    {
                        holdLastMask = false;
                        VerifyPositions(desktop, items);
                    }
                    view.Mask(desktop.Size, cut);
                }
                rectangles = cut;
            }
            var targets = cut.Length == 0 ? null : SelectionTargets(items, visual, desktop, ref staleRows);
            SelectionSnapshot = targets == null || staleRows ? null : new DesktopMarquee.Snapshot {
                Window = view.ListWindow, Desktop = desktop, TotalItems = count,
                IconBounds = visual.Where(row => !hiddenRows.Contains(row)).Select(row => row.Bounds).ToArray(),
                Targets = targets
            };
            previousBounds = desktop;
            previousItems = items;
            previousRows = visual;
            previousCount = count;
            scannedGeometry = geometry;
            visualMismatchSince = staleRows ? visualMismatchSince ?? now : (long?)null;
            retryVisual = visualMismatchSince.HasValue && now - visualMismatchSince.Value < 350;
            nextScan = retryVisual ? 0 : now + (arrangementPending ? 900 : 2500);
            refreshFailureSince = null;
        }
        catch (COMException) { Recover(now, holdLastMask, uncertain); }
        catch (InvalidCastException) { Recover(now, holdLastMask, uncertain); }
        catch (RuntimeBinderException) { Recover(now, holdLastMask, uncertain); }
        catch (InvalidOperationException) { Recover(now, holdLastMask, uncertain); }
    }

    private DesktopMarquee.Target[] SelectionTargets(DesktopView.DesktopItem[] items, DesktopView.VisualRow[] visual,
        Rectangle bounds, ref bool staleRows)
    {
        var rows = visual.ToLookup(row => row.Name, StringComparer.OrdinalIgnoreCase);
        var targets = new List<DesktopMarquee.Target>();
        var assigned = new HashSet<DesktopView.VisualRow>();
        foreach (var item in items)
        {
            if (desired.Contains(item.Path)) continue;
            if (!item.Position.HasValue || string.IsNullOrEmpty(item.Name)) { staleRows = true; continue; }
            var candidates = rows[item.Name].ToArray();
            Point screen = item.Position.Value;
            screen.Offset(bounds.Location);
            candidates = candidates.Where(row => row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                Rectangle.Inflate(row.Bounds, 8, 8).Contains(screen)).ToArray();
            if (candidates.Length != 1 || !assigned.Add(candidates[0])) { staleRows = true; continue; }
            targets.Add(new DesktopMarquee.Target { Item = item, Bounds = candidates[0].Bounds });
        }
        return targets.ToArray();
    }

    internal void ApplyDesktopSelection(DesktopMarquee.Snapshot snapshot, Rectangle area, bool add, bool toggle)
    {
        if (snapshot != SelectionSnapshot || view == null || view.ListWindow != snapshot.Window) return;
        try
        {
            if (view.WindowBounds() != snapshot.Desktop || view.ListCount() != snapshot.TotalItems) return;
            if (area.IsEmpty && (add || toggle)) return;
            var prior = add || toggle ? view.SelectedIndices() : new HashSet<int>();
            var selected = snapshot.Targets.Where(target => {
                var bounds = target.Bounds;
                bool within = !area.IsEmpty && area.Contains(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                bool wasSelected = prior.Contains(target.Item.Index);
                return toggle ? within != wasSelected : within || wasSelected;
            }).Select(target => target.Item).ToArray();
            view.SetSelectedIcons(selected, snapshot.TotalItems);
        }
        catch (COMException) { }
        catch (InvalidOperationException) { }
    }

    private DesktopView.VisualRow[] ReadVisualRows(int count)
    {
        try { return view.VisualRows(count); }
        catch (ArgumentException error)
        {
            // MSAA maps E_INVALIDARG from accName/accLocation to ArgumentException
            // if a child disappears between reading the list count and its caption.
            throw new InvalidOperationException("Explorer changed its accessible desktop rows during refresh.", error);
        }
    }

    private void VerifyPositions(Rectangle desktop, DesktopView.DesktopItem[] items)
    {
        if (view.WindowBounds() != desktop || view.ListCount() != items.Length ||
            !SameIconPositions(items, view.Items(items.Length)))
            throw new InvalidOperationException("Explorer changed the desktop icons while reading the region.");
    }

    internal static bool SameIconPositions(DesktopView.DesktopItem[] earlier, DesktopView.DesktopItem[] current)
    {
        if (earlier == null || earlier.Length != current.Length) return false;
        for (int index = 0; index < current.Length; index++)
        {
            var before = earlier[index];
            var after = current[index];
            if (!before.Position.HasValue || before.Position != after.Position ||
                !StringComparer.OrdinalIgnoreCase.Equals(before.Path, after.Path) ||
                !StringComparer.Ordinal.Equals(before.Name, after.Name)) return false;
        }
        return true;
    }

    private static DesktopIconLayout.MonitorGrid[] MonitorGrids(Topology topology, Rectangle desktop,
        Point spacing, Rectangle[] reserved, DesktopView.VisualRow[] rows, DesktopView.DesktopItem[] items)
    {
        // GetSpacing describes one desktop view. MSAA item bounds and monitor work areas
        // are physical pixels. Only compare a monitor with rows anchored on that monitor.
        var positions = items.Where(i => i.Position.HasValue && !string.IsNullOrEmpty(i.Name))
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Position.Value, StringComparer.OrdinalIgnoreCase);
        var samples = new List<KeyValuePair<Point, Rectangle>>();
        foreach (var row in rows)
        {
            Point point;
            if (row.Name == null || !positions.TryGetValue(row.Name, out point)) continue;
            point.Offset(desktop.Location);
            if (Rectangle.Inflate(row.Bounds, 8, 8).Contains(point))
                samples.Add(new KeyValuePair<Point, Rectangle>(point, row.Bounds));
        }

        // The shell's row width normally equals the native horizontal pitch. Use the
        // observed pitch to distinguish primary-DPI and 96-DPI views on a mixed-DPI desktop.
        var displays = topology.Displays;
        var referenceDpi = displays.Select(d => d.Dpi).Concat(new[] { 96 }).Distinct()
            .OrderByDescending(dpi => displays.Sum(d => samples.Count(sample => d.Work.Contains(sample.Key) &&
                Math.Abs(sample.Value.Width - spacing.X * (double)d.Dpi / dpi) <= 1))).First();
        return displays.Select(display => {
            var pitch = new Point((int)Math.Round(spacing.X * (double)display.Dpi / referenceDpi),
                (int)Math.Round(spacing.Y * (double)display.Dpi / referenceDpi));
            var work = display.Work;
            var local = samples.Where(sample => work.Contains(sample.Key)).ToArray();
            // An expanded selection label may extend beyond its native cell temporarily.
            int width = UsualExtent(local.Select(s => s.Value.Right - s.Key.X), pitch.X);
            int height = UsualExtent(local.Select(s => s.Value.Bottom - s.Key.Y), pitch.Y);
            work.Offset(-desktop.X, -desktop.Y);
            return new DesktopIconLayout.MonitorGrid { Work = work, Spacing = pitch,
                Footprint = new Size(width, height), NativePitch = true };
        }).OrderByDescending(grid => reserved.Count(bounds => grid.Work.Contains(
            new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)))).ToArray();
    }

    private static int UsualExtent(IEnumerable<int> extents, int pitch)
    {
        var values = extents.Where(value => value > 0).OrderBy(value => value).ToArray();
        if (values.Length == 0) return Math.Max(1, pitch / 2);
        int typical = values[(values.Length - 1) / 2];
        if (values.Length >= 2 && typical > pitch) return typical;
        return Math.Min(pitch, values[values.Length - 1]);
    }

    private bool PositionsOnSameScreens(DesktopView.DesktopItem[] items, Rectangle desktop, Topology topology,
        Rectangle[] reserved)
    {
        if (arrangedSnapshot == null || arrangedSnapshot.Length != items.Length) return false;
        for (int i = 0; i < items.Length; i++)
        {
            var before = arrangedSnapshot[i];
            var after = items[i];
            if (!before.Position.HasValue || !after.Position.HasValue || before.Path != after.Path || before.Name != after.Name)
                return false;
            if (before.Position == after.Position) continue;
            var was = Point.Add(before.Position.Value, new Size(desktop.Location));
            var now = Point.Add(after.Position.Value, new Size(desktop.Location));
            if (!topology.Displays.Any(d => d.Work.Contains(was) && d.Work.Contains(now)) ||
                ((after.Path == null || !desired.Contains(after.Path)) && reserved.Any(b => b.Contains(after.Position.Value))))
                return false;
        }
        return true;
    }

    private DesktopView.DesktopItem[] ArrangeVisibleIcons(Topology topology, string geometry, Rectangle desktop,
        DesktopView.DesktopItem[] items, Func<bool> canPosition, Rectangle[] groupBounds, ref bool holdLastMask)
    {
        bool movingIcons = false;
        try
        {
            shellAutoArrange = view.AutoArrangeEnabled();
            if (shellAutoArrange)
            {
                arrangedGeometry = null;
                arrangementPending = false;
                return items;
            }
            var spacing = view.IconSpacing();
            var reserved = (groupBounds ?? new Rectangle[0]).Select(bounds => {
                bounds.Offset(-desktop.X, -desktop.Y);
                return bounds;
            }).ToArray();
            var prior = arrangedGeometry == geometry && arrangedSpacing == spacing ? arrangedSnapshot : null;
            if (!arrangementPending && prior != null && PositionsOnSameScreens(items, desktop, topology, reserved))
            {
                arrangedSnapshot = items;
                return items;
            }
            arrangementPending = true;
            if (spacing.X <= 0 || spacing.Y <= 0 || topology.Displays.Length == 0) return items;
            var grids = MonitorGrids(topology, desktop, spacing, reserved, ReadVisualRows(items.Length), items);
            var placements = DesktopIconLayout.Pack(items, desired, grids, reserved, prior);
            if (placements == null) return items;
            if (placements.Length > 0)
            {
                movingIcons = true;
                holdLastMask = false;
                if (!view.PositionIcons(placements, items.Length, canPosition)) return items;
                items = view.Items(items.Length);
                var remaining = DesktopIconLayout.Pack(items, desired, grids, reserved, prior);
                if (remaining == null || remaining.Length > 0) return items;
            }
            arrangedGeometry = geometry;
            arrangedSnapshot = items;
            arrangementPending = false;
            arrangedSpacing = spacing;
        }
        catch (COMException)
        {
            arrangedGeometry = null;
            if (movingIcons) throw;
        }
        catch (InvalidOperationException)
        {
            arrangedGeometry = null;
            if (movingIcons) throw;
        }
        return items;
    }

    private void Recover(long now, bool holdLastMask, bool uncertain)
    {
        if (!refreshFailureSince.HasValue) refreshFailureSince = now;
        SelectionSnapshot = null;
        int grace = holdLastMask ? 2700 : uncertain ? 350 : 0;
        if (view != null && view.IsAlive && rectangles.Length != 0 && now - refreshFailureSince.Value < grace)
        {
            // Shell accessibility can lag the native list while Explorer is changing it.
            // Leave the last validated region in place while taking a fresh accessibility snapshot.
            view.ResetAccessibility();
            nextScan = 0;
            return;
        }
        Restore();
    }

    public bool Restore()
    {
        SelectionSnapshot = null;
        if (view != null)
        {
            if (!view.ClearMask()) return false;
            view.Dispose();
            view = null;
        }
        previousCount = -1;
        waitingForAudit = false;
        previousItems = null;
        arrangedSnapshot = null;
        arrangementPending = false;
        previousRows = null;
        visualMismatchSince = null;
        retryVisual = false;
        rectangles = new Rectangle[0];
        arrangedGeometry = null;
        refreshFailureSince = null;
        nextScan = 0;
        return true;
    }

    public void Dispose() { Restore(); }
}
internal sealed class DesktopView : IDesktopIconView
{
    private readonly ShellView shell;
    private readonly FolderView folder;
    private readonly IntPtr list;
    private IAccessible accessible;
    internal sealed class DesktopItem
    {
        public string Name;
        public string Path;
        public string ShellParsingName;
        public bool? RecycleBinFull;
        public int LogicalIconSize;
        public int? VisualTopInset;
        public Point? Position;
        public int Index;
    }
    internal sealed class VisualRow
    {
        public string Name;
        public Rectangle Bounds;
    }

    private const string OwnerProperty = "DesktopLayoutOrganizer.VisibleIconRegion";
    private static readonly IntPtr Owner = new IntPtr(Process.GetCurrentProcess().Id);
    private static readonly Mutex RegionGate = new Mutex(false, @"Local\DesktopLayoutOrganizer.IconRegion");
    private static readonly HashSet<IntPtr> WatchedWindows = new HashSet<IntPtr>();
    private IntPtr expectedRegion;
    public bool OwnsMask { get { return GetProp(list, OwnerProperty) == Owner; } }
    public bool HasAppliedRegion()
    {
        if (!OwnsMask || expectedRegion == IntPtr.Zero) return false;
        var actual = CreateRectRgn(0, 0, 0, 0);
        if (actual == IntPtr.Zero) return false;
        try { return GetWindowRgn(list, actual) != 0 && EqualRgn(expectedRegion, actual); }
        finally { DeleteObject(actual); }
    }
    [DllImport("gdi32.dll")] private static extern bool EqualRgn(IntPtr a, IntPtr b);
    public bool IsAlive { get { return IsWindow(list); } }
    public IntPtr ListWindow { get { return list; } }

    private const int NoHung = 2;
    private const uint FilePathName = 0x80058000;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    private interface Services
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr value);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E2-0000-0000-C000-000000000046")]
    private interface Browser
    {
        // Unused inherited methods are declared only to preserve vtable positions.
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out IntPtr view);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E3-0000-0000-C000-000000000046")]
    private interface ShellView
    {
        [PreserveSig] int GetWindow(out IntPtr handle);
        void ContextSensitiveHelp();
        void TranslateAccelerator();
        void EnableModeless();
        void UIActivate();
        [PreserveSig] int Refresh();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE")]
    private interface FolderView
    {
        void GetCurrentViewMode();
        void SetCurrentViewMode();
        void GetFolder();
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        void Items();
        void GetSelectionMarkedItem();
        void GetFocusedItem();
        [PreserveSig] int GetItemPosition(IntPtr pidl, out Point point);
        [PreserveSig] int GetSpacing(out Point spacing);
        void GetDefaultSpacing();
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int index, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pidls,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] Point[] positions, uint flags);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1af3a467-214f-4298-908e-06b03e0b39f9")]
    private interface FolderView2
    {
        void _VtblGap1_33(); // 14 IFolderView members and 19 methods up to SetViewModeAndIconSize
        [PreserveSig] int GetViewModeAndIconSize(out uint mode, out int size);
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint mode, out IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr parameter, IntPtr unused,
        uint flags, uint timeout, out UIntPtr result);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr window, string name);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr target, IntPtr left, IntPtr right, int operation);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    private DesktopView(object view)
    {
        shell = (ShellView)view;
        folder = (FolderView)view;
        IntPtr handle;
        Marshal.ThrowExceptionForHR(shell.GetWindow(out handle));
        list = FindWindowEx(handle, IntPtr.Zero, "SysListView32", null);
        if (list == IntPtr.Zero) throw new InvalidOperationException("The desktop icon view is not available.");
    }

    public static DesktopView Connect()
    {
        object app = null, windows = null, desktop = null, browser = null, view = null;
        try
        {
            app = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            windows = ((dynamic)app).Windows();
            int hwnd = 0;
            desktop = ((dynamic)windows).FindWindowSW(0, null, 8, ref hwnd, 1);
            if (desktop == null || hwnd == 0) throw new InvalidOperationException("Explorer is not ready.");
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var browserId = typeof(Browser).GUID;
            IntPtr pointer;
            Marshal.ThrowExceptionForHR(((Services)desktop).QueryService(ref service, ref browserId, out pointer));
            browser = TakeObject(pointer);
            Marshal.ThrowExceptionForHR(((Browser)browser).QueryActiveShellView(out pointer));
            view = TakeObject(pointer);
            var connected = new DesktopView(view);
            view = null;
            return connected;
        }
        finally
        {
            Release(view);
            Release(browser);
            Release(desktop);
            Release(windows);
            Release(app);
        }
    }

    private static object TakeObject(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("Explorer view is not available.");
        try { return Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static void Release(object obj)
    {
        if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    public int ListCount()
    {
        UIntPtr count;
        // LVM_GETITEMCOUNT
        if (SendMessageTimeout(list, 0x1004, IntPtr.Zero, IntPtr.Zero, NoHung, 500, out count) == IntPtr.Zero ||
            count.ToUInt64() > int.MaxValue)
            throw new InvalidOperationException("Desktop list did not respond.");
        return (int)count.ToUInt64();
    }

    public string[] Paths(int count)
    {
        return ReadItems(count, false).Select(item => item.Path).ToArray();
    }

    public DesktopItem[] Items(int count) { return ReadItems(count, true); }

    internal DesktopItem[] Inventory()
    {
        var items = Items(ListCount());
        if (items.Length == 0 || !items[0].Position.HasValue) return items;
        // IFolderView reports the image anchor. Explorer adds an inset to the
        // selection rectangle, which can differ from a plain list view at high DPI.
        try
        {
            var first = VisualRows(1)[0];
            int inset = first.Bounds.Top - WindowBounds().Top - items[0].Position.Value.Y;
            if (first.Name == items[0].Name && first.Bounds.Height > 0 && Math.Abs(inset) <= 24)
                foreach (var item in items) item.VisualTopInset = inset;
        }
        catch (ExternalException) { }
        catch (InvalidOperationException) { }
        catch (ArgumentException) { }
        return items;
    }

    private DesktopItem[] ReadItems(int count, bool includeNames)
    {
        int shellCount;
        Marshal.ThrowExceptionForHR(folder.ItemCount(2, out shellCount));
        if (shellCount != count) throw new InvalidOperationException("Desktop list and shell view are out of sync.");
        var items = new DesktopItem[count];
        int logicalSize = 0;
        var extended = includeNames ? folder as FolderView2 : null;
        uint mode;
        if (extended != null && extended.GetViewModeAndIconSize(out mode, out logicalSize) < 0) logicalSize = 0;
        for (int index = 0; index < count; index++)
        {
            IntPtr pidl;
            if (folder.Item(index, out pidl) < 0 || pidl == IntPtr.Zero)
                throw new InvalidOperationException("Desktop item disappeared.");
            try
            {
                items[index] = new DesktopItem { Index = index, Path = PidlName(pidl, FilePathName),
                    Name = includeNames ? PidlName(pidl, 0) : null, LogicalIconSize = logicalSize };
                if (includeNames)
                {
                    if (items[index].Path == null)
                        items[index].ShellParsingName = PidlName(pidl, 0x80028000); // SIGDN_DESKTOPABSOLUTEPARSING
                    if (StringComparer.OrdinalIgnoreCase.Equals(items[index].ShellParsingName, ShellIcons.RecycleBinName))
                        items[index].RecycleBinFull = ShellIcons.RecycleBinHasItems();
                    Point location;
                    if (folder.GetItemPosition(pidl, out location) >= 0) items[index].Position = location;
                }
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        return items;
    }

    private static string PidlName(IntPtr pidl, uint mode)
    {
        IntPtr value;
        if (SHGetNameFromIDList(pidl, mode, out value) < 0 || value == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(value); }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    public Point IconSpacing()
    {
        Point spacing;
        Marshal.ThrowExceptionForHR(folder.GetSpacing(out spacing));
        return spacing;
    }

    public bool AutoArrangeEnabled()
    {
        int result = folder.GetAutoArrange();
        Marshal.ThrowExceptionForHR(result);
        return result == 0;
    }

    public bool PositionIcons(DesktopIconLayout.Placement[] placements, int count, Func<bool> canPosition = null)
    {
        // Honor Explorer's own Auto Arrange mode if the user explicitly selected it.
        if (AutoArrangeEnabled()) return false;
        if (ListCount() != count) throw new InvalidOperationException("Desktop item count changed before arranging.");
        var pidls = new IntPtr[placements.Length];
        try
        {
            for (int i = 0; i < placements.Length; i++)
            {
                var item = placements[i].Item;
                Marshal.ThrowExceptionForHR(folder.Item(item.Index, out pidls[i]));
                Point position;
                if (pidls[i] == IntPtr.Zero ||
                    !StringComparer.OrdinalIgnoreCase.Equals(item.Path, PidlName(pidls[i], FilePathName)) ||
                    !StringComparer.OrdinalIgnoreCase.Equals(item.Name, PidlName(pidls[i], 0)) ||
                    folder.GetItemPosition(pidls[i], out position) < 0 || position != item.Position.Value)
                    throw new InvalidOperationException("Desktop items changed before arranging.");
            }
            if (ListCount() != count) throw new InvalidOperationException("Desktop item count changed during arranging.");
            if (canPosition != null && !canPosition()) return false;
            // Explorer keeps the new-folder name in a native in-place edit control.
            // Leave the item there until the name is committed, then retry the pending pack.
            UIntPtr editor;
            if (SendMessageTimeout(list, 0x1018, IntPtr.Zero, IntPtr.Zero, NoHung, 120, out editor) == IntPtr.Zero ||
                editor != UIntPtr.Zero) return false;
            const uint positionItem = 0x80;
            Marshal.ThrowExceptionForHR(folder.SelectAndPositionItems((uint)pidls.Length, pidls,
                placements.Select(move => move.Position).ToArray(), positionItem));
            return true;
        }
        finally
        {
            foreach (var pidl in pidls)
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    public HashSet<int> SelectedIndices()
    {
        var indices = new HashSet<int>();
        int index = -1;
        while (true)
        {
            UIntPtr result;
            if (SendMessageTimeout(list, 0x100c, new IntPtr(index), new IntPtr(2), NoHung, 120, out result) == IntPtr.Zero)
                throw new InvalidOperationException("Explorer selection is not available.");
            index = unchecked((int)result.ToUInt64());
            if (index < 0 || !indices.Add(index)) return indices;
        }
    }

    public void SetSelectedIcons(DesktopItem[] items, int count)
    {
        var pidls = new IntPtr[items.Length];
        try
        {
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                Marshal.ThrowExceptionForHR(folder.Item(item.Index, out pidls[i]));
                Point position;
                if (pidls[i] == IntPtr.Zero ||
                    !StringComparer.OrdinalIgnoreCase.Equals(item.Path, PidlName(pidls[i], FilePathName)) ||
                    !StringComparer.OrdinalIgnoreCase.Equals(item.Name, PidlName(pidls[i], 0)) ||
                    folder.GetItemPosition(pidls[i], out position) < 0 || position != item.Position.Value)
                    return;
            }
            if (ListCount() != count) return;
            const uint select = 1, deselectOthers = 4;
            Marshal.ThrowExceptionForHR(folder.SelectItem(-1, deselectOthers));
            if (pidls.Length > 0) Marshal.ThrowExceptionForHR(folder.SelectAndPositionItems((uint)pidls.Length, pidls,
                null, select));
        }
        finally
        {
            foreach (var pidl in pidls)
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    public Rectangle WindowBounds()
    {
        NativeRect bounds;
        if (!GetWindowRect(list, out bounds)) throw new InvalidOperationException("Desktop window bounds are unavailable.");
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    public VisualRow[] VisualRows(int count)
    {
        if (accessible == null)
        {
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(list, 0xfffffffc, ref iid, out accessible));
            if (accessible == null) throw new InvalidOperationException("Desktop accessibility view is unavailable.");
        }
        var rows = new VisualRow[count];
        for (int i = 0; i < count; i++)
        {
            int x, y, width, height;
            accessible.accLocation(out x, out y, out width, out height, i + 1);
            rows[i] = new VisualRow { Name = accessible.get_accName(i + 1),
                Bounds = new Rectangle(x, y, width, height) };
        }
        return rows;
    }

    public void Mask(Size size, IEnumerable<Rectangle> cutouts)
    {
        if (!EnterRegionGate()) throw new InvalidOperationException("Desktop region recovery is busy.");
        IntPtr region = IntPtr.Zero, comparison = IntPtr.Zero;
        try
        {
            region = CreateRectRgn(0, 0, size.Width, size.Height);
            if (region == IntPtr.Zero) throw new InvalidOperationException("Could not allocate the desktop icon region.");
            if (OwnsMask && YieldToForeignRegion())
                throw new InvalidOperationException("Another desktop tool replaced the icon region.");
            if (!OwnsMask)
            {
                IntPtr other = GetProp(list, OwnerProperty);
                if (other != IntPtr.Zero && !RestoreWindowLocked(list, other))
                    throw new InvalidOperationException("The previous desktop mask is still in use.");
                IntPtr current = CreateRectRgn(0, 0, 1, 1);
                if (current == IntPtr.Zero) throw new InvalidOperationException("Could not inspect the desktop region.");
                try
                {
                    if (GetWindowRgn(list, current) != 0)
                        throw new InvalidOperationException("The native desktop has a custom region.");
                }
                finally { DeleteObject(current); }
            }
            foreach (var box in cutouts)
            {
                IntPtr hole = CreateRectRgn(box.Left, box.Top, box.Right, box.Bottom);
                if (hole == IntPtr.Zero) throw new InvalidOperationException("Could not allocate an icon cutout.");
                try
                {
                    if (CombineRgn(region, region, hole, 4) == 0)
                        throw new InvalidOperationException("Could not apply an icon cutout.");
                }
                finally { DeleteObject(hole); }
            }
            if (!WatchedWindows.Contains(list))
            {
                using (var watchdog = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    "--restore-view " + Owner.ToInt64() + " " + list.ToInt64()) {
                        UseShellExecute = false, CreateNoWindow = true }))
                {
                    if (watchdog == null) throw new InvalidOperationException("Desktop recovery helper did not start.");
                }
                WatchedWindows.Add(list);
            }
            comparison = CreateRectRgn(0, 0, 0, 0);
            if (comparison == IntPtr.Zero || CombineRgn(comparison, region, IntPtr.Zero, 5) == 0)
                throw new InvalidOperationException("Could not retain the desktop icon region.");
            if (!SetProp(list, OwnerProperty, Owner))
                throw new InvalidOperationException("Could not register the desktop icon region.");
            if (SetWindowRgn(list, region, true) == 0)
                throw new InvalidOperationException("Explorer did not accept the desktop icon region.");
            // Windows now owns this GDI handle.
            region = IntPtr.Zero;
            if (expectedRegion != IntPtr.Zero) DeleteObject(expectedRegion);
            expectedRegion = comparison;
            comparison = IntPtr.Zero;
        }
        finally
        {
            if (comparison != IntPtr.Zero) DeleteObject(comparison);
            if (region != IntPtr.Zero) DeleteObject(region);
            RegionGate.ReleaseMutex();
        }
    }

    public static bool IsNativeWindow(IntPtr handle) { return IsWindow(handle); }

    // Called with RegionGate held. Explorer may reset to no region or a full rectangle.
    // A different custom shape belongs to its writer even when our HWND property survived.
    private bool YieldToForeignRegion()
    {
        if (!OwnsMask) return false;
        IntPtr actual = CreateRectRgn(0, 0, 0, 0);
        if (actual == IntPtr.Zero) throw new InvalidOperationException("Could not inspect the desktop region.");
        try
        {
            int kind = GetWindowRgn(list, actual);
            if (kind == 0 || (expectedRegion != IntPtr.Zero && EqualRgn(actual, expectedRegion))) return false;
            NativeRect bounds;
            if (kind == 2 && GetWindowRect(list, out bounds))
            {
                var full = CreateRectRgn(0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                if (full != IntPtr.Zero)
                {
                    try { if (EqualRgn(actual, full)) return false; }
                    finally { DeleteObject(full); }
                }
            }
            RemoveProp(list, OwnerProperty);
            return true;
        }
        finally { DeleteObject(actual); }
    }

    public bool ClearMask()
    {
        if (!EnterRegionGate()) return false;
        try { return YieldToForeignRegion() || RestoreWindowLocked(list, Owner); }
        catch (InvalidOperationException) { return false; }
        finally { RegionGate.ReleaseMutex(); }
    }

    private static bool EnterRegionGate()
    {
        try { return RegionGate.WaitOne(1600); }
        catch (AbandonedMutexException) { return true; }
    }

    public static bool RestoreWindow(IntPtr handle, IntPtr owner)
    {
        if (!EnterRegionGate()) return false;
        try { return RestoreWindowLocked(handle, owner); }
        finally { RegionGate.ReleaseMutex(); }
    }

    private static bool RestoreWindowLocked(IntPtr handle, IntPtr owner)
    {
        if (!IsWindow(handle) || GetProp(handle, OwnerProperty) != owner) return true;
        if (SetWindowRgn(handle, IntPtr.Zero, true) == 0) return false;
        RemoveProp(handle, OwnerProperty);
        return true;
    }

    public void ResetAccessibility()
    {
        Release(accessible);
        accessible = null;
    }

    public void Dispose()
    {
        if (expectedRegion != IntPtr.Zero) { DeleteObject(expectedRegion); expectedRegion = IntPtr.Zero; }
        ResetAccessibility();
        Release(shell);
    }
}












