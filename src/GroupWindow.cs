using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class GroupWindow : Form
{
    private readonly Organizer context;
    private PlacedGroup item;
    private Font heading, caption, label;
    private bool placing, pointerInside, hoverTitle, showingInDesktopOrder;
    internal Group Group { get { return item.Group; } }
    private readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GroupIconLoader.Request> iconRequests =
        new Dictionary<string, GroupIconLoader.Request>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> failedIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Timer iconRetry = new Timer { Interval = 1500 };
    private readonly HashSet<string> retriedIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly WeakReference<GroupWindow> iconOwner;
    private int hoverItem = -1, hoverAction = -1, dropIndex = -1;
    private readonly ItemHover hoverFade;
    private double scrollOffset, scrollTarget;
    private bool lastListDisplay;
    private Point? dragPoint;
    private int edgeScroll;
    private readonly Timer scrollTimer = new Timer { Interval = 15 };
    private string armedPath;
    internal string SelectedPath { get; private set; }
    private Point itemStart;
    private readonly ToolTip toolTip = new ToolTip { ShowAlways = true, InitialDelay = 550, ReshowDelay = 120 };
    private bool moving, perPixel = true;
    private ResizeEdge resizeEdges, hoverResizeEdge;
    private bool Resizing { get { return resizeEdges != ResizeEdge.None; } }
    private LayerSurface surface;
    private bool updatingLayer, repaintPending;
    private int paintedFrostRevision = -1;
    private const int LayerRetryInterval = 120, LayerRecoveryInterval = 2000;
    private int layerFailures;
    private readonly Timer layerRetry = new Timer();
    internal bool HasPresentedLayer { get; private set; }
    private readonly Bitmap defaultIcon = SystemIcons.Application.ToBitmap();
    private Point dragStart;
    private Rectangle original;
    private ContextMenuStrip menu;
    private Point? contextDown;
    private string contextPath;
    private const int BadgeAction = 3;
    private bool badgePressed;
    private Point badgeDown;
    private bool highContrast;
    private Color TitleInk { get { return highContrast ? SystemColors.WindowText : Color.FromArgb(244, 248, 253); } }
    private Color ItemInk { get { return highContrast ? SystemColors.WindowText : Color.FromArgb(240, 245, 251); } }
    private Color SecondaryInk { get { return highContrast ? SystemColors.WindowText : Color.FromArgb(218, 228, 238); } }
    private int Header { get { return item.Group.Compact ? 36 : 43; } }
    private int Edge { get { return item.Group.Compact ? 8 : 10; } }

    public GroupWindow(Organizer context, PlacedGroup item)
    {
        this.context = context;
        this.item = item;
        iconOwner = new WeakReference<GroupWindow>(this);
        hoverFade = new ItemHover(delegate {
            if (Visible && hoverItem >= 0 && !scrollTimer.Enabled && !moving && !Resizing) RefreshPanel();
        });
        lastListDisplay = item.Group.ListDisplay;
        scrollTimer.Tick += delegate { ScrollFrame(); };
        iconRetry.Tick += delegate { RetryFailedIcons(true); };
        renameDelay.Tick += delegate {
            renameDelay.Stop();
            if (Visible && !item.Collapsed && SelectedPath == pendingRename &&
                MouseButtons == MouseButtons.None && !moving && !Resizing) BeginItemRename();
        };
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AllowDrop = true;
        Text = item.Group.Name + " · 多屏桌面整理器";
        BackColor = Glass.BaseColor;
        Bounds = item.Bounds;
        if (item.Collapsed) Height = item.Display.Pixels(Header - 4);
        SetFonts(item.Display.Dpi);
        layerRetry.Tick += delegate {
            layerRetry.Stop();
            if (!Visible || !IsHandleCreated || Disposing) return;
            bool enabled = LayerSurface.Enable(Handle);
            if (!perPixel && !enabled)
            {
                ScheduleLayerRetry(LayerRecoveryInterval);
                return;
            }
            perPixel = true;
            RefreshPanel();
        };
    }

    internal void UpdatePlacement(PlacedGroup placement)
    {
        bool dpiChanged = item.Display.Dpi != placement.Display.Dpi;
        string title = placement.Group.Name + " · 多屏桌面整理器";
        bool titleChanged = Text != title;
        bool repaint = titleChanged || dpiChanged || item.Bounds != placement.Bounds ||
            item.Icon != placement.Icon || item.Collapsed != placement.Collapsed ||
            paintedFrostRevision != context.FrostRevision;
        item = placement;
        if (dpiChanged)
        {
            heading.Dispose();
            label.Dispose();
            caption.Dispose();
            SetFonts(placement.Display.Dpi);
        }
        if (titleChanged) Text = title;
        var bounds = placement.Bounds;
        if (placement.Collapsed) bounds.Height = Px(Header - 4);
        if (Bounds != bounds)
        {
            // A rejected drag can leave the HWND away from its unchanged saved position.
            placing = true;
            try { Bounds = bounds; }
            finally { placing = false; }
            repaint = true;
        }
        if (repaint) RefreshPanel();
    }

    private void SetFonts(int dpi)
    {
        heading = new Font("Microsoft YaHei UI", 14 * dpi / 96f, FontStyle.Bold, GraphicsUnit.Pixel);
        label = new Font("Microsoft YaHei UI", (item.Group.Compact ? 11.5f : 12f) * dpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
        caption = new Font("Microsoft YaHei UI", 11 * dpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        HasPresentedLayer = false;
        base.OnHandleDestroyed(e);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    internal void ShowInDesktopOrder()
    {
        if (Visible && WindowState != FormWindowState.Minimized) return;
        // ShowWindow(SW_SHOWNOACTIVATE) can still raise a non-activating form.
        // Its hidden HWND has already been placed immediately above the desktop.
        showingInDesktopOrder = true;
        try
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) Platform.RestoreWithoutActivation(Handle);
        }
        finally { showingInDesktopOrder = false; }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x001f || (message.Msg == 0x0215 && message.LParam != IntPtr.Zero))
            contextDown = null; // WM_CANCELMODE or capture transferred to another window.
        if (message.Msg == 0x0021) // WM_MOUSEACTIVATE, including Windows hover activation
        {
            message.Result = new IntPtr(3); // MA_NOACTIVATE still delivers the mouse input
            return;
        }
        if (showingInDesktopOrder && message.Msg == 0x0046 && message.LParam != IntPtr.Zero) // WM_WINDOWPOSCHANGING
        {
            // WINDOWPOS.flags follows two HWNDs and four signed coordinates.
            int offset = 2 * IntPtr.Size + 4 * sizeof(int);
            int flags = Marshal.ReadInt32(message.LParam, offset);
            Marshal.WriteInt32(message.LParam, offset, flags | 0x0004 | 0x0010); // SWP_NOZORDER | SWP_NOACTIVATE
        }
        base.WndProc(ref message);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000 | 0x00000080;
            if (perPixel) parameters.ExStyle |= LayerSurface.LayeredStyle;
            return parameters;
        }
    }

    private int Px(int value) { return item.Display.Pixels(value); }
    private int ListIcon { get { return Math.Max(1, Px(Math.Max(16, (item.Icon + 1) / 2))); } }

    private GroupViewport ItemViewport()
    {
        int left = Px(Edge), top = Px(Header);
        var area = new Rectangle(left, top, Math.Max(0, ClientSize.Width - left * 2),
            Math.Max(0, ClientSize.Height - top - Px(item.Group.Compact ? 5 : 10)));
        bool list = item.Group.ListDisplay;
        int cellHeight = list ? ListIcon + Px(10) : Px(item.Icon + (item.Group.Compact ? 36 : 41));
        int cellWidth = Px(item.Icon + (item.Group.Compact ? 32 : 44));
        if (!list && item.Group.Compact)
        {
            int columns = Math.Max(1, area.Width / cellWidth);
            int rows = (item.Group.Paths.Count + columns - 1) / columns;
            if (columns > 1) cellWidth = Math.Min(area.Width / columns, cellWidth + Px(12));
            cellHeight = GroupViewport.CompactPitch(area.Height, cellHeight, rows);
        }
        return new GroupViewport(area, cellWidth, cellHeight,
            item.Group.Paths.Count, list, scrollOffset);
    }

    private void ResetScrollMode()
    {
        if (lastListDisplay == item.Group.ListDisplay) return;
        lastListDisplay = item.Group.ListDisplay;
        scrollOffset = scrollTarget = 0;
        hoverItem = -1;
        hoverFade.Change(false);
        ClearDrop();
        scrollTimer.Stop();
    }

    private void ScrollFrame()
    {
        if (!Visible || item.Collapsed)
        {
            scrollTimer.Stop();
            return;
        }
        var viewport = ItemViewport();
        scrollTarget = viewport.Clamp(scrollTarget + edgeScroll * Px(4));
        double distance = scrollTarget - scrollOffset;
        scrollOffset = viewport.Clamp(Math.Abs(distance) <= 0.75 ? scrollTarget : scrollOffset + distance * 0.30);
        if (dragPoint.HasValue) dropIndex = InsertionAt(dragPoint.Value);
        bool hoverChanged = !dragPoint.HasValue && pointerInside && UpdateHover(PointToClient(Cursor.Position));
        if (hoverChanged || viewport.Offset != ItemViewport().Offset) RefreshPanel();
        if (scrollOffset == scrollTarget) scrollTimer.Stop();
    }

    private bool IsLocked { get { return context.LayoutLocked || item.Group.Locked; } }


    private Rectangle ActionBounds(int action)
    {
        int size = Px(23);
        int top = Math.Max(Px(7), (Px(Header - 4) - size) / 2);
        return new Rectangle(Width - Px(9 + (3 - action) * 24), top, size, size);
    }

    private Rectangle BadgeBounds()
    {
        int height = item.Collapsed ? Height : Px(Header - 2);
        int side = Px(item.Group.Compact ? 21 : 24);
        return new Rectangle(Px(10), (height - side) / 2, side, side);
    }

    private int ActionAt(Point point)
    {
        if (BadgeBounds().Contains(point)) return BadgeAction;
        for (int action = 0; action < 3; action++)
            if (ActionBounds(action).Contains(point)) return action;
        return -1;
    }

    private bool ActionVisible(int action)
    {
        return pointerInside || action == 2 || (action == 0 && item.Collapsed) || (action == 1 && IsLocked);
    }

    private void DrawActions(Graphics graphics, int header)
    {
        for (int action = 0; action < 3; action++)
        {
            if (!ActionVisible(action)) continue;
            var hit = ActionBounds(action);
            int side = Px(action == 2 ? 16 : 15);
            int x = hit.Left + hit.Width / 2, y = header / 2;
            bool hot = action == hoverAction;
            if (hot)
            {
                var surface = new Rectangle(x - hit.Width / 2, y - hit.Height / 2, hit.Width, hit.Height);
                using (var shape = ItemHover.RoundedRectangle(surface, Px(7)))
                using (var fill = new SolidBrush(highContrast ? SystemColors.Highlight : Color.FromArgb(42, Color.White)))
                    graphics.FillPath(fill, shape);
            }
            string key = action == 0 ? (item.Collapsed ? "expand" : "collapse") :
                action == 1 ? (IsLocked ? "locked" : "unlocked") : "more";
            Color ink = !hot ? SecondaryInk : highContrast ? SystemColors.HighlightText : TitleInk;
            GroupGlyphs.Draw(graphics, new Rectangle(x - side / 2, y - side / 2, side, side), key, ink);
        }
    }

    private GraphicsPath RoundedBox(int inset)
    {
        return ItemHover.RoundedRectangle(new RectangleF(inset, inset,
            Width - 1 - 2 * inset, Height - 1 - 2 * inset), Px(14));
    }

    private void DrawText(Graphics graphics, string text, Font font, Rectangle bounds, Color color,
        TextFormatFlags flags)
    {
        using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
            Alignment = (flags & TextFormatFlags.HorizontalCenter) != 0 ? StringAlignment.Center :
                (flags & TextFormatFlags.Right) != 0 ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = (flags & TextFormatFlags.VerticalCenter) != 0 ? StringAlignment.Center : StringAlignment.Near,
            FormatFlags = (flags & TextFormatFlags.WordBreak) == 0 ? StringFormatFlags.NoWrap : StringFormatFlags.LineLimit })
        using (var brush = new SolidBrush(color))
        {
            if (item.Group.Compact && (font == heading || font == label))
                format.FormatFlags |= StringFormatFlags.FitBlackBox;
            if (!highContrast)
            {
                var shadowBounds = bounds;
                using (var shadow = new SolidBrush(Color.FromArgb(140, 5, 10, 22)))
                {
                    shadowBounds.Offset(0, 1);
                    graphics.DrawString(text, font, shadow, shadowBounds, format);
                }
            }
            graphics.DrawString(text, font, brush, bounds, format);
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Disposing || IsDisposed) return;
        if (!Visible)
        {
            if (hoverFade != null) hoverFade.Change(false);
            hoverItem = -1;
            pointerInside = false;
            layerRetry.Stop();
            scrollTimer.Stop();
            scrollTarget = scrollOffset;
            ClearDrop();
        }
        else if (!placing) RefreshPanel();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Visible && !placing) RefreshPanel();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (Visible && !placing) RefreshPanel();
    }

    internal void RefreshPanel()
    {
        if (Disposing || IsDisposed) return;
        if (SelectedPath != null && (item.Collapsed || !item.Group.Paths.Contains(SelectedPath)))
        {
            renameDelay.Stop();
            SelectedPath = null;
        }
        ResetScrollMode();
        if (!item.Collapsed)
        {
            var viewport = ItemViewport();
            scrollOffset = viewport.Clamp(scrollOffset);
            scrollTarget = viewport.Clamp(scrollTarget);
        }
        if (perPixel && IsHandleCreated && Visible && Width > 1 && Height > 1)
        {
            if (updatingLayer) { repaintPending = true; return; }
            if (layerRetry.Enabled) return;
            updatingLayer = true;
            LayerSurface frame = null;
            try
            {
                var destination = Handle;
                var bounds = Bounds;
                frame = surface != null && surface.Dimensions == Size ? surface : new LayerSurface(Size);
                Func<bool> stillCurrent = () => !IsDisposed && !Disposing && IsHandleCreated &&
                    Visible && Handle == destination && Bounds == bounds;
                bool presented = frame.Present(destination, graphics => PaintPanel(graphics, true), stillCurrent, Px(14));
                if (!stillCurrent()) return;
                if (presented)
                {
                    if (surface != null && surface != frame) surface.Dispose();
                    surface = frame;
                    HasPresentedLayer = true;
                    layerFailures = 0;
                    layerRetry.Stop();
                    return;
                }
                if (++layerFailures <= 3)
                {
                    ScheduleLayerRetry(LayerRetryInterval);
                    return;
                }
                if (surface != null) surface.Dispose();
                surface = null;
                perPixel = false;
                HasPresentedLayer = false;
                LayerSurface.Disable(Handle);
                Glass.RoundWindow(Handle);
            }
            finally
            {
                updatingLayer = false;
                if (frame != null && frame != surface) frame.Dispose();
                if (IsDisposed || Disposing)
                {
                    if (surface != null) surface.Dispose();
                    surface = null;
                }
                else if (repaintPending && Visible && IsHandleCreated) ScheduleLayerRetry(1);
                repaintPending = false;
            }
        }
        if (!perPixel && Visible)
        {
            Invalidate();
            ScheduleLayerRetry(LayerRecoveryInterval);
        }
    }

    private void ScheduleLayerRetry(int interval)
    {
        if (layerRetry.Enabled) return;
        layerRetry.Interval = interval;
        layerRetry.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!perPixel && Width > 1 && Height > 1) PaintPanel(e.Graphics, false);
    }

    private void PaintPanel(Graphics graphics, bool translucent)
    {
        paintedFrostRevision = context.FrostRevision;
        highContrast = SystemInformation.HighContrast;
        Color accent = context.GroupAccent(item.Group);
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        int titleHeight = item.Collapsed ? Height : Px(Header - 2);
        context.PaintGlass(graphics, Bounds, translucent, accent);
        if (IsDisposed || Disposing) return;
        if (!HasPresentedLayer && !item.Collapsed) context.GroupIcons.TakeReady(this, iconOwner);
        if (!highContrast) GroupGlyphs.Shade(graphics, ClientRectangle, titleHeight, context.GroupTransparency);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (dragPoint.HasValue || highContrast)
        {
            using (var outline = RoundedBox(1))
            using (var stroke = new Pen(highContrast ? TitleInk : Color.FromArgb(218, 229, 237, 255),
                dragPoint.HasValue ? Px(2) : 1))
                if (outline.PointCount > 0) graphics.DrawPath(stroke, outline);
        }
        var badge = BadgeBounds();
        if (hoverAction == BadgeAction || badgePressed)
        {
            using (var ring = ItemHover.RoundedRectangle(Rectangle.Inflate(badge, Px(2), Px(2)), Px(8)))
            using (var edge = new Pen(highContrast ? TitleInk : Color.FromArgb(badgePressed ? 220 : 140, TitleInk), Px(1)))
                graphics.DrawPath(edge, ring);
        }
        AppearanceStyle.DrawBadge(graphics, badge, AppearanceStyle.EffectiveSymbol(item.Group), accent, highContrast);
        int titleLeft = badge.Right + Px(7);
        int firstAction = ActionVisible(0) ? 0 : ActionVisible(1) ? 1 : 2;
        DrawText(graphics, item.Group.Name, heading,
            new Rectangle(titleLeft, 0, Math.Max(1, ActionBounds(firstAction).Left - titleLeft - Px(3)), titleHeight), TitleInk,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        DrawActions(graphics, titleHeight);
        PaintResizeEdge(graphics);
        if (item.Collapsed) return;
        using (var divider = new Pen(highContrast ? TitleInk : Color.FromArgb(34, 225, 236, 255)))
            graphics.DrawLine(divider, Px(11), titleHeight, Width - Px(11), titleHeight);

        int count = item.Group.Paths.Count;
        if (count == 0 && dropIndex < 0)
        {
            PaintEmpty(graphics, false);
            return;
        }

        var viewport = ItemViewport();
        if (viewport.Area.Width == 0 || viewport.Area.Height == 0) return;
        var state = graphics.Save();
        try
        {
            graphics.SetClip(viewport.Area, CombineMode.Intersect);
            for (int index = viewport.First; index < viewport.End; index++)
                PaintItem(graphics, viewport.Cell(index), index);
            if (dropIndex >= 0) PaintDrop(graphics, viewport);
        }
        finally { graphics.Restore(state); }

        if (viewport.MaximumOffset > 0)
        {
            int track = viewport.Area.Height;
            int thumb = Math.Min(track, Math.Max(Px(14), (int)((long)track * track / viewport.TotalHeight)));
            int offset = (int)((long)(track - thumb) * viewport.Offset / viewport.MaximumOffset);
            int width = Math.Max(2, Px(pointerInside ? 3 : 2));
            using (var bar = ItemHover.RoundedRectangle(new Rectangle(Width - Px(4) - width, viewport.Area.Top + offset,
                width, thumb), width / 2f))
            using (var shade = new SolidBrush(highContrast ? TitleInk : Color.FromArgb(pointerInside ? 153 : 59, TitleInk)))
                graphics.FillPath(shade, bar);
        }
    }

    private void PaintEmpty(Graphics graphics, bool dropping)
    {
        var area = ItemViewport().Area;
        if (area.Width < Px(24) || area.Height < Px(18)) return;
        int center = area.Top + area.Height / 2;
        bool roomy = area.Height >= Px(70);
        if (roomy)
            GroupGlyphs.Draw(graphics, new Rectangle(Width / 2 - Px(13), center - Px(25), Px(26), Px(26)),
                "folder", dropping || highContrast ? TitleInk : Color.FromArgb(148, SecondaryInk));
        DrawText(graphics, dropping ? "松开即可添加" : "拖入文件或快捷方式", caption,
            new Rectangle(area.Left, center + (roomy ? Px(3) : -Px(13)), area.Width, Px(26)),
            dropping ? TitleInk : SecondaryInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void PaintItem(Graphics graphics, Rectangle cell, int index)
    {
        string path = item.Group.Paths[index];
        bool selected = SelectedPath == path;
        if (selected || (index == hoverItem && !dragPoint.HasValue))
        {
            var highlight = Rectangle.Inflate(cell, -Px(2), -Px(1));
            if (selected)
            {
                using (var shape = ItemHover.RoundedRectangle(highlight, Px(8)))
                using (var fill = new SolidBrush(highContrast ? SystemColors.Highlight :
                    Color.FromArgb(92, SystemColors.Highlight)))
                using (var edge = new Pen(highContrast ? SystemColors.HighlightText :
                    Color.FromArgb(154, 174, 215, 255), 1))
                {
                    graphics.FillPath(fill, shape);
                    graphics.DrawPath(edge, shape);
                }
            }
            else
            {
                if (!item.Group.ListDisplay) highlight = ItemHover.CenteredSquare(highlight);
                ItemHover.Paint(graphics, highlight, item.Display.Dpi / 96f, hoverFade.Strength,
                    true, false, highContrast);
            }
        }
        Color ink = selected && highContrast ? SystemColors.HighlightText : ItemInk;
        if (item.Group.ListDisplay)
        {
            int side = Math.Min(ListIcon, Math.Max(1, cell.Width - Px(10)));
            int left = cell.Left + Px(5);
            DrawItemIcon(graphics, path, new Rectangle(left, cell.Top + (cell.Height - side) / 2, side, side));
            DrawText(graphics, Organizer.ItemName(path), label, LabelBounds(cell),
                ink, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            return;
        }

        bool compact = item.Group.Compact;
        int iconSide = GridIconSide(cell);
        int inset = compact ? Math.Max(Px(2), (cell.Height - iconSide - Px(31)) / 2) : 0;
        DrawItemIcon(graphics, path, new Rectangle(cell.Left + (cell.Width - iconSide) / 2,
            cell.Top + inset, iconSide, iconSide));
        DrawText(graphics, Organizer.ItemName(path), label, LabelBounds(cell), ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void PaintDrop(Graphics graphics, GroupViewport viewport)
    {
        if (viewport.Count == 0)
        {
            PaintEmpty(graphics, true);
            return;
        }
        int boundary = Math.Max(viewport.First, Math.Min(dropIndex, viewport.End));
        bool after = boundary == viewport.End;
        Rectangle target = viewport.Cell(after ? boundary - 1 : boundary);
        using (var line = new Pen(TitleInk, Math.Max(1, Px(2))))
        {
            if (item.Group.ListDisplay)
            {
                int y = Math.Max(viewport.Area.Top, Math.Min(after ? target.Bottom - 1 : target.Top, viewport.Area.Bottom - 1));
                graphics.DrawLine(line, target.Left + Px(3), y, target.Right - Px(3), y);
            }
            else
            {
                int x = after ? target.Right - Px(3) : target.Left + Px(2);
                graphics.DrawLine(line, x, target.Top, x, target.Bottom - Px(4));
            }
        }
    }

    private int GridIconSide(Rectangle cell)
    {
        int side = Math.Max(1, Math.Min(Px(item.Icon), cell.Width));
        return item.Group.Compact ? Math.Min(side, Math.Max(1, cell.Height - Px(34))) : side;
    }

    internal void QueueVisibleIcons()
    {
        if (item.Collapsed) return;
        var view = ItemViewport();
        if (view.Area.Width <= 0 || view.Area.Height <= 0) return;
        int pixels = item.Group.ListDisplay ? Math.Min(ListIcon, Math.Max(1, view.CellWidth - Px(10))) :
            GridIconSide(view.Cell(0));
        for (int i = view.First; i < view.End; i++) GetIcon(item.Group.Paths[i], pixels);
    }

    private Bitmap GetIcon(string path, int pixels)
    {
        Bitmap icon;
        icons.TryGetValue(path, out icon);
        GroupIconLoader.Request requested;
        if ((!iconRequests.TryGetValue(path, out requested) || requested.Pixels != pixels) && !path.StartsWith(@"\"))
        {
            var request = context.GroupIcons.TryRequest(iconOwner, path, pixels);
            if (request != null)
            {
                iconRequests[path] = request;
                failedIcons.Remove(path);
            }
        }
        return icon ?? defaultIcon;
    }

    internal void RetryFailedIcons(bool automatic = false)
    {
        iconRetry.Stop();
        if (failedIcons.Count == 0) return;
        // One delayed retry per path. A different failing shortcut must not wake
        // every permanently unavailable item. F5 can always request another read.
        foreach (string path in new List<string>(failedIcons))
        {
            if (automatic && !retriedIcons.Add(path)) continue;
            iconRequests.Remove(path);
            failedIcons.Remove(path);
        }
        if (Visible && !Resizing) QueueVisibleIcons();
    }

    internal void InvalidateShortcutImages(IEnumerable<string> paths)
    {
        bool changed = false;
        foreach (string path in paths)
        {
            if (!iconRequests.Remove(path)) continue;
            failedIcons.Remove(path);
            retriedIcons.Remove(path);
            changed = true;
        }
        // Keep the previous bitmap visible until the replacement is ready.
        if (changed && Visible && !Resizing) QueueVisibleIcons();
    }

    internal bool AcceptIcon(GroupIconLoader.Request result)
    {
        string path = result.Path;
        Bitmap icon = result.Image;
        result.Image = null;
        // Removing and re-adding a shortcut can issue two reads at the same size.
        GroupIconLoader.Request requested;
        if (!iconRequests.TryGetValue(path, out requested) || requested != result)
        {
            if (icon != null) icon.Dispose();
            return false;
        }
        if (icon == null)
        {
            failedIcons.Add(path);
            if (!retriedIcons.Contains(path)) iconRetry.Start();
            return false;
        }
        failedIcons.Remove(path);
        retriedIcons.Remove(path);
        Bitmap previous;
        if (icons.TryGetValue(path, out previous)) previous.Dispose();
        icons[path] = icon;
        return true;
    }

    private void DrawItemIcon(Graphics graphics, string path, Rectangle slot)
    {
        // While resizing use the cached artwork instead of queuing intermediate sizes.
        Bitmap icon;
        if (!Resizing || !icons.TryGetValue(path, out icon)) icon = GetIcon(path, slot.Width);
        double scale = Math.Min((double)slot.Width / icon.Width, (double)slot.Height / icon.Height);
        int width = Math.Max(1, (int)Math.Round(icon.Width * scale));
        int height = Math.Max(1, (int)Math.Round(icon.Height * scale));
        int left = slot.Left + (slot.Width - width) / 2, top = slot.Top + (slot.Height - height) / 2;
        if (width == icon.Width && height == icon.Height)
            graphics.DrawImageUnscaled(icon, left, top);
        else
        {
            var interpolation = graphics.InterpolationMode;
            var pixelOffset = graphics.PixelOffsetMode;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(icon, new Rectangle(left, top, width, height), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel);
            graphics.PixelOffsetMode = pixelOffset;
            graphics.InterpolationMode = interpolation;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        renameDelay.Stop();
        if (item.Collapsed || e.Delta == 0) return;
        var viewport = ItemViewport();
        int step = item.Group.Compact && !item.Group.ListDisplay ? viewport.CellHeight : Px(56);
        double target = viewport.Clamp(scrollTarget - e.Delta * (double)step / 120);
        if (target == scrollTarget) return;
        scrollTarget = target;
        scrollTimer.Start();
    }

    internal ResizeEdge ResizeHit(Point point)
    {
        return IsLocked ? ResizeEdge.None : GridResize.Hit(point, ClientSize, Px(7), Px(14), item.Collapsed);
    }

    private void PaintResizeEdge(Graphics graphics)
    {
        if (!pointerInside || IsLocked) return;
        var edge = Resizing ? resizeEdges : hoverResizeEdge;
        if (edge == ResizeEdge.None) return;
        int inset = 0, ends = Px(14);
        using (var pen = new Pen(Color.FromArgb(120, 194, 212, 234)))
        {
            if ((edge & ResizeEdge.Left) != 0) graphics.DrawLine(pen, inset, ends, inset, Height - ends);
            if ((edge & ResizeEdge.Right) != 0) graphics.DrawLine(pen, Width - 1, ends, Width - 1, Height - ends);
            if ((edge & ResizeEdge.Top) != 0) graphics.DrawLine(pen, ends, inset, Width - ends, inset);
            if ((edge & ResizeEdge.Bottom) != 0) graphics.DrawLine(pen, ends, Height - 1, Width - ends, Height - 1);
        }
    }

    private static Cursor ResizeCursor(ResizeEdge edges)
    {
        switch (edges)
        {
            case ResizeEdge.Left:
            case ResizeEdge.Right: return Cursors.SizeWE;
            case ResizeEdge.Top:
            case ResizeEdge.Bottom: return Cursors.SizeNS;
            case ResizeEdge.Left | ResizeEdge.Top:
            case ResizeEdge.Right | ResizeEdge.Bottom: return Cursors.SizeNWSE;
            case ResizeEdge.Right | ResizeEdge.Top:
            case ResizeEdge.Left | ResizeEdge.Bottom: return Cursors.SizeNESW;
            default: return null;
        }
    }

    private int ItemAt(Point point)
    {
        return item.Collapsed ? -1 : ItemViewport().Hit(point);
    }

    private string ContextPathAt(Point point)
    {
        int index = ResizeHit(point) == ResizeEdge.None ? ItemAt(point) : -1;
        return index < 0 ? null : item.Group.Paths[index];
    }

    internal void SetSelection(string path)
    {
        if (SelectedPath == path) return;
        renameDelay.Stop();
        SelectedPath = path;
        RefreshPanel();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        renameDelay.Stop();
        pendingRename = null;
        contextDown = null;
        if (e.Button == MouseButtons.Right)
        {
            if (badgePressed)
            {
                badgePressed = false;
                RefreshPanel();
            }
            if ((moving || Resizing) && Bounds == original)
            {
                moving = false;
                resizeEdges = ResizeEdge.None;
                context.CancelDrag();
            }
            // The right button takes over an item click before its drag starts.
            // Releasing either button first must not start a rename or a drag.
            if (armedPath != null && InsideDragThreshold(itemStart, e.Location)) armedPath = null;
            // Match Explorer: open on release, and stop the row scrolling under the pointer.
            if (!moving && !Resizing && armedPath == null)
            {
                scrollTimer.Stop();
                scrollTarget = scrollOffset;
                contextDown = e.Location;
                contextPath = ContextPathAt(e.Location);
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (BadgeBounds().Contains(e.Location))
        {
            badgePressed = true;
            badgeDown = e.Location;
            Capture = true;
            RefreshPanel();
            return;
        }
        var grip = ResizeHit(e.Location);
        switch (grip == ResizeEdge.None ? ActionAt(e.Location) : -1)
        {
            case 0: ToggleCollapsed(); return;
            case 1: if (!context.LayoutLocked) context.ToggleGroupLock(item.Group); return;
            case 2: ShowMenu(e.Location); return;
        }
        int index = grip == ResizeEdge.None ? ItemAt(e.Location) : -1;
        if (index >= 0)
        {
            scrollTimer.Stop();
            scrollTarget = scrollOffset;
            armedPath = item.Group.Paths[index];
            if (SelectedPath == armedPath && e.Clicks == 1 && ModifierKeys == Keys.None &&
                LabelBounds(ItemViewport().Cell(index)).Contains(e.Location)) pendingRename = armedPath;
            itemStart = e.Location;
            Capture = true;
            context.SelectGroupItem(this, armedPath);
            return;
        }
        if (grip == ResizeEdge.None) context.SelectGroupItem(null, null);
        if (IsLocked) return;
        moving = grip == ResizeEdge.None && e.Y < Px(Header - 4);
        resizeEdges = grip;
        if (!moving && !Resizing) return;
        context.BeginDrag();
        dragStart = Cursor.Position;
        original = Bounds;
        Capture = true;
    }

    internal void ToggleCollapsed()
    {
        if (!context.ToggleCollapsed(item)) return;
        if (item.Collapsed)
        {
            ClearDrop();
            scrollTimer.Stop();
            scrollTarget = scrollOffset;
        }
        Height = item.Collapsed ? Px(Header - 4) : item.Bounds.Height;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (contextDown.HasValue && !InsideDragThreshold(contextDown.Value, e.Location)) contextDown = null;
        if (badgePressed && e.Button == MouseButtons.Left)
        {
            if (InsideDragThreshold(badgeDown, e.Location)) return;
            badgePressed = false;
            if (IsLocked) { Capture = false; RefreshPanel(); return; }
            moving = true;
            context.BeginDrag();
            dragStart = PointToScreen(badgeDown);
            original = Bounds;
        }
        if (moving || Resizing)
        {
            var delta = new Size(Cursor.Position.X - dragStart.X, Cursor.Position.Y - dragStart.Y);
            var minimum = new Size(Px(144), item.Collapsed ? original.Height :
                Px(GroupLayout.MinimumHeight(item.Icon, item.Group.Compact)));
            var raw = moving ? new Rectangle(original.Location + delta, original.Size) :
                GridResize.Resize(original, delta, minimum, resizeEdges);
            SetDragBounds(context.AlignGroupDrag(item.Group, raw, resizeEdges, minimum));
            return;
        }
        if (UpdateHover(e.Location)) RefreshPanel();
        if (armedPath == null || e.Button != MouseButtons.Left) return;
        if (InsideDragThreshold(itemStart, e.Location)) return;
        string path = armedPath;
        armedPath = null;
        Capture = false;
        if (item.Group.Paths.Contains(path)) context.StartItemDrag(this, item.Group, path);
    }

    private static bool InsideDragThreshold(Point start, Point point)
    {
        var size = SystemInformation.DragSize;
        return new Rectangle(start.X - size.Width / 2, start.Y - size.Height / 2, size.Width, size.Height).Contains(point);
    }

    private void SetDragBounds(Rectangle bounds)
    {
        if (Bounds == bounds) return;
        placing = true;
        try { Bounds = bounds; }
        finally { placing = false; }
        RefreshPanel();
    }

    private bool UpdateHover(Point point)
    {
        var grip = BadgeBounds().Contains(point) ? ResizeEdge.None : ResizeHit(point);
        int action = grip == ResizeEdge.None ? ActionAt(point) : -1;
        int index = grip == ResizeEdge.None ? ItemAt(point) : -1;
        bool title = grip == ResizeEdge.None && action < 0 && point.Y < Px(Header - 4);
        bool edgeChanged = hoverResizeEdge != grip;
        hoverResizeEdge = grip;
        Cursor = ResizeCursor(grip) ?? (action >= 0 ? Cursors.Hand : Cursors.Default);
        if (action == hoverAction && index == hoverItem && title == hoverTitle) return edgeChanged;

        hoverAction = action;
        // Each layered desktop frame repaints the full glass surface. Use an immediate outline
        // on large windows or while wheel scrolling already drives presentation.
        if (index != hoverItem)
            hoverFade.Change(index >= 0, (long)Width * Height <= 320000 && !scrollTimer.Enabled);
        hoverItem = index;
        hoverTitle = title;
        string hint = index >= 0 ? item.Group.Paths[index] :
            action == BadgeAction ? "更换图标" :
            action == 0 ? (item.Collapsed ? "展开分组" : "折叠分组") :
            action == 1 ? (context.LayoutLocked ? "已全局锁定，托盘菜单可解除" :
                item.Group.Locked ? "解锁此格子" : "锁定此格子") : action == 2 ? "分组菜单" : title ? item.Group.Name : "";
        toolTip.SetToolTip(this, hint);
        return true;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        pointerInside = true;
        UpdateHover(PointToClient(Cursor.Position));
        RefreshPanel();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        pointerInside = false;
        hoverFade.Change(false);
        hoverItem = hoverAction = -1;
        hoverResizeEdge = ResizeEdge.None;
        hoverTitle = false;
        toolTip.SetToolTip(this, "");
        Cursor = Cursors.Default;
        RefreshPanel();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (badgePressed && e.Button == MouseButtons.Left)
        {
            badgePressed = false;
            Capture = false;
            RefreshPanel();
            var badge = BadgeBounds();
            if (badge.Contains(e.Location)) ShowSymbolMenu(badge);
            return;
        }
        if (e.Button == MouseButtons.Right)
        {
            var start = contextDown;
            contextDown = null;
            if (start.HasValue && ClientRectangle.Contains(e.Location) &&
                InsideDragThreshold(start.Value, e.Location) && ContextPathAt(e.Location) == contextPath &&
                !moving && !Resizing && armedPath == null)
                ShowMenu(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (armedPath != null)
        {
            if (pendingRename == armedPath && e.Clicks == 1 && InsideDragThreshold(itemStart, e.Location) &&
                ItemAt(e.Location) == item.Group.Paths.IndexOf(armedPath))
            {
                renameDelay.Interval = SystemInformation.DoubleClickTime;
                renameDelay.Start();
            }
            armedPath = null;
            Capture = false;
        }
        if (!moving && !Resizing) return;
        var committedEdges = resizeEdges;
        moving = false;
        resizeEdges = ResizeEdge.None;
        Capture = false;
        if (Bounds != original) context.FinishDrag(item, Bounds, committedEdges);
        else
        {
            context.CancelDrag();
            RefreshPanel();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && badgePressed) { badgePressed = false; RefreshPanel(); }
        if (!Capture) armedPath = null;
        if (Capture || (!moving && !Resizing)) return;
        moving = false;
        resizeEdges = ResizeEdge.None;
        SetDragBounds(original);
        context.CancelDrag();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        pendingRename = null;
        renameDelay.Stop();
        int index = ItemAt(e.Location);
        if (e.Button != MouseButtons.Left || index < 0 || ResizeHit(e.Location) != ResizeEdge.None) return;
        if (ModifierKeys == Keys.Alt) ShellItemMenu.SHObjectProperties(Handle, 2, item.Group.Paths[index], null);
        else Organizer.OpenPath(item.Group.Paths[index]);
    }

    private int InsertionAt(Point point)
    {
        return item.Collapsed ? item.Group.Paths.Count : ItemViewport().Insertion(point);
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        UpdateDrop(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        UpdateDrop(e);
    }

    private DragDropEffects DropEffect(DragEventArgs e, GroupItemDrag move)
    {
        if (move != null)
        {
            bool accepts = move.Source == item.Group ||
                !item.Group.Paths.Exists(p => StringComparer.OrdinalIgnoreCase.Equals(p, move.Path));
            return accepts && (e.AllowedEffect & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.None;
        }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
        if ((e.AllowedEffect & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        if ((e.AllowedEffect & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        return DragDropEffects.None;
    }

    private void UpdateDrop(DragEventArgs e)
    {
        e.Effect = DropEffect(e, context.ResolveDrag(e.Data));
        var point = PointToClient(new Point(e.X, e.Y));
        if (e.Effect == DragDropEffects.None)
        {
            bool redraw = dropIndex >= 0;
            ClearDrop();
            if (redraw) RefreshPanel();
            return;
        }

        dragPoint = point;
        var viewport = ItemViewport();
        edgeScroll = item.Collapsed ? 0 : point.Y >= viewport.Area.Bottom - Px(12) ? 1 :
            point.Y <= viewport.Area.Top + Px(10) ? -1 : 0;
        if (edgeScroll != 0) scrollTimer.Start();
        int target = InsertionAt(point);
        if (target == dropIndex) return;
        dropIndex = target;
        RefreshPanel();
    }

    private void ClearDrop()
    {
        dragPoint = null;
        dropIndex = -1;
        edgeScroll = 0;
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        bool redraw = dropIndex >= 0;
        ClearDrop();
        if (redraw) RefreshPanel();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        int insert = InsertionAt(PointToClient(new Point(e.X, e.Y)));
        ClearDrop();
        RefreshPanel();
        var move = context.ResolveDrag(e.Data);
        e.Effect = DropEffect(e, move);
        if (e.Effect == DragDropEffects.None) return;
        if (move != null)
        {
            context.MoveItem(move, item.Group, insert);
            return;
        }
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths != null) context.AddPaths(item.Group, paths, insert);
    }

    private void ShowSymbolMenu(Rectangle badge)
    {
        toolTip.Hide(this);
        if (menu != null) menu.Dispose();
        var group = item.Group;
        menu = SettingsWindow.CreateSymbolMenu(group, label, Px(20), key =>
            context.SetGroupAppearance(group, key, group.AccentColor, this));
        ShowGroupPopup(new Point(badge.Left, badge.Bottom + Px(4)));
    }

    private void ShowGroupPopup(Point location)
    {
        // The grid must stay non-activating. Without an active owner, WinForms can
        // immediately dismiss the first menu after the manager has closed.
        var popup = menu;
        var host = new Form {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Opacity = 0,
            Bounds = new Rectangle(PointToScreen(location), new Size(1, 1))
        };
        popup.Closed += delegate { host.Dispose(); };
        popup.Disposed += delegate { host.Dispose(); };
        try
        {
            host.Show();
            host.Activate();
            popup.Show(this, location);
        }
        finally { if (!popup.Visible) host.Dispose(); }
    }

    private void ShowMenu(Point location)
    {
        string path = ContextPathAt(location);
        CancelPendingRename();
        toolTip.Hide(this);
        if (path != null)
        {
            context.SelectGroupItem(this, path);
            ShellItemMenu.ShowSelection(this, PointToScreen(location), new[] { path }, delegate {
                if (SelectedPath == path) BeginItemRename();
            });
            return;
        }
        // The title menu manages the current selection. Empty cells have no item target.
        if (!item.Collapsed && ItemViewport().Area.Contains(location)) context.SelectGroupItem(null, null);
        if (menu != null) menu.Dispose();
        menu = new ContextMenuStrip();
        if (SelectedPath != null && item.Group.Paths.Contains(SelectedPath))
        {
            string selected = SelectedPath;
            menu.Items.Add("从格子移除「" + Organizer.ItemName(selected).Replace("&", "&&") + "」的引用",
                null, delegate { context.RemovePath(item.Group, selected); });
            menu.Items.Add(new ToolStripSeparator());
        }
        menu.Items.Add("添加文件或快捷方式…", null, delegate { context.AddFiles(item.Group); });
        menu.Items.Add("添加文件夹…", null, delegate { context.AddFolder(item.Group); });
        menu.Items.Add("重命名分组…", null, delegate { context.Rename(item.Group); });
        menu.Items.Add(item.Collapsed ? "展开分组" : "折叠分组", null, delegate { ToggleCollapsed(); });
        menu.Items.Add(item.Group.Locked ? "解锁此格子" : "锁定此格子", null, delegate { context.ToggleGroupLock(item.Group); });
        menu.Items.Add("新建分组…", null, delegate { context.AddGroup(); });
        menu.Items.Add("查找项目…", null, delegate { context.SearchItems(); });
        var display = new ToolStripMenuItem("显示方式");
        display.DropDownItems.Add(new ToolStripMenuItem("图标", null,
            delegate { context.SetListDisplay(item.Group, false); }) { Checked = !item.Group.ListDisplay });
        display.DropDownItems.Add(new ToolStripMenuItem("列表", null,
            delegate { context.SetListDisplay(item.Group, true); }) { Checked = item.Group.ListDisplay });
        menu.Items.Add(display);
        var size = new ToolStripMenuItem("此显示配置的图标大小");
        var iconSizes = item.Group.Compact ? new[] { 32, 48, 54 } : new[] { 28, 40, 54 };
        string[] labels = { "小", "中", "大" };
        for (int i = 0; i < iconSizes.Length; i++)
        {
            int icon = iconSizes[i];
            size.DropDownItems.Add(new ToolStripMenuItem(labels[i], null,
                delegate { context.SetIcon(item, icon); }) { Checked = item.Icon == icon });
        }
        menu.Items.Add(size);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("删除分组…", null, delegate { context.RemoveGroup(item.Group); });
        ShowGroupPopup(location);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            iconOwner.SetTarget(null);
            hoverFade.Dispose();
            if (menu != null) menu.Dispose();
            // The wallpaper provider can pump a close message from inside LayerSurface.Present.
            if (!updatingLayer && surface != null) { surface.Dispose(); surface = null; }
            layerRetry.Dispose();
            iconRetry.Dispose();
            renameDelay.Dispose();
            if (namePopup != null) namePopup.Dispose();
            scrollTimer.Dispose();
            defaultIcon.Dispose();
            foreach (var icon in icons.Values) if (icon != null) icon.Dispose();
            toolTip.Dispose();
            heading.Dispose();
            caption.Dispose();
            label.Dispose();
        }
        base.Dispose(disposing);
    }
}














