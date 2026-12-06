using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class Organizer
{
    private string lastUnboundNotice;

    private void BindLayout(Profile profile, NamedLayout saved)
    {
        profile.ActiveLayoutName = saved == null ? null : saved.Name;
        profile.ActiveLayoutTopology = active.ProfileKey;
    }

    private bool MatchesOriginalPositions(NamedLayout saved, Profile profile)
    {
        if (saved.Page != profile.Page || saved.Positions == null || saved.Positions.Count == 0 ||
            saved.Positions.Count != profile.Positions.Count) return false;
        return saved.Positions.All(p => p != null && profile.Positions.Any(q => q.GroupId == p.GroupId &&
            q.MonitorId == p.MonitorId && q.Page == p.Page && q.Icon == p.Icon && q.Collapsed == p.Collapsed &&
            q.X == p.X && q.Y == p.Y && q.Width == p.Width && q.Height == p.Height));
    }

    private bool CanUpdateSnapshot(NamedLayout saved)
    {
        if (saved == null || saved.Positions == null) return false;
        if (!saved.HasScreenSnapshot)
            return saved.Positions.All(p => p != null && active.Displays.Any(d => d.Id == p.MonitorId));
        return saved.ScreenVersion <= 1 && saved.Screens != null &&
            ScreenSnapshots.MatchesDesktop(saved.Screens, active) && ScreenSnapshots.SameModes(saved.Screens, ReadScreens(), true);
    }

    private NamedLayout CurrentSavedLayout(Profile durable)
    {
        if (durable == null) return null;
        if (durable.ActiveLayoutTopology != null)
        {
            if (durable.ActiveLayoutTopology != active.ProfileKey) return null;
            var saved = data.FindNamedLayout(durable.ActiveLayoutName);
            return CanUpdateSnapshot(saved) ? saved : null;
        }
        // Older files only identify a profile by its screen setup. Two identical copies
        // do not tell us which one the user meant to edit.
        var matches = data.NamedLayouts.Where(s => MatchesOriginalPositions(s, durable) && CanUpdateSnapshot(s))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private List<Position> UpdatedPixelPositions(NamedLayout saved, IList<PlacedGroup> arranged, string groupId)
    {
        var updated = new List<Position>(saved.Positions);
        foreach (var after in arranged)
        {
            var before = layout.FirstOrDefault(p => p.Group.Id == after.Group.Id);
            int index = updated.FindIndex(p => p.GroupId == after.Group.Id);
            bool moved = before == null || before.Display.Id != after.Display.Id ||
                before.Bounds != after.Bounds || before.Page != after.Page;
            if (index < 0)
            {
                if (after.Group.Id == groupId || moved) updated.Add(ScreenSnapshots.CapturePosition(after));
            }
            else if (moved)
                updated[index] = ScreenSnapshots.CapturePosition(after);
            else if (before.Icon != after.Icon || before.Collapsed != after.Collapsed)
            {
                // Keep the saved coordinates of a grid that only changed its presentation.
                var copy = updated[index].Copy();
                if (before.Icon != after.Icon) copy.Icon = after.Icon;
                if (before.Collapsed != after.Collapsed) copy.Collapsed = after.Collapsed;
                updated[index] = copy;
            }
        }
        var snapshot = new NamedLayout { Screens = saved.Screens, ScreenVersion = saved.ScreenVersion,
            Page = saved.Page, Positions = updated };
        ScreenSnapshots.CheckSnapshot(snapshot);
        ScreenSnapshots.Place(snapshot, active, data);
        return updated;
    }

    private bool WritePosition(Action<OrganizerData, string> change, string groupId = null, Action refreshOnFailure = null)
    {
        string key = LayoutKey;
        var durable = data.Find(key);
        var previous = CurrentDraft ?? durable;
        var next = previous == null ? new Profile { Key = key, Page = page } : previous.Copy();
        next.Page = page;
        var edit = new OrganizerData { Profiles = { next } };
        change(edit, key);
        if (!data.AutoSaveLayout)
        {
            temporaryProfile = next;
            temporaryTopology = active.ProfileKey;
            return true;
        }

        NamedLayout saved;
        List<Position> updated = null;
        try
        {
            saved = CurrentSavedLayout(durable);
            if (saved != null && groupId != null)
            {
                var placed = GroupLayout.Arrange(active, data, next);
                if (saved.HasScreenSnapshot)
                    updated = UpdatedPixelPositions(saved, placed, groupId);
                else
                {
                    var item = placed.First(p => p.Group.Id == groupId).ToPosition();
                    updated = new List<Position>(saved.Positions);
                    int index = updated.FindIndex(p => p.GroupId == groupId);
                    if (index < 0) updated.Add(item); else updated[index] = item;
                }
            }
            if (!IsStable())
            {
                if (refreshOnFailure != null) refreshOnFailure();
                return false;
            }
        }
        catch (Exception error)
        {
            if (refreshOnFailure != null) refreshOnFailure();
            ScreenNotice("当前布局尚未保存。" + error.Message, manager);
            return false;
        }

        var oldPositions = saved == null ? null : saved.Positions;
        int oldPage = saved == null ? 0 : saved.Page;
        if (saved != null)
        {
            if (updated != null) saved.Positions = updated;
            saved.Page = next.Page;
        }
        if (saved != null || durable == null || durable.ActiveLayoutName == null)
            BindLayout(next, saved);
        data.ReplaceProfile(key, next);
        bool written = Write(delegate {
            data.ReplaceProfile(key, durable);
            if (saved != null) { saved.Positions = oldPositions; saved.Page = oldPage; }
            if (refreshOnFailure != null) refreshOnFailure();
        });
        if (written && manager != null && saved != null) manager.RefreshLayoutPreviews();
        if (written && saved != null) lastUnboundNotice = null;
        if (written && saved == null && data.NamedLayouts.Count != 0)
        {
            string notice = active.GeometryKey + "/" + next.ActiveLayoutName;
            if (notice != lastUnboundNotice)
                ScreenNotice("已记住当前屏幕的格子位置。要把后续改动保存到命名布局，请在「布局」中切换或保存一套与当前屏幕匹配的布局。", manager);
            lastUnboundNotice = notice;
        }
        return written;
    }
}

