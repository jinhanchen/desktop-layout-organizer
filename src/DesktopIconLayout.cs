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

    internal sealed class MonitorGrid
    {
        public Rectangle Work;
        public Point Spacing;
        public Size Footprint;
        public bool NativePitch;
    }

    public static Placement[] Pack(DesktopView.DesktopItem[] items, ISet<string> grouped,
        IEnumerable<Rectangle> workAreas, Point spacing, Size footprint = default(Size),
        IReadOnlyList<Rectangle> reserved = null)
    {
        var grids = workAreas.Select(work => new MonitorGrid {
            Work = work, Spacing = spacing, Footprint = footprint
        }).ToArray();
        return Pack(items, grouped, grids, reserved, null);
    }

    internal static Placement[] Pack(DesktopView.DesktopItem[] items, ISet<string> grouped,
        MonitorGrid[] grids, IReadOnlyList<Rectangle> reserved, DesktopView.DesktopItem[] previous)
    {
        if (grids.Any(grid => grid.Spacing.X <= 0 || grid.Spacing.Y <= 0) ||
            items.Any(item => !item.Position.HasValue)) return null;
        var screens = grids.Select(grid => grid.Work).ToArray();
        var ordered = items.OrderBy(item => item.Path != null && grouped.Contains(item.Path))
            .ThenBy(item => ScreenOrder(screens, item.Position.Value))
            .ThenBy(item => item.Position.Value.X).ThenBy(item => item.Position.Value.Y)
            .ThenBy(item => item.Index).ToArray();
        int visibleCount = items.Count(item => item.Path == null || !grouped.Contains(item.Path));
        int hiddenCount = items.Length - visibleCount;
        var visibleSlots = new List<Point>(visibleCount);
        var prior = (previous ?? new DesktopView.DesktopItem[0]).Where(i => i.Position.HasValue)
            .GroupBy(Identity, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Position.Value, StringComparer.OrdinalIgnoreCase);
        var priorVisible = PriorSlots(ordered.Take(visibleCount), prior);
        var priorHidden = PriorSlots(ordered.Skip(visibleCount), prior);
        var allSlots = new List<Point>();
        var occupied = new HashSet<Point>();
        foreach (var grid in grids)
        {
            var work = grid.Work;
            var spacing = grid.Spacing;
            int width = grid.Footprint.Width > 0 ? grid.Footprint.Width : Math.Max(1, spacing.X / 2);
            int height = grid.Footprint.Height > 0 ? grid.Footprint.Height : Math.Max(1, spacing.Y / 2);
            int horizontalStep = (int)Math.Ceiling((double)width / spacing.X) * spacing.X;
            int verticalStep = (int)Math.Ceiling((double)height / spacing.Y) * spacing.Y;
            // Explorer saves where the image begins, inside each desktop grid cell.
            var onScreen = items.Where(item => work.Contains(item.Position.Value)).ToArray();
            int dx = GridOffset(onScreen.Select(item => item.Position.Value.X - work.Left), spacing.X, spacing.X / 5);
            int dy = GridOffset(onScreen.Select(item => item.Position.Value.Y - work.Top), spacing.Y, 2);
            if (!grid.NativePitch)
            {
                dx = Math.Min(dx, Math.Max(0, spacing.X - width));
                dy = Math.Min(dy, Math.Max(0, spacing.Y - height));
            }
            int columns = Cells(work.Width, dx, width, spacing.X, horizontalStep);
            int rows = Cells(work.Height, dy, height, spacing.Y, verticalStep);
            var free = new List<Point>();
            for (int column = 0; column < columns; column++)
                for (int row = 0; row < rows; row++)
                {
                    var cell = new Rectangle(work.Left + column * horizontalStep, work.Top + row * verticalStep,
                        horizontalStep, verticalStep);
                    var slot = new Point(cell.Left + dx, cell.Top + dy);
                    if (!occupied.Add(slot)) continue;
                    allSlots.Add(slot);
                    if (reserved == null || !reserved.Any(rect => rect.IntersectsWith(cell))) free.Add(slot);
                }
            // Fill this display before spilling to another. A previously placed loose
            // icon can keep a valid slot anywhere on this display, including a later column.
            visibleSlots.AddRange(free.OrderByDescending(priorVisible.Contains)
                .ThenBy(priorHidden.Contains).Take(visibleCount - visibleSlots.Count));
        }
        var used = new HashSet<Point>(visibleSlots);
        var hiddenSlots = allSlots.Where(point => !used.Contains(point))
            .OrderByDescending(priorHidden.Contains).Take(hiddenCount).ToList();
        // A screen may be below Explorer's layout capacity during a display change.
        // Keep the existing positions when there is no complete, distinct layout.
        if (visibleSlots.Count < visibleCount || hiddenSlots.Count < hiddenCount)
        {
            if (visibleCount == 0 || hiddenCount == 0) return null;
            // An oversized desktop can have more hidden entries than distinct grid slots.
            // Keep their original positions and compact only visible entries around them.
            var exclusions = new List<Rectangle>(reserved ?? new Rectangle[0]);
            foreach (var item in ordered.Skip(visibleCount))
            {
                var point = item.Position.Value;
                var grid = grids.FirstOrDefault(g => g.Work.Contains(point));
                if (grid != null) exclusions.Add(new Rectangle(point.X - grid.Spacing.X / 3,
                    point.Y - grid.Spacing.Y / 6, grid.Spacing.X, grid.Spacing.Y));
            }
            return Pack(ordered.Take(visibleCount).ToArray(), grouped, grids, exclusions, previous);
        }
        return Assign(ordered.Take(visibleCount), visibleSlots, prior)
            .Concat(Assign(ordered.Skip(visibleCount), hiddenSlots, prior))
            .Where(move => move.Item.Position != move.Position).ToArray();
    }

    private static HashSet<Point> PriorSlots(IEnumerable<DesktopView.DesktopItem> items,
        Dictionary<string, Point> prior)
    {
        var positions = new HashSet<Point>();
        foreach (var item in items)
        {
            Point point;
            if (prior.TryGetValue(Identity(item), out point)) positions.Add(point);
        }
        return positions;
    }

    private static string Identity(DesktopView.DesktopItem item)
    {
        return item.Path ?? "::" + item.Name;
    }

    private static IEnumerable<Placement> Assign(IEnumerable<DesktopView.DesktopItem> items,
        List<Point> slots, Dictionary<string, Point> prior)
    {
        var available = new HashSet<Point>(slots);
        var waiting = new List<DesktopView.DesktopItem>();
        foreach (var item in items)
        {
            Point point;
            if (prior.TryGetValue(Identity(item), out point) && available.Remove(point))
                yield return new Placement { Item = item, Position = point };
            else waiting.Add(item);
        }
        var free = new Queue<Point>(slots.Where(available.Contains));
        foreach (var item in waiting) yield return new Placement { Item = item, Position = free.Dequeue() };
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

