using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private const int CaptionHit = 2;
    private ChromeDragPanel captionArea;
    private CaptionButton maximizeButton, closeButton;
    private const int CaptionButtonWidth = 40, CaptionInsetTop = 12, CaptionInsetRight = 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public IntPtr Window, After;
        public int X, Y, Width, Height, Flags;
    }

    private void PreventStaleResizePixels(IntPtr address)
    {
        if (address == IntPtr.Zero) return;
        var position = (WindowPosition)Marshal.PtrToStructure(address, typeof(WindowPosition));
        if ((position.Flags & 1) != 0 || (position.Width == Width && position.Height == Height)) return;
        // A saved strip of the old client area can contain a scrollbar at the old width.
        position.Flags |= 0x0100; // SWP_NOCOPYBITS
        Marshal.StructureToPtr(position, address, false);
    }

    // Windows supplies the resizable frame and system commands. The client draws the entire header.
    protected override CreateParams CreateParams
    {
        get
        {
            const int thickFrame = 0x40000, systemMenu = 0x80000, minimizeBox = 0x20000, maximizeBox = 0x10000;
            var parameters = base.CreateParams;
            parameters.Style |= thickFrame | systemMenu | minimizeBox | maximizeBox;
            // Present the child windows together during a page swap or live resize.
            parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return parameters;
        }
    }

    private void BuildCaption(FrostedTable root)
    {
        captionArea = new ChromeDragPanel { Dock = DockStyle.Fill, BackColor = CaptionBackground,
            Margin = Padding.Empty };
        foreach (var action in new[] { CaptionAction.Minimize, CaptionAction.Maximize, CaptionAction.Close })
        {
            var button = new CaptionButton(this, action) { Dock = DockStyle.Right, Width = ScalePixels(CaptionButtonWidth), Margin = Padding.Empty };
            captionArea.Controls.Add(button);
            if (action == CaptionAction.Maximize) maximizeButton = button;
            if (action == CaptionAction.Close) closeButton = button;
        }
        root.Controls.Add(captionArea, 1, 0);
        SizeChanged += delegate { UpdateCaptionGeometry(); };
        UpdateCaptionGeometry();
    }

    private static Color CaptionBackground
    {
        get { return SystemInformation.HighContrast ? SystemColors.Window : Color.Transparent; }
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (captionArea != null) captionArea.BackColor = CaptionBackground;
    }

    private void UpdateCaptionGeometry()
    {
        bool maximized = WindowState == FormWindowState.Maximized;
        int right = ScalePixels(CaptionInsetRight);
        // At full size the targets reach the screen edges while the painted faces stay inset.
        captionArea.Padding = new Padding(0, maximized ? 0 : ScalePixels(CaptionInsetTop),
            maximized ? 0 : right, ScalePixels(4));
        closeButton.Width = ScalePixels(CaptionButtonWidth) + (maximized ? right : 0);
        maximizeButton.AccessibleName = maximized ? "还原" : "最大化";
        maximizeButton.Invalidate();
    }

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    private void CalculateClientFrame(ref Message message)
    {
        // Both forms of WM_NCCALCSIZE begin with the proposed window RECT.
        int top = Marshal.ReadInt32(message.LParam, sizeof(int));
        base.WndProc(ref message);
        // Maximized windows extend their native resize border beyond the work area.
        if (IsZoomed(message.HWnd) || SystemInformation.HighContrast) return;
        Marshal.WriteInt32(message.LParam, sizeof(int), top);
        message.Result = IntPtr.Zero;
    }

    private int CaptionHitAt(IntPtr coords)
    {
        var point = CaptionPoint(coords);
        if (!IsZoomed(Handle) && !SystemInformation.HighContrast && point.Y < ScalePixels(6))
        {
            int corner = ScalePixels(10);
            if (point.X < corner) return 13; // HTTOPLEFT
            if (point.X >= ClientSize.Width - corner) return 14; // HTTOPRIGHT
            return 12; // HTTOP
        }
        return CaptionHit;
    }

    private Point CaptionPoint(IntPtr coords)
    {
        long packed = coords.ToInt64();
        return PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
    }

    private bool InCaption(IntPtr coords)
    {
        if (captionArea == null || !captionArea.IsHandleCreated) return false;
        var p = CaptionPoint(coords);
        return p.Y >= 0 && p.Y < captionArea.Bottom && p.X >= 0 && p.X < ClientSize.Width;
    }

    private sealed class ChromeDragPanel : MaterialPanel
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
            base.WndProc(ref m);
        }
    }

    private enum CaptionAction { Minimize, Maximize, Close }

    private sealed class CaptionButton : Button
    {
        private readonly SettingsWindow window;
        private readonly CaptionAction action;
        private bool hover;

        public CaptionButton(SettingsWindow window, CaptionAction action)
        {
            this.window = window;
            this.action = action;
            AccessibleName = action == CaptionAction.Close ? "关闭" : action == CaptionAction.Minimize ? "最小化" : "最大化";
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (action == CaptionAction.Close) window.Close();
            else if (action == CaptionAction.Minimize) window.WindowState = FormWindowState.Minimized;
            else window.WindowState = window.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Parent == null) return;
            PaintUnder(this, g, e.ClipRectangle);
            float scale = window.scaleDpi / 96f;
            bool focused = Focused && ShowFocusCues;
            bool active = hover || focused;
            bool contrast = SystemInformation.HighContrast;
            bool close = action == CaptionAction.Close;
            Color ink = contrast ? SystemColors.WindowText : RailText;
            if (active && !contrast) ink = close ? Color.FromArgb(166, 67, 73) : Accent;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF visual = ClientRectangle;
            if (window.WindowState == FormWindowState.Maximized)
            {
                visual.Y = window.ScalePixels(CaptionInsetTop);
                visual.Height -= visual.Y;
                if (close) visual.Width -= window.ScalePixels(CaptionInsetRight);
            }
            float side = 10 * scale;
            float x = visual.Left + (visual.Width - side) * .5f, y = visual.Top + (visual.Height - side) * .5f;
            using (var pen = new Pen(ink, (active ? 1.65f : 1.3f) * scale) {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (focused)
                    g.DrawLine(pen, x + scale, y + side + 4 * scale, x + side - scale, y + side + 4 * scale);
                if (action == CaptionAction.Minimize)
                    g.DrawLine(pen, x, y + side / 2, x + side, y + side / 2);
                else if (close)
                {
                    g.DrawLine(pen, x + scale, y + scale, x + side - scale, y + side - scale);
                    g.DrawLine(pen, x + side - scale, y + scale, x + scale, y + side - scale);
                }
                else if (window.WindowState == FormWindowState.Maximized)
                {
                    float gap = 2.5f * scale;
                    using (var front = RoundRect(new RectangleF(x, y + gap, side - gap, side - gap), scale))
                        g.DrawPath(pen, front);
                    g.DrawLines(pen, new[] { new PointF(x + gap, y), new PointF(x + side, y),
                        new PointF(x + side, y + side - gap) });
                }
                else
                    using (var box = RoundRect(new RectangleF(x, y, side, side), 1.5f * scale))
                        g.DrawPath(pen, box);
            }
        }
    }
}
