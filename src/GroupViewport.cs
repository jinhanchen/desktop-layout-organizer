using System;
using System.Drawing;

internal struct GroupViewport
{
    internal readonly Rectangle Area;
    internal readonly int Columns, CellWidth, CellHeight, Count, Offset, MaximumOffset;
    private readonly int left;
    private readonly bool list;

    internal GroupViewport(Rectangle area, int cellWidth, int cellHeight, int count, bool list, double offset)
    {
        Area = area;
        Count = count;
        this.list = list;
        CellWidth = list ? Math.Max(1, area.Width) : Math.Max(1, Math.Min(cellWidth, area.Width));
        CellHeight = Math.Max(1, cellHeight);
        Columns = Math.Max(1, area.Width / CellWidth);
        left = area.Left + (area.Width - Columns * CellWidth) / 2;
        int totalHeight = ((count + Columns - 1) / Columns) * CellHeight;
        MaximumOffset = Math.Max(0, totalHeight - area.Height);
        Offset = (int)Math.Round(Math.Min(MaximumOffset, Math.Max(0, offset)), MidpointRounding.AwayFromZero);
    }

    internal int TotalHeight { get { return ((Count + Columns - 1) / Columns) * CellHeight; } }

    // Keep the saved panel size and column count. Where the last visible row
    // would be cut through its caption, share the available height across rows.
    internal static int CompactPitch(int available, int preferred, int rows)
    {
        if (rows < 1 || available < preferred) return preferred;
        int whole = available / preferred;
        if (rows <= whole) return preferred;
        int fit = available / (whole + 1);
        if (available % preferred >= preferred * .43 && fit >= preferred * .81) return fit;
        return Math.Min(available / whole, preferred + preferred / 6);
    }
    internal int First { get { return Math.Min(Count, (Offset / CellHeight) * Columns); } }
    internal int End
    {
        get
        {
            return Area.Height == 0 ? First :
                Math.Min(Count, ((Offset + Area.Height - 1) / CellHeight + 1) * Columns);
        }
    }

    internal double Clamp(double offset) { return Math.Min(MaximumOffset, Math.Max(0, offset)); }

    internal Rectangle Cell(int index)
    {
        return new Rectangle(left + (index % Columns) * CellWidth,
            Area.Top + (index / Columns) * CellHeight - Offset, CellWidth, CellHeight);
    }

    internal int Hit(Point point)
    {
        if (!Area.Contains(point) || point.X < left || point.X >= left + Columns * CellWidth) return -1;
        int row = (point.Y - Area.Top + Offset) / CellHeight;
        int index = row * Columns + (point.X - left) / CellWidth;
        return index < Count ? index : -1;
    }

    internal int Insertion(Point point)
    {
        if (point.Y < Area.Top) return First;
        if (point.Y >= Area.Bottom) return End;
        int contentY = point.Y - Area.Top + Offset;
        int rowStart = (contentY / CellHeight) * Columns;
        if (list)
        {
            int side = contentY % CellHeight < CellHeight / 2 ? 0 : 1;
            return Math.Min(Count, rowStart + side);
        }
        int relativeX = Math.Max(0, Math.Min(point.X - left, Columns * CellWidth));
        int slot = Math.Min(Columns, (relativeX + (CellWidth + 1) / 2) / CellWidth);
        return Math.Min(Count, rowStart + slot);
    }
}
