using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

internal static class ScreenSnapshots
{
    internal static void CheckScreens(IList<SavedScreen> screens)
    {
        if (screens == null || screens.Count == 0) throw new InvalidOperationException("未检测到活动显示器。");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var screen in screens)
        {
            if (screen == null || string.IsNullOrWhiteSpace(screen.Id) || !ids.Add(screen.Id))
                throw new InvalidOperationException("无法唯一识别每块屏幕。");
            if (screen.Width <= 0 || screen.Height <= 0 || screen.Dpi <= 0 ||
                (screen.Rotation != 0 && screen.Rotation != 90 && screen.Rotation != 180 && screen.Rotation != 270) ||
                screen.WorkWidth <= 0 || screen.WorkHeight <= 0 || screen.WorkX < screen.X || screen.WorkY < screen.Y ||
                (long)screen.WorkX + screen.WorkWidth > (long)screen.X + screen.Width ||
                (long)screen.WorkY + screen.WorkHeight > (long)screen.Y + screen.Height)
                throw new InvalidOperationException("屏幕的分辨率、方向或可用区域无效。");
        }
        if (screens.Count(s => s.Primary) != 1 || !screens.Any(s => s.Primary && s.X == 0 && s.Y == 0))
            throw new InvalidOperationException("未能确认主屏及其桌面原点。");
    }

    internal static bool MatchesDesktop(List<SavedScreen> screens, Topology topology)
    {
        return topology != null && screens.Count == topology.Displays.Length && screens.All(s => topology.Displays.Any(d =>
            d.Id == s.Id && d.Bounds == new Rectangle(s.X, s.Y, s.Width, s.Height) &&
            d.Work == new Rectangle(s.WorkX, s.WorkY, s.WorkWidth, s.WorkHeight) && d.Dpi == s.Dpi && d.Primary == s.Primary));
    }

    internal static bool SameDevices(List<SavedScreen> a, List<SavedScreen> b)
    {
        return a.Count == b.Count && new HashSet<string>(a.Select(s => s.Id), StringComparer.OrdinalIgnoreCase)
            .SetEquals(b.Select(s => s.Id));
    }

    internal static bool SameModes(List<SavedScreen> a, List<SavedScreen> b, bool compareArrangement)
    {
        return SameDevices(a, b) && a.All(s => b.Any(t => string.Equals(s.Id, t.Id, StringComparison.OrdinalIgnoreCase) &&
            s.Width == t.Width && s.Height == t.Height && s.Rotation == t.Rotation &&
            (!compareArrangement || (s.X == t.X && s.Y == t.Y && s.Primary == t.Primary))));
    }

    internal static Position CapturePosition(PlacedGroup group)
    {
        var p = group.ToPosition();
        p.GroupName = group.Group.Name;
        p.PixelX = group.Bounds.X - group.Display.Bounds.X;
        p.PixelY = group.Bounds.Y - group.Display.Bounds.Y;
        p.PixelWidth = group.Bounds.Width;
        p.PixelHeight = group.Bounds.Height;
        return p;
    }

    internal static void CheckSnapshot(NamedLayout saved)
    {
        if (saved.ScreenVersion > 1 || saved.ScreenVersion < 0) throw new InvalidOperationException("此布局使用了无法识别的显示配置版本。");
        CheckScreens(saved.Screens);
        var ids = new HashSet<string>();
        if (saved.Positions == null || saved.Page < 0) throw new InvalidOperationException("布局页面记录无效。");
        foreach (var p in saved.Positions)
        {
            if (p == null || string.IsNullOrEmpty(p.GroupId) || !ids.Add(p.GroupId) || p.Page < 0)
                throw new InvalidOperationException("格子位置记录不完整。");
            var screen = saved.Screens.FirstOrDefault(s => s.Id == p.MonitorId);
            if (screen == null || !p.PixelX.HasValue || !p.PixelY.HasValue || !p.PixelWidth.HasValue || !p.PixelHeight.HasValue ||
                p.PixelX < 0 || p.PixelY < 0 || p.PixelWidth <= 0 || p.PixelHeight <= 0 ||
                (long)p.PixelX.Value + p.PixelWidth.Value > screen.Width || (long)p.PixelY.Value + p.PixelHeight.Value > screen.Height)
                throw new InvalidOperationException("格子「" + (p.GroupName ?? p.GroupId) + "」的像素位置超出记录的屏幕。");
        }
    }

    // Convert monitor-relative physical pixels into the current work area's logical units.
    // Require an exact fit before committing: a changed taskbar or scaling can make a slot unusable.
    internal static IList<PlacedGroup> Place(NamedLayout saved, Topology topology, OrganizerData data)
    {
        var ids = new HashSet<string>(data.Groups.Select(g => g.Id));
        var wanted = saved.Positions.Where(p => ids.Contains(p.GroupId)).ToArray();
        var requested = new Profile();
        foreach (var p in wanted)
        {
            var d = topology.Displays.FirstOrDefault(s => s.Id == p.MonitorId);
            if (d == null) throw new InvalidOperationException("保存时使用的屏幕尚未就绪。");
            var logical = p.Copy();
            logical.X = d.Logical(d.Bounds.Left - d.Work.Left + p.PixelX.Value);
            logical.Y = d.Logical(d.Bounds.Top - d.Work.Top + p.PixelY.Value);
            logical.Width = d.Logical(p.PixelWidth.Value);
            logical.Height = d.Logical(p.PixelHeight.Value);
            requested.Positions.Add(logical);
        }
        var arranged = GroupLayout.Arrange(topology, data, requested);
        foreach (var p in wanted)
        {
            var placed = arranged.FirstOrDefault(g => g.Group.Id == p.GroupId);
            if (placed == null || placed.Display.Id != p.MonitorId || placed.Page != p.Page ||
                placed.Bounds.X - placed.Display.Bounds.X != p.PixelX || placed.Bounds.Y - placed.Display.Bounds.Y != p.PixelY ||
                placed.Bounds.Width != p.PixelWidth || placed.Bounds.Height != p.PixelHeight)
                throw new InvalidOperationException("当前缩放或可用空间放不下格子「" + (p.GroupName ?? p.GroupId) + "」的原始位置。");
        }
        return arranged;
    }
}
