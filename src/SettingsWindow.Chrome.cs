using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private const int CaptionHit = 2;
    private ChromeDragPanel captionArea;
    private CaptionButton maximizeButton;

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
        captionArea = new ChromeDragPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty };
        foreach (var action in new[] { CaptionAction.Minimize, CaptionAction.Maximize, CaptionAction.Close })
        {
            var button = new CaptionButton(this, action) { Dock = DockStyle.Right, Width = ScalePixels(44), Margin = Padding.Empty };
            captionArea.Controls.Add(button);
            if (action == CaptionAction.Maximize) maximizeButton = button;
        }
        root.Controls.Add(captionArea, 1, 0);
        SizeChanged += delegate {
            maximizeButton.AccessibleName = WindowState == FormWindowState.Maximized ? "还原" : "最大化";
            maximizeButton.Invalidate();
        };
    }

    private bool InCaption(IntPtr coords)
    {
        if (captionArea == null || !captionArea.IsHandleCreated) return false;
        long packed = coords.ToInt64();
        var p = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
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
            var ink = Ink;
            if (hover || (Focused && ShowFocusCues))
            {
                var fill = action == CaptionAction.Close ? Color.FromArgb(180, 73, 73) : SelectedPaper;
                using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, ClientRectangle);
                if (action == CaptionAction.Close) ink = Color.White;
            }
            float scale = window.scaleDpi / 96f, side = 9 * scale;
            float x = (Width - side) / 2, y = (Height - side) / 2;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(ink, Math.Max(1f, scale)))
            {
                if (action == CaptionAction.Minimize) g.DrawLine(pen, x, y + side / 2, x + side, y + side / 2);
                else if (action == CaptionAction.Close)
                { g.DrawLine(pen, x, y, x + side, y + side); g.DrawLine(pen, x + side, y, x, y + side); }
                else if (window.WindowState == FormWindowState.Maximized)
                {
                    float gap = 2 * scale;
                    g.DrawRectangle(pen, x, y + gap, side - gap, side - gap);
                    g.DrawLines(pen, new[] { new PointF(x + gap, y + gap), new PointF(x + gap, y),
                        new PointF(x + side, y), new PointF(x + side, y + side - gap), new PointF(x + side - gap, y + side - gap) });
                }
                else g.DrawRectangle(pen, x, y, side, side);
            }
        }
    }
}
