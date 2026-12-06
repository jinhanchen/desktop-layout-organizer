using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    // Sample the cached material once for a child, without recursively painting its parents.
    private static void PaintUnder(Control child, Graphics graphics, Rectangle clip)
    {
        Point offset = Point.Empty;
        for (Control part = child; part.Parent != null; part = part.Parent)
        {
            offset.Offset(part.Left, part.Top);
            var frost = part.Parent as FrostedTable;
            if (frost != null) { frost.DrawSample(graphics, clip, offset); return; }
            var card = part.Parent as SurfaceCard;
            Color color = card != null ? card.FillColor : part.Parent.BackColor;
            if (color.A == 255)
            {
                using (var brush = new SolidBrush(color)) graphics.FillRectangle(brush, clip);
                return;
            }
        }
        using (var brush = new SolidBrush(Canvas)) graphics.FillRectangle(brush, clip);
    }

    private sealed class MaterialTable : TableLayoutPanel
    {
        public MaterialTable() { DoubleBuffered = true; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (BackColor.A == 255) base.OnPaintBackground(e);
            else PaintUnder(this, e.Graphics, e.ClipRectangle);
        }
    }

    private class MaterialPanel : Panel
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (BackColor.A == 255) base.OnPaintBackground(e);
            else PaintUnder(this, e.Graphics, e.ClipRectangle);
        }
    }

    private sealed class MaterialFlow : FlowLayoutPanel
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (BackColor.A == 255) base.OnPaintBackground(e);
            else PaintUnder(this, e.Graphics, e.ClipRectangle);
        }
    }

    private sealed class MaterialLabel : Label
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (BackColor.A == 255) base.OnPaintBackground(e);
            else PaintUnder(this, e.Graphics, e.ClipRectangle);
        }
    }
    private enum Mark { None, Home, Grid, Layout, Gear, Plus, Layers, Locate, Adjust, Palette, List, Back, Pencil }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        return ItemHover.RoundedRectangle(r, radius);
    }

    private static void DrawMark(Graphics g, Mark mark, RectangleF box, Color ink)
    {
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 24f, box.Height / 24f);
            using (var pen = new Pen(ink, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (mark)
                {
                    case Mark.Home:
                        g.DrawLines(pen, new[] { new Point(2,11), new Point(12,2), new Point(22,11) });
                        g.DrawLines(pen, new[] { new Point(4,10), new Point(4,21), new Point(20,21), new Point(20,10) }); break;
                    case Mark.Grid:
                        for (int i = 0; i < 4; i++)
                            using (var tile = RoundRect(new RectangleF(2 + i % 2 * 11, 2 + i / 2 * 11, 8, 8), 1.25f))
                                g.DrawPath(pen, tile);
                        break;
                    case Mark.Layout:
                        using (var pane = RoundRect(new RectangleF(2,3,20,18), 2)) g.DrawPath(pen, pane);
                        g.DrawLine(pen, 2,9,22,9); g.DrawLine(pen, 10,9,10,21); break;
                    case Mark.Gear:
                        var teeth = new PointF[32];
                        for (int i = 0; i < teeth.Length; i++)
                        {
                            double a = i * Math.PI / 16;
                            float radius = i % 4 == 0 || i % 4 == 3 ? 8f : 10f;
                            teeth[i] = new PointF(12 + radius * (float)Math.Cos(a), 12 + radius * (float)Math.Sin(a));
                        }
                        g.DrawPolygon(pen, teeth); g.DrawEllipse(pen, 8.5f,8.5f,7,7); break;
                    case Mark.Plus: g.DrawLine(pen, 12,3,12,21); g.DrawLine(pen, 3,12,21,12); break;
                    case Mark.Layers:
                        g.DrawPolygon(pen, new[] { new Point(2,8), new Point(12,3), new Point(22,8), new Point(12,13) });
                        g.DrawLines(pen, new[] { new Point(2,13), new Point(12,18), new Point(22,13) });
                        g.DrawLines(pen, new[] { new Point(2,17), new Point(12,22), new Point(22,17) }); break;
                    case Mark.Locate:
                        g.DrawEllipse(pen, 4,4,16,16); g.DrawEllipse(pen, 10.5f,10.5f,3,3);
                        g.DrawLine(pen,12,1,12,4); g.DrawLine(pen,12,20,12,23);
                        g.DrawLine(pen,1,12,4,12); g.DrawLine(pen,20,12,23,12); break;
                    case Mark.Adjust:
                        g.DrawLine(pen, 2,7,12,7); g.DrawLine(pen,18,7,22,7); g.DrawEllipse(pen,12,4,6,6);
                        g.DrawLine(pen,2,17,6,17); g.DrawLine(pen,12,17,22,17); g.DrawEllipse(pen,6,14,6,6); break;
                    case Mark.Back:
                        g.DrawLines(pen, new[] { new Point(10,5), new Point(3,12), new Point(10,19) });
                        g.DrawLine(pen,4,12,21,12); break;
                    case Mark.List:
                        foreach (int y in new[] { 5, 12, 19 })
                        { g.DrawLine(pen,3,y,5,y); g.DrawLine(pen,9,y,21,y); }
                        break;
                    case Mark.Pencil:
                        g.DrawPolygon(pen, new[] { new Point(3,21), new Point(4,15), new Point(16,3),
                            new Point(21,8), new Point(9,20) });
                        g.DrawLine(pen,13,6,18,11); break;
                    case Mark.Palette:
                        using (var shape = new GraphicsPath())
                        {
                            shape.AddBezier(21,11,22,4,12,0,6,4);
                            shape.AddBezier(6,4,-2,9,2,21,11,21);
                            shape.AddBezier(11,21,16,21,16,18,14,16);
                            shape.AddBezier(14,16,12,12,20,16,21,11);
                            g.DrawPath(pen, shape);
                        }
                        using (var dot = new SolidBrush(ink))
                            foreach (var p in new[] { new Point(5,9), new Point(9,5), new Point(14,6) })
                                g.FillEllipse(dot, p.X, p.Y, 2.6f, 2.6f);
                        break;
                }
            }
        }
        finally { g.Restore(state); }
    }

    private enum SegmentSide { None, Left, Right }

    private sealed class GlassButton : Button
    {
        public Mark Glyph;
        public SegmentSide Segment;
        public Color Surface;
        public bool Navigation;
        private bool hover, pressed;

        public GlassButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque |
                ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            BackColor = Color.Transparent;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) pressed = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintUnder(this, g, e.ClipRectangle);
            float scale = SurfaceScale(this, g);
            if (Width < 3 || Height < 3) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Surface;
            if (!Enabled && Surface == Accent) fill = SelectedPaper;
            if (hover && Enabled) fill = Surface == Accent ? Color.FromArgb(74,109,142) : SelectedPaper;
            if (pressed && Enabled) fill = Surface == Accent ? Color.FromArgb(61,90,119) : Border;
            var box = new RectangleF(0.6f, 0.6f, Width - 1.2f, Height - 1.2f);
            float radius = 7 * scale;
            if (Segment == SegmentSide.Left) box.Width += radius;
            if (Segment == SegmentSide.Right) { box.X -= radius; box.Width += radius; }
            using (var path = RoundRect(box, radius))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (!Navigation || Surface == Accent)
                    using (var pen = new Pen(Surface == Accent ? Color.FromArgb(91,127,162) : Border))
                        g.DrawPath(pen, path);
            }
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            int icon = (int)Math.Round((Navigation ? 19 : 16) * scale), gap = (int)Math.Round(8 * scale);
            int textWidth = TextRenderer.MeasureText(g, Text, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int width = textWidth + (Glyph == Mark.None ? 0 : icon + gap);
            int x = Navigation ? (int)Math.Round(16 * scale) : Math.Max((int)(5 * scale), (Width - width) / 2);
            var color = Enabled ? ForeColor : Muted;
            if (Glyph != Mark.None)
            {
                DrawMark(g, Glyph, new RectangleF(x, (Height - icon) / 2f, icon, icon), color);
                x += icon + gap;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Math.Max(1, Width - x - 4), Height), color, flags);
            if (Focused && ShowFocusCues)
            {
                var inset = (int)Math.Round(4 * scale);
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -inset, -inset), color,
                    Surface.A == 0 ? Rail : Surface);
            }
        }
    }

    private static readonly Lazy<Bitmap> mist = new Lazy<Bitmap>(delegate {
        using (var stream = typeof(SettingsWindow).Assembly.GetManifestResourceStream("DesktopOrganizer.Mist.jpg"))
        {
            if (stream == null) return null;
            using (var source = Image.FromStream(stream)) return new Bitmap(source);
        }
    });

    private static void PaintMist(Graphics g, Size size, bool rail)
    {
        if (SystemInformation.HighContrast || size.Width < 2 || size.Height < 2 || mist.Value == null) return;
        var rect = new Rectangle(Point.Empty, size);
        var texture = mist.Value;
        using (var tint = new ImageAttributes())
        {
            tint.SetWrapMode(WrapMode.TileFlipXY);
            tint.SetColorMatrix(new ColorMatrix { Matrix33 = rail ? 0.44f : 0.13f });
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(texture, rect, 0, 0, texture.Width, texture.Height, GraphicsUnit.Pixel, tint);
        }
        Color tone = rail ? Rail : Canvas;
        using (var fog = new LinearGradientBrush(rect, Color.FromArgb(233, tone), Color.FromArgb(14, tone), 90f))
            g.FillRectangle(fog, rect);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (SystemInformation.HighContrast) return;
        Glass.RoundWindow(Handle);
    }
}
