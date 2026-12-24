using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// An Explorer child window that owns its item list. Closing it reveals the original view.
internal sealed class DesktopLayerWindow : Control
{
    private readonly IntPtr host;
    private readonly IconList icons = new IconList();
    private readonly ImageList images = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
    private readonly Dictionary<string, int> imageIndices = new Dictionary<string, int>(GroupItems.PathComparer);
    private readonly Dictionary<string, DateTime> refreshAfter = new Dictionary<string, DateTime>(GroupItems.PathComparer);
    private readonly Stack<int> freeImages = new Stack<int>();
    private readonly Dictionary<int, byte[]> imageDigests = new Dictionary<int, byte[]>();
    private readonly System.Security.Cryptography.SHA256Cng digest = new System.Security.Cryptography.SHA256Cng();
    private byte[] pixelBuffer;
    private readonly AppearanceSettings wallpaperSettings = new AppearanceSettings { Blur = 0, Transparency = 100 };
    private Glass wallpaper;
    internal bool MenuOpen { get; private set; }
    private Bitmap wallpaperFrame;
    private bool composingWallpaper;
    private bool highContrast;
    private Rectangle screenArea;
    private DesktopView.DesktopItem[] displayed;
    internal int ArtworkRevision { get; private set; }
    private DesktopView.DesktopItem[] pendingLayout;
    private long pendingSince, pendingDeadline;
    private ILookup<string, ListViewItem> artworkRows;
    private Point sourceOffset;
    private Rectangle[] reservedAreas = new Rectangle[0];
    private Rectangle[] workAreas = new Rectangle[0];
    private Point[] groupedSlots = new Point[0];

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader // NMHDR
    {
        public IntPtr From, Id;
        public int Code;
        // NMHDR includes trailing alignment padding on x64.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListClick // NMITEMACTIVATE
    {
        public NotificationHeader Header;
        public int Item, SubItem;
        public uint NewState, OldState, Changed;
        public Point Action;
    }

    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint relation);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
        int width, int height, uint flags);

    internal DesktopLayerWindow(IntPtr host, int iconSize)
    {
        this.host = host;
        Visible = false;
        ResetImages(iconSize);
        icons.LargeImageList = images;
        Controls.Add(icons);
        icons.ContextRequest = ShowItemMenu;
        icons.PointerMenu = RequestPointerMenu;
        icons.MouseDown += delegate(object sender, MouseEventArgs args) {
            if ((args.Button == MouseButtons.Left || args.Button == MouseButtons.Right) && DesktopInput != null)
                DesktopInput();
        };
        icons.KeyDown += DesktopKeyDown;
        icons.LostFocus += delegate { if (DesktopBlur != null) DesktopBlur(); };
        icons.BeforeLabelEdit += BeginRename;
        icons.AfterLabelEdit += EndRename;
        icons.ItemActivate += delegate {
            var items = SelectedItems();
            if (ModifierKeys == Keys.Alt && items.Length == 1 && items[0].Path != null)
            {
                ShellItemMenu.SHObjectProperties(Handle, 2, items[0].Path, null);
                return;
            }
            if (items.Length > 15 && MessageBox.Show(this, "要同时打开选中的 " + items.Length + " 个项目吗？",
                "打开桌面项目", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return;
            foreach (var item in items) ItemLauncher.OpenDesktopItem(item);
        };
        icons.ItemDrag += delegate {
            icons.CancelChord();
            var paths = icons.SelectedItems.Cast<ListViewItem>()
                .Select(row => ((DesktopView.DesktopItem)row.Tag).Path).Where(path => path != null).ToArray();
            if (paths.Length > 0) icons.DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
        };
    }

    internal event Action RefreshRequested;
    internal event Action DesktopInput;
    internal event Action DesktopBlur;
    internal Func<ItemRename, string, IWin32Window, string> RenameItem;
    internal Func<Keys, bool> GroupKey;
    private ItemRename editing;
    internal bool InputBusy { get { return MenuOpen || editing != null; } }

    internal void FocusForGroup()
    {
        if (Visible && !icons.Focused) icons.Focus();
    }

    private void BeginRename(object sender, LabelEditEventArgs e)
    {
        e.CancelEdit = true;
        if (RenameItem == null || editing != null || e.Item < 0 || icons.SelectedItems.Count != 1) return;
        var row = icons.Items[e.Item];
        var item = row.Tag as DesktopView.DesktopItem;
        if (!row.Selected || item == null || string.IsNullOrEmpty(item.Path)) return;
        try
        {
            var edit = new ItemRename(item.Path, row.Text);
            LayerSurface.MakeEditorOpaque(icons.EditControl);
            editing = edit;
            e.CancelEdit = false;
            BeginInvoke(new Action(delegate {
                if (editing == edit) icons.SelectFileStem(edit);
            }));
        }
        catch (Exception error)
        {
            editing = null;
            e.CancelEdit = true;
            System.Diagnostics.Trace.WriteLine(error);
        }
    }

    private void EndRename(object sender, LabelEditEventArgs e)
    {
        var edit = editing;
        e.CancelEdit = true; // Explorer inventory owns the caption, even on a failed rename.
        if (edit == null || e.Label == null || e.Item < 0 || e.Item >= icons.Items.Count)
        {
            editing = null;
            return;
        }
        var row = icons.Items[e.Item];
        string value = e.Label;
        BeginInvoke(new Action(delegate {
            try
            {
                if (IsDisposed || RenameItem == null || row.ListView != icons) return;
                string renamed = RenameItem(edit, value, this);
                if (renamed == null || row.ListView != icons) return;
                var item = (DesktopView.DesktopItem)row.Tag;
                item.Path = renamed;
                item.Name = row.Text = value.Trim();
                artworkRows = null;
                displayed = null; // Rebuild image keys and bounds on the next inventory.
            }
            finally { editing = null; }
        }));
    }

    private void EditSelected()
    {
        if (icons.SelectedItems.Count != 1) return;
        var row = icons.SelectedItems[0];
        if (((DesktopView.DesktopItem)row.Tag).Path == null) return;
        icons.Focus();
        row.Focused = true;
        row.BeginEdit();
    }

    internal void ClearSelection()
    {
        icons.SelectedItems.Clear();
        var focus = icons.FocusedItem;
        if (focus != null) focus.Focused = false;
    }

    private void ResetImages(int pixels)
    {
        imageIndices.Clear();
        freeImages.Clear();
        imageDigests.Clear();
        refreshAfter.Clear();
        images.Images.Clear();
        images.ImageSize = new Size(pixels, pixels);
        using (var fallback = SystemIcons.Application.ToBitmap())
        {
            images.Images.Add(fallback);
            var handle = images.Handle; // Finish the native copy before disposing the bitmap.
        }
        displayed = null;
    }

    internal static int ImagePixels(int logicalSize, int dpi)
    {
        if (logicalSize <= 0 || logicalSize > 256) logicalSize = 48;
        return Math.Max(16, Math.Min(256, (logicalSize * dpi + 48) / 96));
    }

    private DesktopView.DesktopItem[] SelectedItems()
    {
        return icons.SelectedItems.Cast<ListViewItem>().Select(row => (DesktopView.DesktopItem)row.Tag).ToArray();
    }

    private void DesktopKeyDown(object sender, KeyEventArgs args)
    {
        if (InputBusy) return;
        if (GroupKey != null && GroupKey(args.KeyData)) { args.SuppressKeyPress = true; return; }
        if (DesktopInput != null && (args.KeyCode == Keys.Escape || args.KeyData == (Keys.Control | Keys.A) ||
            (args.KeyCode >= Keys.Left && args.KeyCode <= Keys.Down))) DesktopInput();
        switch (args.KeyData)
        {
            case Keys.F2:
                EditSelected();
                break;
            case Keys.Alt | Keys.Enter:
                var selected = SelectedItems();
                if (selected.Length == 1 && selected[0].Path != null)
                    ShellItemMenu.SHObjectProperties(Handle, 2, selected[0].Path, null);
                break;
            case Keys.Control | Keys.A:
                icons.BeginUpdate();
                try
                {
                    foreach (ListViewItem row in icons.Items) row.Selected = true;
                    if (icons.FocusedItem == null && icons.Items.Count > 0) icons.Items[0].Focused = true;
                }
                finally { icons.EndUpdate(); }
                break;
            case Keys.Escape:
                icons.SelectedItems.Clear();
                break;
            case Keys.Control | Keys.C:
            case Keys.Control | Keys.Shift | Keys.C:
                // Like file drag/drop, Ctrl+A followed by Copy must still work
                // when the selection also contains virtual icons such as This PC.
                var paths = SelectedItems().Select(item => item.Path).Where(path => !string.IsNullOrEmpty(path)).ToArray();
                if (paths.Length > 0) CopyPaths(paths, args.Shift);
                break;
            case Keys.F5:
                ArtworkRevision++;
                foreach (string key in imageIndices.Keys) refreshAfter[key] = DateTime.MinValue;
                if (RefreshRequested != null) RefreshRequested();
                break;
            default: return;
        }
        args.SuppressKeyPress = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Parent = host;
            parameters.Style = (parameters.Style & ~unchecked((int)0x80000000)) | 0x40000000;
            return parameters;
        }
    }

    internal bool UpdateDesktop(Rectangle area, Glass background, IntPtr source, DesktopView.DesktopItem[] items,
        Rectangle[] groups = null, Rectangle[] work = null, int pixels = 0, Point[] hiddenSlots = null)
    {
        if (InputBusy) return true;
        var position = new NativePoint { X = area.X, Y = area.Y };
        if (!ScreenToClient(host, ref position) || GetParent(Handle) != host) return false;
        var origin = new NativePoint();
        if (!ClientToScreen(source, ref origin)) return false;
        bool changed = screenArea != area || wallpaper != background;
        if (changed) ClearWallpaperFrame();
        screenArea = area;
        wallpaper = background;
        // HWND_TOP within DefView puts the layer above Explorer's icon list, below ordinary apps.
        var requestedBounds = new Rectangle(position.X, position.Y, area.Width, area.Height);
        if ((Bounds != requestedBounds || GetWindow(Handle, 3) != IntPtr.Zero) &&
            !SetWindowPos(Handle, IntPtr.Zero, position.X, position.Y, area.Width, area.Height, 0x0010))
            return false;
        if (icons.Handle == IntPtr.Zero) return false;
        icons.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.White;
        if (pixels > 0 && pixels != IconSize) ResetImages(pixels);
        if (icons.UseDesktopSelectionStyles(source)) displayed = null;
        groups = groups ?? new Rectangle[0];
        work = work ?? new[] { area };
        hiddenSlots = hiddenSlots ?? new Point[0];
        if (!reservedAreas.SequenceEqual(groups) || !workAreas.SequenceEqual(work) ||
            !groupedSlots.SequenceEqual(hiddenSlots))
        {
            groupedSlots = hiddenSlots;
            reservedAreas = groups;
            workAreas = work;
            displayed = null;
        }
        SetItems(items, new Point(origin.X - area.X, origin.Y - area.Y));
        if (changed) icons.Invalidate();
        if (!Visible)
        {
            // Prepare underneath Explorer so composing the background doesn't
            // leave a visible blank interval before the groups are presented.
            PrepareWallpaperFrame();
            if (IsDisposed || wallpaper != background || screenArea != area) return false;
            Show();
            Update();
            icons.Update();
        }
        return true;
    }

    internal static DesktopView.DesktopItem[] LooseItems(IEnumerable<DesktopView.DesktopItem> inventory,
        IEnumerable<string> grouped)
    {
        Point[] ignored;
        return LooseItems(inventory, grouped, out ignored);
    }

    internal static DesktopView.DesktopItem[] LooseItems(IEnumerable<DesktopView.DesktopItem> inventory,
        IEnumerable<string> grouped, out Point[] hiddenSlots)
    {
        var excluded = new HashSet<string>(grouped, GroupItems.PathComparer);
        var loose = new List<DesktopView.DesktopItem>();
        var slots = new List<Point>();
        foreach (var item in inventory)
        {
            if (item.Path != null && excluded.Contains(item.Path))
            {
                if (item.Position.HasValue) slots.Add(item.Position.Value);
            }
            else if (!string.IsNullOrEmpty(item.Name)) loose.Add(item);
        }
        hiddenSlots = slots.ToArray();
        return loose.ToArray();
    }

    // On a successful drop, remove the reference from the current list before
    // painting the new group cell. No shell round trip or desktop file change.
    internal void ExcludeGroupedItems(IEnumerable<string> paths)
    {
        if (IsDisposed || icons.Items.Count == 0) return;
        // A rename invalidates the layout snapshot before Explorer catches up.
        // The live rows already carry the new path and can be grouped immediately.
        var current = displayed ?? icons.Items.Cast<ListViewItem>()
            .Select(row => (DesktopView.DesktopItem)row.Tag).ToArray();
        Point[] released;
        var remaining = LooseItems(current, paths, out released);
        if (remaining.Length == current.Length) return;
        groupedSlots = groupedSlots.Concat(released).ToArray();
        SetItems(remaining, sourceOffset);
        icons.Update();
    }

    // Explorer may publish scrambled positions, several empty reads, and then
    // the old layout during one Refresh. Confirm disruptive changes over elapsed
    // time, not a number of WinEvents (a burst can arrive in a single frame).
    internal bool AwaitStableLayout(DesktopView.DesktopItem[] items, long now)
    {
        if (displayed == null || displayed.Length == 0 || items.Length > displayed.Length)
        {
            pendingLayout = null;
            return false;
        }
        bool lostRows = items.Length == 0 || items.Length < displayed.Length - 1;
        bool lostInset = items.Length > 0 && displayed[0].VisualTopInset.HasValue &&
            !items[0].VisualTopInset.HasValue;
        int moved = 0;
        if (items.Length == displayed.Length)
            for (int i = 0; i < items.Length && moved < 2; i++)
                if (items[i].Position != displayed[i].Position) moved++;
        if (!lostRows && !lostInset && moved < 2)
        {
            pendingLayout = null;
            return false;
        }
        if (pendingLayout == null) pendingDeadline = now + 1000;
        if (pendingLayout == null || pendingLayout.Length != items.Length ||
            !pendingLayout.Zip(items, SameItem).All(equal => equal))
        {
            pendingLayout = items;
            pendingSince = now;
        }
        if (now < pendingDeadline && now - pendingSince < (items.Length == 0 || lostInset ? 350 : 100)) return true;
        pendingLayout = null;
        return false;
    }

    internal void SetItems(DesktopView.DesktopItem[] items, Point offset)
    {
        pendingLayout = null;
        if (displayed != null && offset == sourceOffset && displayed.Length == items.Length &&
            displayed.Zip(items, SameItem).All(equal => equal))
        {
            // A Recycle Bin change must not recreate unrelated rows or interrupt keyboard navigation.
            for (int i = 0; i < items.Length; i++)
            {
                if (displayed[i].RecycleBinFull == items[i].RecycleBinFull) continue;
                artworkRows = null;
                icons.Items[i].Tag = items[i];
                int cached;
                if (imageIndices.TryGetValue(ArtworkKey(items[i]), out cached) && cached != 0)
                    icons.Items[i].ImageIndex = cached;
            }
            displayed = items;
            return;
        }

        var selection = new HashSet<string>(icons.SelectedItems.Cast<ListViewItem>()
            .Select(row => ItemKey((DesktopView.DesktopItem)row.Tag)), GroupItems.PathComparer);
        var focused = icons.FocusedItem;
        var focusKey = focused == null ? null : ItemKey((DesktopView.DesktopItem)focused.Tag);
        ListViewItem restoreFocus = null;
        icons.BeginUpdate();
        try
        {
            artworkRows = null;
            icons.Items.Clear();
            var current = new HashSet<string>(items.Select(ArtworkKey), GroupItems.PathComparer);
            foreach (string key in imageIndices.Keys.Where(key => !current.Contains(key) &&
                !key.StartsWith(ShellIcons.RecycleBinName + "|", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                if (imageIndices[key] != 0)
                {
                    imageDigests.Remove(imageIndices[key]);
                    freeImages.Push(imageIndices[key]);
                }
                imageIndices.Remove(key);
                refreshAfter.Remove(key);
            }
            foreach (var item in items)
            {
                int imageIndex;
                var key = ArtworkKey(item);
                if (key == null || !imageIndices.TryGetValue(key, out imageIndex)) imageIndex = 0;
                icons.Items.Add(new ListViewItem(item.Name, imageIndex) { Tag = item });
            }
            int correction = 0;
            bool calibrated = false;
            var spacing = icons.ItemSpacing();
            var origin = icons.PointToScreen(offset);
            // Skip covered cells before assigning the overflow so an earlier
            // shortcut isn't sent past a later one by collision recovery.
            var available = groupedSlots.Where(p => {
                var cell = new Rectangle(origin.X + p.X - (spacing.Width - IconSize) / 2,
                    origin.Y + p.Y, spacing.Width, spacing.Height);
                return !reservedAreas.Any(cell.IntersectsWith);
            }).ToArray();
            var positions = VisiblePositions(items, available, workAreas, origin);
            for (int index = 0; index < items.Length; index++)
            {
                var item = items[index];
                var row = icons.Items[index];
                if (item.Position.HasValue)
                {
                    var point = Point.Add(positions[index].Value, new Size(offset));
                    if (!calibrated && item.VisualTopInset.HasValue)
                    {
                        row.Position = point;
                        int delta = point.Y + item.VisualTopInset.Value - icons.GetItemRect(index).Top;
                        if (Math.Abs(delta) <= 24) correction = delta;
                        calibrated = true;
                    }
                    row.Position = new Point(point.X, point.Y + correction);
                    // Full-width captions can round half a pixel to the left of their
                    // grid column. Keep the caption on the same edge as shorter names.
                    if (item.VisualTopInset.HasValue && spacing.Width > IconSize)
                    {
                        var box = icons.GetItemRect(index);
                        int left = point.X - (spacing.Width - IconSize) / 2;
                        if (box.Width == spacing.Width && box.Left == left - 1)
                            row.Position = new Point(point.X + 1, point.Y + correction);
                    }
                }
                row.Selected = selection.Contains(ItemKey(item));
                if (GroupItems.PathComparer.Equals(focusKey, ItemKey(item))) restoreFocus = row;
            }
            AvoidGroups();
            if (restoreFocus != null) restoreFocus.Focused = true;
            displayed = items;
            sourceOffset = offset;
        }
        finally { icons.EndUpdate(); }
    }

    // Explorer still counts grouped files when it places a new shortcut. Reuse
    // their actual grid anchors on the same display, keeping the shell snapshot
    // intact for refresh, hit testing and restoring the native desktop.
    internal static Point?[] VisiblePositions(DesktopView.DesktopItem[] items, Point[] hidden,
        Rectangle[] work, Point origin)
    {
        var positions = items.Select(item => item.Position).ToArray();
        if (hidden.Length == 0) return positions;
        foreach (var screen in work)
        {
            var area = screen;
            area.Offset(-origin.X, -origin.Y);
            var rows = Enumerable.Range(0, items.Length)
                .Where(i => items[i].Path != null && positions[i].HasValue && area.Contains(positions[i].Value))
                .OrderBy(i => positions[i].Value.X).ThenBy(i => positions[i].Value.Y).ToArray();
            if (rows.Length == 0) continue;
            var occupied = new HashSet<Point>(positions.Where(p => p.HasValue).Select(p => p.Value));
            var holes = hidden.Where(area.Contains).Distinct().Where(p => !occupied.Contains(p))
                .OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
            // Only move the overflow. Keep existing rows in the leading columns
            // and preserve the relative order of several newly created shortcuts.
            int count = 0;
            for (int k = rows.Length - 1; k >= 0 && count < holes.Length; k--)
            {
                var p = positions[rows[k]].Value;
                var hole = holes[count];
                if (p.X < hole.X || (p.X == hole.X && p.Y <= hole.Y)) break;
                count++;
            }
            for (int k = 0; k < count; k++)
                positions[rows[rows.Length - count + k]] = holes[k];
        }
        return positions;
    }

    private void AvoidGroups()
    {
        if (workAreas.Length == 0 || icons.Items.Count == 0) return;

        var spacing = icons.ItemSpacing();
        if (spacing.Width <= 0 || spacing.Height <= 0) return;
        var footprints = Enumerable.Range(0, icons.Items.Count)
            .Select(index => icons.RectangleToScreen(icons.GetItemRect(index))).ToArray();
        // Reserve usable Explorer positions first, including when the monitor that
        // contained an icon was disconnected. Do not write temporary positions back.
        var occupied = reservedAreas.ToList();
        var blocked = new bool[footprints.Length];
        for (int index = 0; index < footprints.Length; index++)
        {
            var bounds = footprints[index];
            blocked[index] = !workAreas.Any(area => area.Contains(bounds)) || occupied.Any(bounds.IntersectsWith);
            if (!blocked[index]) occupied.Add(bounds);
        }

        for (int index = 0; index < blocked.Length; index++)
        {
            if (!blocked[index]) continue;
            var footprint = footprints[index];
            var row = icons.Items[index];
            foreach (var work in workAreas.OrderByDescending(area => area.IntersectsWith(footprint)))
            {
                var free = FindFreeDesktopSlot(footprint.Size, work, spacing, occupied);
                if (!free.HasValue) continue;
                row.Position = new Point(row.Position.X + free.Value.X - footprint.X,
                    row.Position.Y + free.Value.Y - footprint.Y);
                occupied.Add(free.Value);
                break;
            }
        }
    }

    private static Rectangle? FindFreeDesktopSlot(Size footprint, Rectangle work, Size spacing, List<Rectangle> occupied)
    {
        for (int x = work.Left; x <= work.Right - footprint.Width; x += spacing.Width)
            for (int y = work.Top; y <= work.Bottom - footprint.Height; y += spacing.Height)
            {
                var bounds = new Rectangle(new Point(x, y), footprint);
                if (!occupied.Any(bounds.IntersectsWith)) return bounds;
            }
        return null;
    }

    private static bool SameItem(DesktopView.DesktopItem a, DesktopView.DesktopItem b)
    {
        return a.Name == b.Name && GroupItems.PathComparer.Equals(ImageKey(a), ImageKey(b)) &&
            a.Position == b.Position && a.VisualTopInset == b.VisualTopInset;
    }

    private static string ImageKey(DesktopView.DesktopItem item) { return item.Path ?? item.ShellParsingName; }

    private static string ArtworkKey(DesktopView.DesktopItem item)
    {
        return item.RecycleBinFull.HasValue ? ImageKey(item) + (item.RecycleBinFull.Value ? "|full" : "|empty") : ImageKey(item);
    }

    private static string ItemKey(DesktopView.DesktopItem item) { return ImageKey(item) ?? "::" + item.Name; }

    internal bool InvalidateShortcutImages(IEnumerable<string> paths)
    {
        if (displayed == null || IsDisposed) return false;
        bool changed = false;
        foreach (var path in paths)
        {
            if (!ArtworkRows.Contains(path)) continue;
            if (imageIndices.ContainsKey(path)) refreshAfter[path] = DateTime.MinValue;
            changed = true;
        }
        if (changed) ArtworkRevision++;
        return changed;
    }

    internal string[] MissingImages()
    {
        var now = DateTime.UtcNow;
        return (displayed ?? new DesktopView.DesktopItem[0]).Select(ArtworkKey)
            .Where(key => !string.IsNullOrEmpty(key)).Distinct(GroupItems.PathComparer)
            .Where(path => {
                DateTime retry;
                return !imageIndices.ContainsKey(path) || (refreshAfter.TryGetValue(path, out retry) && retry <= now);
            })
            .OrderByDescending(key => key.StartsWith(ShellIcons.RecycleBinName, StringComparison.OrdinalIgnoreCase))
            .Take(12).ToArray();
    }

    internal int IconSize { get { return images.ImageSize.Width; } }

    private ILookup<string, ListViewItem> ArtworkRows
    {
        get
        {
            if (artworkRows == null)
                artworkRows = icons.Items.Cast<ListViewItem>().ToLookup(
                    row => ArtworkKey((DesktopView.DesktopItem)row.Tag), GroupItems.PathComparer);
            return artworkRows;
        }
    }

    // ImageList replaces the native image even if every pixel is identical.
    // Keep just the digest per slot, including alpha and shortcut overlays.
    private byte[] ImageDigest(Bitmap image)
    {
        var bounds = new Rectangle(Point.Empty, image.Size);
        var bits = image.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int row = image.Width * 4, length = row * image.Height;
            if (pixelBuffer == null || pixelBuffer.Length < length) pixelBuffer = new byte[length];
            if (bits.Stride == row) Marshal.Copy(bits.Scan0, pixelBuffer, 0, length);
            else for (int y = 0; y < image.Height; y++)
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), pixelBuffer, y * row, row);
            return digest.ComputeHash(pixelBuffer, 0, length);
        }
        finally { image.UnlockBits(bits); }
    }

    internal void SetImage(string path, Bitmap image)
    {
        // A file can disappear or move into a group during the asynchronous Shell read.
        if (displayed == null || !ArtworkRows.Contains(path)) return;
        int index;
        imageIndices.TryGetValue(path, out index);
        if (image == null)
        {
            refreshAfter[path] = DateTime.UtcNow.AddSeconds(30);
            imageIndices[path] = index;
            return;
        }
        refreshAfter.Remove(path);
        byte[] previous;
        var next = ImageDigest(image);
        if (index != 0 && imageDigests.TryGetValue(index, out previous) && previous.SequenceEqual(next)) return;
        if (index == 0) index = freeImages.Count == 0 ? images.Images.Count : freeImages.Pop();
        if (index == images.Images.Count) images.Images.Add(image);
        else images.Images[index] = image;
        imageIndices[path] = index;
        imageDigests[index] = next;
        foreach (var row in ArtworkRows[path])
        {
            row.ImageIndex = index;
            icons.Invalidate(row.Bounds);
        }
    }

    internal static void CopyPaths(string[] paths, bool asText)
    {
        try
        {
            if (asText)
                Clipboard.SetText(string.Join(Environment.NewLine, paths.Select(path => "\"" + path + "\"")));
            else
            {
                var files = new System.Collections.Specialized.StringCollection();
                files.AddRange(paths);
                Clipboard.SetFileDropList(files);
            }
        }
        catch (ExternalException) { System.Media.SystemSounds.Beep.Play(); }
    }

    private bool ShowItemMenu(IntPtr coordinates)
    {
        if (InputBusy) return true;
        int packed = unchecked((int)coordinates.ToInt64());
        Point screen;
        ListViewItem row;
        if (packed == -1)
        {
            // Group windows deliberately leave keyboard focus on the desktop list.
            if (GroupKey != null && GroupKey(Keys.Apps)) return true;
            row = icons.FocusedItem;
            if (row == null || !row.Selected)
            {
                if (icons.SelectedItems.Count == 0) return false;
                row = icons.SelectedItems[0];
            }
            var bounds = row.Bounds;
            screen = icons.PointToScreen(new Point(bounds.Left + bounds.Width / 2, bounds.Bottom));
        }
        else
        {
            screen = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
            row = icons.HitTest(icons.PointToClient(screen)).Item;
            if (row == null) return false;
        }

        try
        {
            if (!row.Selected)
            {
                icons.SelectedItems.Clear();
                row.Selected = true;
            }
            row.Focused = true;
            MenuOpen = true;
            var selection = SelectedItems();
            var targets = selection.Select(ImageKey).ToArray();
            Action rename = selection.Length == 1 && selection[0].Path != null
                ? (Action)EditSelected : null;
            ShellItemMenu.ShowSelection(this, screen, targets, rename);
        }
        finally { MenuOpen = false; }
        return true;
    }

    private bool RequestPointerMenu(Point client)
    {
        icons.CancelChord();
        var point = icons.PointToScreen(client);
        var packed = new IntPtr(unchecked((int)((uint)(ushort)point.X | ((uint)(ushort)point.Y << 16))));
        // Keep the event position even when the pointer has moved. A blank click
        // belongs to Explorer, which builds its menu on its own thread.
        return icons.ContextRequest(packed) || PostMessage(host, 0x007b, icons.Handle, packed);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x004e && message.LParam != IntPtr.Zero && icons.IsHandleCreated &&
            Marshal.ReadIntPtr(message.LParam) == icons.Handle)
        {
            int code = Marshal.ReadInt32(message.LParam, IntPtr.Size * 2);
            if (code == -156) icons.CancelChord(); // LVN_MARQUEEBEGIN
            if (code == -5) // NM_RCLICK
            {
                var click = (ListClick)Marshal.PtrToStructure(message.LParam, typeof(ListClick));
                if (RequestPointerMenu(click.Action))
                {
                    message.Result = new IntPtr(1); // Suppress the list's default context menu.
                    return;
                }
            }
        }
        if (message.Msg == 0x007b && icons.IsHandleCreated && message.WParam == icons.Handle &&
            ShowItemMenu(message.LParam)) return;
        if (message.Msg == 0x0318 && message.WParam != IntPtr.Zero) // WM_PRINTCLIENT from the transparent list
        {
            using (var graphics = Graphics.FromHdc(message.WParam)) PaintWallpaper(graphics);
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { PaintWallpaper(e.Graphics); }

    private void PaintWallpaper(Graphics graphics)
    {
        PrepareWallpaperFrame();
        if (wallpaperFrame == null) graphics.Clear(SystemColors.Desktop);
        else graphics.DrawImageUnscaled(wallpaperFrame, 0, 0);
    }

    private void PrepareWallpaperFrame()
    {
        bool contrast = SystemInformation.HighContrast;
        if (contrast != highContrast)
        {
            highContrast = contrast;
            ClearWallpaperFrame();
        }

        // The native list can request its backdrop on every mouse move. Compose it
        // once per wallpaper/geometry change and reuse the finished pixels.
        if (wallpaperFrame == null && !composingWallpaper && screenArea.Width > 0 && screenArea.Height > 0)
        {
            var source = wallpaper;
            var area = screenArea;
            composingWallpaper = true;
            Bitmap frame = null;
            try
            {
                frame = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var target = Graphics.FromImage(frame))
                {
                    if (source == null) target.Clear(SystemColors.Desktop);
                    else source.Paint(target, area, false, true, wallpaperSettings, Glass.BaseColor);
                }
                if (!IsDisposed && ReferenceEquals(source, wallpaper) && area == screenArea && contrast == highContrast)
                {
                    wallpaperFrame = frame;
                    frame = null;
                }
            }
            finally
            {
                if (frame != null) frame.Dispose();
                composingWallpaper = false;
            }
        }
    }

    private void ClearWallpaperFrame()
    {
        if (wallpaperFrame != null) wallpaperFrame.Dispose();
        wallpaperFrame = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearWallpaperFrame();
            icons.LargeImageList = null;
            images.Dispose();
            digest.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class IconList : ListView
    {
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message,
            IntPtr wparam, IntPtr lparam);

        internal Func<IntPtr, bool> ContextRequest;
        internal Func<Point, bool> PointerMenu;
        private readonly ListMenuChord menuChord = new ListMenuChord();
        internal void CancelChord() { menuChord.Cancel(); }

        internal IntPtr EditControl
        {
            get { return SendMessage(Handle, 0x1018, IntPtr.Zero, IntPtr.Zero); } // LVM_GETEDITCONTROL
        }

        internal void SelectFileStem(ItemRename edit)
        {
            var box = EditControl;
            if (box == IntPtr.Zero) return;
            // Some controls create the editor after LVN_BEGINLABELEDIT returns.
            LayerSurface.MakeEditorOpaque(box);
            if (FocusedItem != null && FocusedItem.Text != edit.Label)
                SetWindowText(box, edit.Label);
            SendMessage(box, 0x00b1, IntPtr.Zero, new IntPtr(edit.SelectionLength)); // EM_SETSEL
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetWindowText(IntPtr window, string text);

        protected override void WndProc(ref Message message)
        {
            Point anchor;
            if (menuChord.TryGetMenu(ref message, ClientRectangle, out anchor) && PointerMenu(anchor)) return;
            // A held F5 sends repeated WM_KEYDOWN without a new user request.
            if (message.Msg == 0x0100 && message.WParam == new IntPtr((int)Keys.F5) &&
                (message.LParam.ToInt64() & (1L << 30)) != 0) return;
            if (message.Msg == 0x007b && ContextRequest != null && ContextRequest(message.LParam)) return;
            base.WndProc(ref message);
        }

        private const uint GetExtendedStyle = 0x1037, SetExtendedStyle = 0x1036;
        private const int DoubleBuffer = 0x00010000, TransparentWallpaper = 0x00c00000;
        private const int SelectionStyleMask = 0x0000C020; // full row, label tips, border selection
        private IntPtr desktopStyleSource;
        private uint desktopSpacing;
        private byte[] desktopFont;
        private IntPtr appliedFont;
        private Font desktopLabelFont;

        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetFontObject(
            IntPtr font, int size, [Out] byte[] logFont);
        [DllImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")] private static extern IntPtr CreateFont(
            byte[] logFont);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message,
            IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out UIntPtr result);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(
            IntPtr window, string app, string classes);

        internal IconList()
        {
            Dock = DockStyle.Fill;
            BorderStyle = BorderStyle.None;
            View = View.LargeIcon;
            MultiSelect = true;
            LabelEdit = true;
            AutoArrange = false;
            HideSelection = true;
            ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.White;
            DoubleBuffered = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // Match the desktop's fixed, left-aligned icon canvas.
                parameters.Style |= 0x2000 | 0x0800; // LVS_NOSCROLL | LVS_ALIGNLEFT
                return parameters;
            }
        }

        internal Size ItemSpacing()
        {
            int spacing = SendMessage(Handle, 0x1033, IntPtr.Zero, IntPtr.Zero).ToInt32();
            return new Size(spacing & 0xffff, (spacing >> 16) & 0xffff);
        }

        internal bool UseDesktopSelectionStyles(IntPtr source)
        {
            UIntPtr result;
            if (desktopStyleSource != source && ReadDesktop(source, GetExtendedStyle, out result))
            {
                desktopStyleSource = source;
                SendMessage(Handle, SetExtendedStyle, new IntPtr(SelectionStyleMask),
                    new IntPtr((int)(result.ToUInt64() & SelectionStyleMask)));
            }

            bool changed = false;
            const uint getItemSpacing = 0x1033, setIconSpacing = 0x1035;
            if (ReadDesktop(source, getItemSpacing, out result))
            {
                uint spacing = (uint)result.ToUInt64();
                if ((spacing & 0xffff) != 0 && (spacing >> 16) != 0 && spacing != desktopSpacing)
                {
                    desktopSpacing = spacing;
                    SendMessage(Handle, setIconSpacing, IntPtr.Zero, new IntPtr(spacing));
                    changed = true;
                }
            }

            const uint getFont = 0x0031, setFont = 0x0030;
            if (!ReadDesktop(source, getFont, out result) || result == UIntPtr.Zero) return changed;
            var logFont = new byte[92]; // LOGFONTW
            if (GetFontObject(new IntPtr(unchecked((long)result.ToUInt64())), logFont.Length, logFont) != logFont.Length ||
                (desktopFont != null && desktopFont.SequenceEqual(logFont))) return changed;

            var font = CreateFont(logFont);
            if (font == IntPtr.Zero) return changed;
            var previous = appliedFont;
            var previousLabelFont = desktopLabelFont;
            desktopLabelFont = Font.FromHfont(font);
            Font = desktopLabelFont;
            if (previousLabelFont != null) previousLabelFont.Dispose();
            appliedFont = font;
            desktopFont = logFont;
            SendMessage(Handle, setFont, font, new IntPtr(1));
            if (previous != IntPtr.Zero) DeleteObject(previous);
            // Setting the font can recalculate the default spacing inside the control.
            if (desktopSpacing != 0)
                SendMessage(Handle, setIconSpacing, IntPtr.Zero, new IntPtr(desktopSpacing));
            return true;
        }

        private static bool ReadDesktop(IntPtr source, uint message, out UIntPtr result)
        {
            // Keep the current style when Explorer is busy. The next scan retries.
            return SendMessageTimeout(source, message, IntPtr.Zero, IntPtr.Zero, 2, 16, out result) != IntPtr.Zero;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            CancelChord();
            base.OnHandleDestroyed(e);
            if (appliedFont != IntPtr.Zero) DeleteObject(appliedFont);
            appliedFont = IntPtr.Zero;
            desktopFont = null;
            desktopSpacing = 0;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && desktopLabelFont != null)
            {
                desktopLabelFont.Dispose();
                desktopLabelFont = null;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            desktopStyleSource = IntPtr.Zero;
            // Explorer's desktop uses Desktop::ListView. Explorer::ListView is for folder windows.
            SetWindowTheme(Handle, "Desktop", null);
            // Native double buffering enables the translucent selection rectangle.
            const int flags = DoubleBuffer | TransparentWallpaper;
            SendMessage(Handle, SetExtendedStyle, new IntPtr(flags), new IntPtr(flags));
        }
    }
}
