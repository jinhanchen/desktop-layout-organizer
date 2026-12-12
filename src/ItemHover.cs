using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// One short fade per change of pointer target. Holding the pointer still costs no repaint.
internal sealed class ItemHover : IDisposable
{
    private const int Duration = 155;
    private const float InitialStrength = .26f;
    private readonly Timer timer = new Timer { Interval = 24 };
    private readonly Stopwatch clock = new Stopwatch();
    private bool disposed;
    public float Strength { get; private set; }

    public ItemHover(Action redraw)
    {
        timer.Tick += delegate {
            var progress = Math.Min(1, clock.Elapsed.TotalMilliseconds / Duration);
            Strength = (float)(InitialStrength + (1 - InitialStrength) * progress * (2 - progress));
            if (progress >= 1) { timer.Stop(); clock.Stop(); }
            redraw();
        };
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint unused, out int value, uint flags);

    public void Change(bool active, bool animate = true)
    {
        if (disposed) return;
        timer.Stop();
        clock.Reset();
        Strength = active ? 1f : 0f;
        int enabled;
        if (active && animate && !SystemInformation.HighContrast && SystemParametersInfo(0x1042, 0, out enabled, 0) && enabled != 0)
        {
            Strength = InitialStrength;
            clock.Start();
            timer.Start();
        }
    }

    internal static Rectangle CenteredSquare(Rectangle box)
    {
        int side = Math.Max(0, Math.Min(box.Width, box.Height));
        return new Rectangle(box.Left + (box.Width - side) / 2, box.Top + (box.Height - side) / 2, side, side);
    }

    public static void Paint(Graphics graphics, Rectangle box, float scale, float strength, bool glass, bool selected,
        bool? highContrast = null)
    {
        if (strength <= 0 || box.Width < 5 || box.Height < 5) return;
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool contrast = highContrast ?? SystemInformation.HighContrast;
            Color ink = contrast ? (selected ? SystemColors.HighlightText : SystemColors.Highlight) :
                glass ? Color.White : Color.FromArgb(90, 115, 139);
            float stroke = Math.Max(1, scale) * (contrast ? 2 : 1);
            if (box.Width <= 2 * stroke || box.Height <= 2 * stroke) return;
            var bounds = new RectangleF(box.X + stroke, box.Y + stroke, box.Width - 2 * stroke, box.Height - 2 * stroke);
            using (var shape = RoundedRectangle(bounds, (glass ? 10 : 6) * scale))
            {
                if (!selected && !contrast)
                    using (var fill = new SolidBrush(Color.FromArgb((int)((glass ? 22 : 14) * strength), ink)))
                        graphics.FillPath(fill, shape);
                using (var line = new Pen(contrast ? ink : Color.FromArgb((int)((glass ? 64 : 68) * strength), ink), stroke))
                    graphics.DrawPath(line, shape);
            }
        }
        finally { graphics.Restore(state); }
    }

    internal static GraphicsPath RoundedRectangle(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) return path;
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
    }
}
