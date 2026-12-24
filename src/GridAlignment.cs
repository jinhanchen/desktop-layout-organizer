using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class GridAlignment
{
    internal sealed class Result
    {
        public Rectangle Bounds;
        public Rectangle Vertical, Horizontal;
    }

    private sealed class Match
    {
        public int Shift, Guide;
        public Rectangle Neighbor;
    }

    public static Result Find(Rectangle moving, IEnumerable<Rectangle> neighbors, Rectangle work,
        int tolerance, ResizeEdge resizeEdges, Size minimum)
    {
        Match x = null, y = null;
        bool movingAll = resizeEdges == ResizeEdge.None;
        foreach (var neighbor in neighbors)
        {
            FindAxis(ref x, moving.Left, moving.Right, neighbor.Left, neighbor.Right, neighbor, tolerance, movingAll,
                (resizeEdges & ResizeEdge.Left) != 0, (resizeEdges & ResizeEdge.Right) != 0, minimum.Width);
            FindAxis(ref y, moving.Top, moving.Bottom, neighbor.Top, neighbor.Bottom, neighbor, tolerance, movingAll,
                (resizeEdges & ResizeEdge.Top) != 0, (resizeEdges & ResizeEdge.Bottom) != 0, minimum.Height);
        }

        int dx = x == null ? 0 : x.Shift, dy = y == null ? 0 : y.Shift;
        var result = new Result { Bounds = movingAll ?
            new Rectangle(moving.X + dx, moving.Y + dy, moving.Width, moving.Height) :
            GridResize.Resize(moving, new Size(dx, dy), minimum, resizeEdges) };
        if (x != null)
        {
            int top = Math.Min(result.Bounds.Top, x.Neighbor.Top);
            int bottom = Math.Max(result.Bounds.Bottom, x.Neighbor.Bottom);
            result.Vertical = Rectangle.Intersect(work, Rectangle.FromLTRB(x.Guide, top, x.Guide + 1, bottom));
        }
        if (y != null)
        {
            int left = Math.Min(result.Bounds.Left, y.Neighbor.Left);
            int right = Math.Max(result.Bounds.Right, y.Neighbor.Right);
            result.Horizontal = Rectangle.Intersect(work, Rectangle.FromLTRB(left, y.Guide, right, y.Guide + 1));
        }
        return result;
    }

    private static void FindAxis(ref Match best, int start, int end, int neighborStart, int neighborEnd,
        Rectangle neighbor, int tolerance, bool moving, bool resizeStart, bool resizeEnd, int minimum)
    {
        if (moving || resizeStart)
        {
            if (moving || end - neighborStart >= minimum)
                Offer(ref best, neighborStart - start, neighborStart, neighbor, tolerance);
            if (moving || end - neighborEnd >= minimum)
                Offer(ref best, neighborEnd - start, neighborEnd, neighbor, tolerance);
        }
        if (moving)
        {
            int center = neighborStart + (neighborEnd - neighborStart) / 2;
            Offer(ref best, center - (start + (end - start) / 2), center, neighbor, tolerance);
        }
        if (moving || resizeEnd)
        {
            if (moving || neighborStart - start >= minimum)
                Offer(ref best, neighborStart - end, neighborStart, neighbor, tolerance);
            if (moving || neighborEnd - start >= minimum)
                Offer(ref best, neighborEnd - end, neighborEnd, neighbor, tolerance);
        }
    }

    private static void Offer(ref Match best, int shift, int guide, Rectangle neighbor, int tolerance)
    {
        if (Math.Abs(shift) > tolerance || (best != null && Math.Abs(best.Shift) <= Math.Abs(shift))) return;
        best = new Match { Shift = shift, Guide = guide, Neighbor = neighbor };
    }
}

internal sealed class GridGuideWindow : NativeWindow, IDisposable
{
    private static readonly IntPtr Topmost = new IntPtr(-1);
    private LayerSurface surface;
    private Rectangle line;
    internal enum Kind { Alignment, Dotted, SelectionEdge, SelectionFill }
    private readonly Kind kind;
    private bool Uniform { get { return kind == Kind.SelectionEdge || kind == Kind.SelectionFill; } }

    public GridGuideWindow(Kind kind = Kind.Alignment)
    {
        this.kind = kind;
        CreateHandle(new CreateParams { Style = unchecked((int)0x80000000),
            ExStyle = 0x08000000 | 0x00000080 | 0x00000020 | LayerSurface.LayeredStyle,
            Caption = kind == Kind.Alignment ? null : "DesktopLayoutOrganizer.Marquee",
            X = 0, Y = 0, Width = 1, Height = 1 });
        // SysListView32 blends COLOR_HOTLIGHT at 70/255. Let Windows resize the
        // uniform layer without allocating a desktop-sized bitmap on every move.
        byte opacity = kind == Kind.SelectionFill ? (byte)70 : (byte)255;
        if (Uniform && !SetLayeredWindowAttributes(Handle, 0, opacity, 2))
            DestroyHandle();
    }

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rectangle edges);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    public bool Visible { get { return IsWindowVisible(Handle); } }

    public Rectangle Bounds
    {
        get
        {
            Rectangle edges;
            if (!GetWindowRect(Handle, out edges)) return Rectangle.Empty;
            return Rectangle.FromLTRB(edges.X, edges.Y, edges.Width, edges.Height);
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (Uniform && message.Msg == 0x14 && message.WParam != IntPtr.Zero) // WM_ERASEBKGND
        {
            using (var graphics = Graphics.FromHdc(message.WParam))
                graphics.Clear(kind == Kind.SelectionEdge ? SystemColors.Highlight : SystemColors.HotTrack);
            message.Result = new IntPtr(1);
            return;
        }
        if (message.Msg == 0x0084)
        {
            message.Result = new IntPtr(-1);
            return;
        }
        base.WndProc(ref message);
    }

    public void SetLine(Rectangle next, IntPtr? belowWindow = null)
    {
        if (Handle == IntPtr.Zero) return;
        if (next.Width <= 0 || next.Height <= 0)
        {
            if (Visible) ShowWindow(Handle, 0);
            return;
        }
        const uint noActivate = 0x10, show = 0x40, noMoveOrSize = 3;
        var layer = belowWindow ?? Topmost;
        if (line != next)
        {
            if (!SetWindowPos(Handle, layer, next.X, next.Y, next.Width, next.Height, noActivate)) return;
            if (!Uniform && (surface == null || surface.Dimensions != next.Size))
            {
                if (surface != null) surface.Dispose();
                surface = new LayerSurface(next.Size);
                if (!surface.Present(Handle, graphics => PaintLine(graphics, next.Size)))
                {
                    surface.Dispose();
                    surface = null;
                    return;
                }
            }
            line = next;
        }
        if (!Visible) SetWindowPos(Handle, layer, 0, 0, 0, 0, noActivate | noMoveOrSize | show);
    }

    private void PaintLine(Graphics graphics, Size size)
    {
        var color = Color.FromArgb(85, 166, 247);
        if (kind != Kind.Dotted)
        {
            graphics.Clear(color);
            return;
        }
        using (var ink = new SolidBrush(color))
        {
            bool horizontal = size.Width > 1;
            int length = horizontal ? size.Width : size.Height;
            for (int offset = 0; offset < length; offset += 6)
            {
                int segment = Math.Min(4, length - offset);
                if (horizontal) graphics.FillRectangle(ink, offset, 0, segment, 1);
                else graphics.FillRectangle(ink, 0, offset, 1, segment);
            }
        }
    }

    public void Dispose()
    {
        if (surface != null) surface.Dispose();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
