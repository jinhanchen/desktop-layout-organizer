using System;
using System.Drawing;

[Flags]
internal enum ResizeEdge
{
    None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8
}

internal static class GridResize
{
    public static ResizeEdge Hit(Point point, Size size, int edge, int corner, bool folded)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height)
            return ResizeEdge.None;
        edge = Math.Min(edge, Math.Min(size.Width, size.Height) / 2);
        var x = point.X < edge ? ResizeEdge.Left :
            point.X >= size.Width - edge ? ResizeEdge.Right : ResizeEdge.None;
        if (folded) return x;
        var y = point.Y < edge ? ResizeEdge.Top :
            point.Y >= size.Height - edge ? ResizeEdge.Bottom : ResizeEdge.None;
        corner = Math.Min(corner, Math.Min(size.Width, size.Height) / 2);
        var cornerX = point.X < corner ? ResizeEdge.Left :
            point.X >= size.Width - corner ? ResizeEdge.Right : ResizeEdge.None;
        var cornerY = point.Y < corner ? ResizeEdge.Top :
            point.Y >= size.Height - corner ? ResizeEdge.Bottom : ResizeEdge.None;
        return cornerX != ResizeEdge.None && cornerY != ResizeEdge.None ? cornerX | cornerY : x | y;
    }

    public static Rectangle Resize(Rectangle original, Size delta, Size minimum, ResizeEdge edges)
    {
        int left = original.Left, right = original.Right;
        int top = original.Top, bottom = original.Bottom;
        if ((edges & ResizeEdge.Left) != 0) left = Math.Min(right - minimum.Width, left + delta.Width);
        if ((edges & ResizeEdge.Right) != 0) right = Math.Max(left + minimum.Width, right + delta.Width);
        if ((edges & ResizeEdge.Top) != 0) top = Math.Min(bottom - minimum.Height, top + delta.Height);
        if ((edges & ResizeEdge.Bottom) != 0) bottom = Math.Max(top + minimum.Height, bottom + delta.Height);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }
    public static Rectangle Constrain(Rectangle bounds, Rectangle work, Size maximum, ResizeEdge edges)
    {
        int left = bounds.Left, right = bounds.Right, top = bounds.Top, bottom = bounds.Bottom;
        if ((edges & ResizeEdge.Left) != 0) left = Math.Max(left, Math.Max(work.Left, right - maximum.Width));
        if ((edges & ResizeEdge.Right) != 0) right = Math.Min(right, Math.Min(work.Right, left + maximum.Width));
        if ((edges & ResizeEdge.Top) != 0) top = Math.Max(top, Math.Max(work.Top, bottom - maximum.Height));
        if ((edges & ResizeEdge.Bottom) != 0) bottom = Math.Min(bottom, Math.Min(work.Bottom, top + maximum.Height));
        return Rectangle.FromLTRB(left, top, right, bottom);
    }
}
