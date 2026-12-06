using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class GroupWindow : Form
{
    private readonly Organizer context;
    private PlacedGroup item;
    private Font heading, caption, label;
    private bool placing, pointerInside, hoverTitle, showingInDesktopOrder;
    internal Group Group { get { return item.Group; } }
    private readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
    private readonly WeakReference<GroupWindow> iconOwner;
    private int hoverItem = -1, hoverAction = -1, dropIndex = -1;
    private readonly ItemHover hoverFade;
    private double scrollOffset, scrollTarget;
    private bool lastListDisplay;
    private Point? dragPoint;
    private int edgeScroll;
    private readonly Timer scrollTimer = new Timer { Interval = 15 };
    private string armedPath;
    private Point itemStart;
    private readonly ToolTip toolTip = new ToolTip();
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
        heading = new Font("Microsoft YaHei UI", 15 * dpi / 96f, FontStyle.Bold, GraphicsUnit.Pixel);
        label = new Font("Microsoft YaHei UI", 12 * dpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
        caption = new Font("Microsoft YaHei UI", 11 * dpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Glass.RoundWindow(Handle);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        HasPresentedLayer = false;
        base.OnHandleDestroyed(e);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    internal void ShowInDesktopOrder()
    {
        // ShowWindow(SW_SHOWNOACTIVATE) can still raise a non-activating form.
        // Its hidden HWND has already been placed immediately above the desktop.
        showingInDesktopOrder = true;
        try { Show(); }
        finally { showingInDesktopOrder = false; }
    }

    protected override void WndProc(ref Message message)
    {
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
        return new GroupViewport(area, Px(item.Icon + (item.Group.Compact ? 32 : 44)), cellHeight,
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

    private int ActionAt(Point point)
    {
        for (int action = 0; action < 3; action++)
            if (ActionBounds(action).Contains(point)) return action;
        return -1;
    }

    private void DrawActions(Graphics graphics)
    {
        using (var ink = new Pen(SecondaryInk, Math.Max(1, Px(1))))
        using (var dots = new SolidBrush(SecondaryInk))
        using (var highlight = new SolidBrush(Color.FromArgb(38, TitleInk)))
        {
            for (int action = 0; action < 3; action++)
            {
                if (!pointerInside && action != 2 && !(action == 0 && item.Collapsed) && !(action == 1 && IsLocked)) continue;
                var box = ActionBounds(action);
                if (action == hoverAction) graphics.FillRectangle(highlight, box);
                int x = box.Left + box.Width / 2;
                int y = box.Top + box.Height / 2;
                if (action == 0)
                {
                    int direction = item.Collapsed ? 1 : -1;
                    graphics.DrawLines(ink, new[] { new Point(x - Px(4), y - direction * Px(2)),
                        new Point(x, y + direction * Px(2)), new Point(x + Px(4), y - direction * Px(2)) });
                }
                else if (action == 1)
                {
                    graphics.DrawRectangle(ink, x - Px(4), y, Px(8), Px(6));
                    int shackleX = x - Px(IsLocked ? 3 : 1);
                    graphics.DrawArc(ink, shackleX, y - Px(5), Px(6), Px(8), 180, 180);
                }
                else
                {
                    int dot = Math.Max(2, Px(2));
                    for (int i = -1; i <= 1; i++)
                        graphics.FillEllipse(dots, x + i * Px(4) - dot / 2, y - dot / 2, dot, dot);
                }
            }
        }
    }

    private GraphicsPath RoundedBox(int inset)
    {
        var outline = new GraphicsPath();
        int right = Width - inset - 1, bottom = Height - inset - 1;
        int diameter = Math.Min(Px(20), Math.Min(right - inset, bottom - inset));
        if (diameter <= 1) return outline;
        outline.AddArc(inset, inset, diameter, diameter, 180, 90);
        outline.AddArc(right - diameter, inset, diameter, diameter, 270, 90);
        outline.AddArc(right - diameter, bottom - diameter, diameter, diameter, 0, 90);
        outline.AddArc(inset, bottom - diameter, diameter, diameter, 90, 90);
        outline.CloseFigure();
        return outline;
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
            if (!highContrast)
            {
                var shadowBounds = bounds;
                int offset = Math.Max(1, Px(1));
                using (var shadow = new SolidBrush(Color.FromArgb(196, 20, 25, 32)))
                {
                    shadowBounds.Offset(0, -offset);
                    graphics.DrawString(text, font, shadow, shadowBounds, format);
                    shadowBounds.Offset(offset, offset * 2);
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
                bool presented = frame.Present(destination, graphics => PaintPanel(graphics, true), stillCurrent);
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
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var shape = RoundedBox(0))
        {
            if (translucent && shape.PointCount > 0) graphics.SetClip(shape);
            context.PaintGlass(graphics, Bounds, translucent, accent);
            if (IsDisposed || Disposing) return;
            if (translucent) graphics.ResetClip();
        }
        using (var outline = RoundedBox(1))
        using (var stroke = new Pen(Color.FromArgb(93, 226, 235, 248)))
            if (outline.PointCount > 0) graphics.DrawPath(stroke, outline);
        int titleHeight = Px(Header - 4);
        int badgeSide = Px(item.Group.Compact ? 20 : 23);
        var badge = new Rectangle(Px(11), (titleHeight - badgeSide) / 2, badgeSide, badgeSide);
        AppearanceStyle.DrawBadge(graphics, badge, AppearanceStyle.EffectiveSymbol(item.Group), accent, highContrast);
        int titleLeft = badge.Right + Px(6);
        DrawText(graphics, item.Group.Name, heading,
            new Rectangle(titleLeft, 0, Math.Max(1, ActionBounds(0).Left - titleLeft - Px(3)), titleHeight), TitleInk,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        DrawActions(graphics);
        PaintResizeEdge(graphics);
        if (item.Collapsed) return;
        using (var divider = new Pen(Color.FromArgb(47, 224, 236, 252)))
            graphics.DrawLine(divider, 1, Px(Header - 6), Width - 2, Px(Header - 6));

        int count = item.Group.Paths.Count;
        if (count == 0 && dropIndex < 0)
        {
            DrawText(graphics, "拖入文件、文件夹或快捷方式", caption,
                new Rectangle(Px(12), Px(Header), Math.Max(1, Width - Px(24)),
                Math.Max(1, Height - Px(Header + 12))), SecondaryInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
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
            int thumb = Math.Min(track, Math.Max(Px(8), (int)((long)track * track / viewport.TotalHeight)));
            int offset = (int)((long)(track - thumb) * viewport.Offset / viewport.MaximumOffset);
            using (var shade = new SolidBrush(Color.FromArgb(pointerInside ? 156 : 94, TitleInk)))
                graphics.FillRectangle(shade, Width - Px(6), viewport.Area.Top + offset, Math.Max(1, Px(2)), thumb);
        }
    }

    private void PaintItem(Graphics graphics, Rectangle cell, int index)
    {
        string path = item.Group.Paths[index];
        if (index == hoverItem && !dragPoint.HasValue)
        {
            var highlight = Rectangle.Inflate(cell, -Px(2), -Px(1));
            if (!item.Group.ListDisplay) highlight = ItemHover.CenteredSquare(highlight);
            ItemHover.Paint(graphics, highlight, item.Display.Dpi / 96f, hoverFade.Strength,
                true, false, highContrast);
        }
        if (item.Group.ListDisplay)
        {
            int side = Math.Min(ListIcon, Math.Max(1, cell.Width - Px(10)));
            int left = cell.Left + Px(5);
            DrawItemIcon(graphics, path, new Rectangle(left, cell.Top + (cell.Height - side) / 2, side, side));
            int nameLeft = left + side + Px(9);
            DrawText(graphics, Organizer.ItemName(path), label,
                new Rectangle(nameLeft, cell.Top, Math.Max(1, cell.Right - nameLeft - Px(5)), cell.Height),
                ItemInk, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            return;
        }

        int iconSide = Math.Max(1, Math.Min(Px(item.Icon), cell.Width));
        DrawItemIcon(graphics, path, new Rectangle(cell.Left + (cell.Width - iconSide) / 2,
            cell.Top, iconSide, iconSide));
        var textArea = new Rectangle(cell.Left + Px(3), cell.Top + Px(item.Icon + 5),
            Math.Max(1, cell.Width - Px(6)), Px(31));
        DrawText(graphics, Organizer.ItemName(path), label, textArea, ItemInk,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void PaintDrop(Graphics graphics, GroupViewport viewport)
    {
        if (viewport.Count == 0)
        {
            DrawText(graphics, "放到这里", caption, viewport.Area, TitleInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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

    private Bitmap GetIcon(string path)
    {
        Bitmap icon;
        if (icons.TryGetValue(path, out icon)) return icon ?? defaultIcon;
        if (path.StartsWith(@"\") || context.GroupIcons.TryRequest(iconOwner, path)) icons[path] = null;
        return defaultIcon;
    }

    internal void AcceptIcon(string path, Bitmap icon) { icons[path] = icon; }

    private void DrawItemIcon(Graphics graphics, string path, Rectangle slot)
    {
        var icon = GetIcon(path);
        double scale = Math.Min((double)slot.Width / icon.Width, (double)slot.Height / icon.Height);
        int width = Math.Max(1, (int)Math.Round(icon.Width * scale));
        int height = Math.Max(1, (int)Math.Round(icon.Height * scale));
        graphics.DrawImage(icon, slot.Left + (slot.Width - width) / 2,
            slot.Top + (slot.Height - height) / 2, width, height);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (item.Collapsed || e.Delta == 0) return;
        var viewport = ItemViewport();
        double target = viewport.Clamp(scrollTarget - e.Delta * (double)Px(56) / 120);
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
        var edge = Resizing ? resizeEdges : ResizeHit(PointToClient(Cursor.Position));
        if (edge == ResizeEdge.None) return;
        int inset = Px(3), ends = Px(10);
        using (var pen = new Pen(Color.FromArgb(120, 194, 212, 234)))
        {
            if ((edge & ResizeEdge.Left) != 0) graphics.DrawLine(pen, inset, ends, inset, Height - ends);
            if ((edge & ResizeEdge.Right) != 0) graphics.DrawLine(pen, Width - inset, ends, Width - inset, Height - ends);
            if ((edge & ResizeEdge.Top) != 0) graphics.DrawLine(pen, ends, inset, Width - ends, inset);
            if ((edge & ResizeEdge.Bottom) != 0) graphics.DrawLine(pen, ends, Height - inset, Width - ends, Height - inset);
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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            if (!moving && !Resizing && armedPath == null) ShowMenu(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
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
            armedPath = item.Group.Paths[index];
            itemStart = e.Location;
            Capture = true;
            return;
        }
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
        Size threshold = SystemInformation.DragSize;
        var deadZone = new Rectangle(itemStart.X - threshold.Width / 2, itemStart.Y - threshold.Height / 2,
            threshold.Width, threshold.Height);
        if (deadZone.Contains(e.Location)) return;
        string path = armedPath;
        armedPath = null;
        Capture = false;
        if (item.Group.Paths.Contains(path)) context.StartItemDrag(this, item.Group, path);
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
        int action = ActionAt(point), index = ItemAt(point);
        bool title = action < 0 && point.Y < Px(Header - 4);
        var grip = ResizeHit(point);
        bool edgeChanged = hoverResizeEdge != grip;
        hoverResizeEdge = grip;
        Cursor = ResizeCursor(grip) ?? (action >= 0 || index >= 0 ? Cursors.Hand : Cursors.Default);
        if (action == hoverAction && index == hoverItem && title == hoverTitle) return edgeChanged;

        hoverAction = action;
        // Each layered desktop frame repaints the full glass surface. Use an immediate outline
        // on large windows or while wheel scrolling already drives presentation.
        if (index != hoverItem)
            hoverFade.Change(index >= 0, (long)Width * Height <= 320000 && !scrollTimer.Enabled);
        hoverItem = index;
        hoverTitle = title;
        string hint = index >= 0 ? Organizer.ItemName(item.Group.Paths[index]) :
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
        Cursor = Cursors.Default;
        RefreshPanel();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (armedPath != null)
        {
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
        int index = ItemAt(e.Location);
        if (e.Button != MouseButtons.Left || index < 0 || ResizeHit(e.Location) != ResizeEdge.None) return;
        Organizer.OpenPath(item.Group.Paths[index]);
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

    private void ShowMenu(Point location)
    {
        int index = ItemAt(location);
        if (menu != null) menu.Dispose();
        menu = new ContextMenuStrip();
        menu.Items.Add("添加文件或快捷方式…", null, delegate { context.AddFiles(item.Group); });
        menu.Items.Add("添加文件夹…", null, delegate { context.AddFolder(item.Group); });
        menu.Items.Add("重命名…", null, delegate { context.Rename(item.Group); });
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
        if (index >= 0)
        {
            string path = item.Group.Paths[index];
            menu.Items.Add("从分组移除此引用", null, delegate { context.RemovePath(item.Group, path); });
        }
        menu.Items.Add("删除分组…", null, delegate { context.RemoveGroup(item.Group); });
        menu.Show(this, location);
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














