using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

internal static class DesktopIconLayout
{
    internal sealed class Placement
    {
        public DesktopView.DesktopItem Item;
        public Point Position;
    }

    public static Placement[] Pack(DesktopView.DesktopItem[] items, ISet<string> grouped,
        IEnumerable<Rectangle> workAreas, Point spacing, Size footprint = default(Size),
        IReadOnlyList<Rectangle> reserved = null)
    {
        if (spacing.X <= 0 || spacing.Y <= 0 || items.Any(item => !item.Position.HasValue))
            return null;

        int width = footprint.Width > 0 ? footprint.Width : Math.Max(1, spacing.X / 2);
        int height = footprint.Height > 0 ? footprint.Height : Math.Max(1, spacing.Y / 2);
        int horizontalStep = (int)Math.Ceiling((double)width / spacing.X) * spacing.X;
        int verticalStep = (int)Math.Ceiling((double)height / spacing.Y) * spacing.Y;
        var screens = workAreas.ToArray();
        var ordered = items.OrderBy(item => item.Path != null && grouped.Contains(item.Path))
            .ThenBy(item => ScreenOrder(screens, item.Position.Value))
            .ThenBy(item => item.Position.Value.X).ThenBy(item => item.Position.Value.Y)
            .ThenBy(item => item.Index).ToArray();
        int visibleCount = items.Count(item => item.Path == null || !grouped.Contains(item.Path));
        int hiddenCount = items.Length - visibleCount;
        var visibleSlots = new List<Point>(visibleCount);
        var hiddenSlots = new List<Point>(hiddenCount);
        var occupied = new HashSet<Point>();
        foreach (var work in screens)
        {
            // Explorer saves where the image begins, inside each desktop grid cell.
            var onScreen = items.Where(item => work.Contains(item.Position.Value)).ToArray();
            int dx = GridOffset(onScreen.Select(item => item.Position.Value.X - work.Left), spacing.X, spacing.X / 5);
            int dy = GridOffset(onScreen.Select(item => item.Position.Value.Y - work.Top), spacing.Y, 2);
            dx = Math.Min(dx, Math.Max(0, spacing.X - width));
            dy = Math.Min(dy, Math.Max(0, spacing.Y - height));
            int columns = Cells(work.Width, dx, width, spacing.X, horizontalStep);
            int rows = Cells(work.Height, dy, height, spacing.Y, verticalStep);
            for (int column = 0; column < columns && (visibleSlots.Count < visibleCount || hiddenSlots.Count < hiddenCount); column++)
                for (int row = 0; row < rows && (visibleSlots.Count < visibleCount || hiddenSlots.Count < hiddenCount); row++)
                {
                    var cell = new Rectangle(work.Left + column * horizontalStep, work.Top + row * verticalStep,
                        horizontalStep, verticalStep);
                    var slot = new Point(cell.Left + dx, cell.Top + dy);
                    if (!occupied.Add(slot)) continue;
                    if (visibleSlots.Count < visibleCount && (reserved == null || !reserved.Any(rect => rect.IntersectsWith(cell))))
                        visibleSlots.Add(slot);
                    else if (hiddenSlots.Count < hiddenCount) hiddenSlots.Add(slot);
                }
        }
        // A screen may be below Explorer's layout capacity during a display change.
        // Keep the existing positions when there is no complete, distinct layout.
        if (visibleSlots.Count < visibleCount || hiddenSlots.Count < hiddenCount)
        {
            if (visibleCount == 0 || hiddenCount == 0) return null;
            // An oversized desktop can have more hidden entries than distinct grid slots.
            // Keep their original positions and compact only visible entries around them.
            var hiddenBounds = ordered.Skip(visibleCount).Select(item => new Rectangle(
                item.Position.Value.X - spacing.X / 3, item.Position.Value.Y - spacing.Y / 6,
                width + spacing.X / 3, height + spacing.Y / 6));
            var exclusions = (reserved ?? new Rectangle[0]).Concat(hiddenBounds).ToArray();
            return Pack(ordered.Take(visibleCount).ToArray(), grouped, screens, spacing, footprint, exclusions);
        }
        var slots = visibleSlots.Concat(hiddenSlots).ToArray();
        return ordered.Select((item, i) => new Placement { Item = item, Position = slots[i] })
            .Where(move => move.Item.Position != move.Position).ToArray();
    }

    private static int ScreenOrder(Rectangle[] screens, Point position)
    {
        for (int index = 0; index < screens.Length; index++)
            if (screens[index].Contains(position)) return index;
        return screens.Length;
    }

    private static int Cells(int length, int offset, int footprint, int spacing, int step)
    {
        int remaining = length - offset - footprint;
        return remaining < 0 ? 0 : Math.Min(length / spacing, 1 + remaining / step);
    }

    private static int GridOffset(IEnumerable<int> positions, int spacing, int fallback)
    {
        var mode = positions.GroupBy(value => ((value % spacing) + spacing) % spacing)
            .OrderByDescending(group => group.Count()).ThenBy(group => Math.Abs(group.Key - fallback))
            .FirstOrDefault();
        return mode == null ? fallback : mode.Key;
    }
}

