using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private sealed class ScreenProjection
    {
        private readonly double left, top, x, y;
        internal readonly double Scale;

        internal ScreenProjection(SavedScreen[] screens, Rectangle area)
        {
            left = screens.Min(s => s.X);
            top = screens.Min(s => s.Y);
            double w = screens.Max(s => (long)s.X + s.Width) - left, h = screens.Max(s => (long)s.Y + s.Height) - top;
            Scale = Math.Min(area.Width / w, area.Height / h);
            x = area.Left + (area.Width - Scale * w) / 2;
            y = area.Top + (area.Height - Scale * h) / 2;
        }

        internal RectangleF Map(double sx, double sy, double width, double height)
        {
            return new RectangleF((float)(x + (sx - left) * Scale), (float)(y + (sy - top) * Scale),
                (float)(width * Scale), (float)(height * Scale));
        }
    }

    private static void DrawSavedScreens(Graphics g, Rectangle area, LayoutChoice choice, Font font, int dpi, bool contrast)
    {
        if (area.Width < 2 || area.Height < 2) return;
        var valid = choice.Screens.Where(s => s.Width > 0 && s.Height > 0).ToArray();
        if (valid.Length == 0)
        {
            TextRenderer.DrawText(g, "屏幕尺寸未记录", font, area, contrast ? SystemColors.WindowText : Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        var projection = new ScreenProjection(valid, area);
        var positions = choice.Layout.Positions.Where(p => p != null && p.Page == choice.Layout.Page && p.MonitorId != null)
            .ToLookup(p => p.MonitorId, StringComparer.OrdinalIgnoreCase);
        float unit = dpi / 96f;
        var state = g.Save();
        try
        {
            g.SetClip(area, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Mirrored outputs can share one desktop rectangle. Keep their map numbers on the same shape.
            foreach (var shared in valid.GroupBy(s => new { s.X, s.Y, s.Width, s.Height }))
            {
                var first = shared.First();
                var bounds = projection.Map(first.X, first.Y, first.Width, first.Height);
                if (bounds.Width < .5f || bounds.Height < .5f) continue;
                var body = bounds;
                float inset = Math.Min(unit, Math.Min(bounds.Width, bounds.Height) * .1f);
                body.Inflate(-inset, -inset);
                bool primary = shared.Any(s => s.Primary);
                Color paper = contrast ? SystemColors.Window : primary ? Color.FromArgb(220, 234, 241) : Color.FromArgb(235, 243, 242);
                Color edge = contrast ? SystemColors.WindowText : primary ? Accent : Color.FromArgb(108, 134, 143);
                using (var frame = RoundRect(body, 3 * unit))
                using (var fill = new SolidBrush(paper))
                using (var pen = new Pen(edge, Math.Max(1, unit)))
                {
                    g.FillPath(fill, frame);
                    var clipped = g.Save();
                    g.SetClip(frame, CombineMode.Intersect);
                    using (var block = new SolidBrush(contrast ? SystemColors.Highlight : Color.FromArgb(111, 153, 171)))
                        foreach (var s in shared)
                            foreach (var p in positions[s.Id])
                            {
                                if (!p.PixelX.HasValue || !p.PixelY.HasValue || p.PixelWidth.GetValueOrDefault() <= 0 ||
                                    p.PixelHeight.GetValueOrDefault() <= 0) continue;
                                int h = p.PixelHeight.Value;
                                if (p.Collapsed) h = Math.Min(h, Math.Max(1, (int)Math.Round(36.0 * (s.Dpi > 0 ? s.Dpi : 96) / 96)));
                                long left = Math.Max(0, p.PixelX.Value), top = Math.Max(0, p.PixelY.Value);
                                long right = Math.Min(s.Width, (long)p.PixelX.Value + p.PixelWidth.Value);
                                long bottom = Math.Min(s.Height, (long)p.PixelY.Value + h);
                                if (right <= left || bottom <= top) continue;
                                var tile = projection.Map(s.X + left, s.Y + top, right - left, bottom - top);
                                g.FillRectangle(block, tile);
                            }
                    g.Restore(clipped);
                    g.DrawPath(pen, frame);
                }
                string number = string.Join("/", shared.Select(s => (Array.IndexOf(choice.Screens, s) + 1).ToString()));
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                var ink = TextRenderer.MeasureText(g, number, font, new Size(int.MaxValue, int.MaxValue), flags);
                int pad = Math.Max(1, (int)Math.Round(2 * unit));
                if (ink.Width + 3 * pad > body.Width || ink.Height + 2 * pad > body.Height) continue;
                var label = new Rectangle((int)body.Right - ink.Width - 3 * pad, (int)body.Bottom - ink.Height - 2 * pad,
                    ink.Width + 2 * pad, ink.Height + pad);
                using (var background = new SolidBrush(contrast ? SystemColors.Window : Color.FromArgb(237, 246, 248, 249)))
                    g.FillRectangle(background, label);
                TextRenderer.DrawText(g, number, font, label, contrast ? SystemColors.WindowText : Ink,
                    flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
        finally { g.Restore(state); }
    }
}
