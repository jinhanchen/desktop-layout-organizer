using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

internal sealed partial class Organizer
{
    private readonly IWindowsDisplays systemDisplays;
    private sealed class ScreenRestore
    {
        internal NamedLayout Layout;
        internal List<SavedScreen> Before;
        internal long Deadline, NextCheck;
        internal string LastError;
    }
    private ScreenRestore pendingScreenRestore;

    private List<SavedScreen> ReadScreens()
    {
        var screens = systemDisplays.Read();
        ScreenSnapshots.CheckScreens(screens);
        return screens;
    }

    private void ScreenNotice(string text, IWin32Window owner)
    {
        var window = owner as SettingsWindow ?? manager;
        if (window != null && window.ShowLayoutNotice(text)) return;
        tray.ShowBalloonTip(4500, "桌面布局", text, ToolTipIcon.Info);
    }

    private List<SavedScreen> CaptureScreens(NamedLayout previous)
    {
        var captured = ReadScreens();
        if (!ScreenSnapshots.MatchesDesktop(captured, active))
            throw new InvalidOperationException("Windows 的屏幕信息正在变化，请等显示稳定后重试。");
        if (previous != null && previous.HasScreenSnapshot)
        {
            ScreenSnapshots.CheckSnapshot(previous);
            if (!ScreenSnapshots.SameModes(previous.Screens, captured, false))
                throw new InvalidOperationException("屏幕数量、设备、分辨率或方向与原布局不一致。要记录这个组合，请另存新布局。");
        }
        if (layout.Count != data.Groups.Count || windows.Any(window => {
            var placed = layout.FirstOrDefault(p => p.Group == window.Group);
            return placed == null || window.Bounds.Location != placed.Bounds.Location || window.Width != placed.Bounds.Width ||
                (!placed.Collapsed && window.Height != placed.Bounds.Height);
        }))
            throw new InvalidOperationException("格子窗口仍在重新排列，请等位置稳定后再保存。");
        var snapshot = new NamedLayout { Screens = captured, Positions = layout.Select(ScreenSnapshots.CapturePosition).ToList() };
        ScreenSnapshots.CheckSnapshot(snapshot);
        systemDisplays.Validate(captured);
        var check = ReadScreens();
        if (!IsStable() || !ScreenSnapshots.SameModes(captured, check, true) || !ScreenSnapshots.MatchesDesktop(check, active))
            throw new InvalidOperationException("采集过程中显示设置发生变化，请重试。");
        return captured;
    }

    private string RestoreScreenSnapshot(NamedLayout saved)
    {
        ScreenRestore attempt = null;
        try
        {
            ScreenSnapshots.CheckSnapshot(saved);
            var before = ReadScreens();
            if (!ScreenSnapshots.MatchesDesktop(before, active))
                throw new InvalidOperationException("Windows 正在更新桌面工作区，请稍后重试。");
            if (!ScreenSnapshots.SameDevices(before, saved.Screens))
                throw new InvalidOperationException("此布局需要保存时的 " + saved.Screens.Count +
                    " 块屏幕，当前启用了 " + before.Count + " 块。请在 Windows 显示设置中启用相同的显示器组合。");
            if (ScreenSnapshots.SameModes(before, saved.Screens, true))
                return CommitScreenSnapshot(saved);

            systemDisplays.Validate(saved.Screens);
            attempt = new ScreenRestore { Layout = saved, Before = before, Deadline = clock.ElapsedMilliseconds + 10000 };
            pendingScreenRestore = attempt;
            systemDisplays.Apply(saved.Screens);
            transition.MarkChanged(clock.ElapsedMilliseconds);
            nextDisplayRead = 0;
            return "正在恢复 Windows 显示设置，屏幕就绪后将还原格子。";
        }
        catch (Exception error)
        {
            pendingScreenRestore = null;
            return "未能恢复布局。" + error.Message + (attempt == null ? "" : RollbackScreens(attempt, true));
        }
    }

    private string CommitScreenSnapshot(NamedLayout saved)
    {
        var positions = ScreenSnapshots.Place(saved, active, data);
        string key = LayoutKey;
        var previous = data.Find(key);
        var draft = temporaryProfile;
        int previousVisiblePage = page;
        int nextPage = positions.Any(p => p.Page == saved.Page) ? saved.Page : positions.Select(p => p.Page).DefaultIfEmpty(0).Min();
        var profile = new Profile { Key = key, Page = nextPage, Positions = positions.Select(item => item.ToPosition()).ToList() };
        BindLayout(profile, saved);
        data.ReplaceProfile(key, profile);
        try
        {
            temporaryProfile = null;
            page = nextPage;
            ShowLayout(positions);
            if (file != null) file.Save(data);
        }
        catch (Exception error)
        {
            data.ReplaceProfile(key, previous);
            temporaryProfile = draft;
            page = previousVisiblePage;
            try { Reflow(); }
            catch (Exception recovery) { throw new InvalidOperationException("切换失败，窗口还原失败。" + recovery.Message, error); }
            throw new InvalidOperationException("切换失败，未能保存当前布局。" + error.Message, error);
        }
        return "已切换至「" + saved.Name + "」，已恢复 " + saved.Screens.Count + " 块屏幕的布局。";
    }

    private void FinishPendingScreenRestore(long now)
    {
        var attempt = pendingScreenRestore;
        if (attempt == null || now < attempt.NextCheck) return;
        attempt.NextCheck = now + 250;
        string error = null;
        if (now >= attempt.Deadline)
            error = "Windows 未在规定时间内就绪。" + attempt.LastError;
        else if (transition.Pending || Volatile.Read(ref displayEvent) != 0 || dragging) return;
        else
        {
            try
            {
                var actual = ReadScreens();
                if (!ScreenSnapshots.SameDevices(actual, attempt.Layout.Screens))
                    error = "恢复期间连接的显示器发生了变化。";
                else if (!ScreenSnapshots.SameModes(actual, attempt.Layout.Screens, true) ||
                    !ScreenSnapshots.MatchesDesktop(actual, active)) return;
            }
            catch (Exception ex) { attempt.LastError = ex.Message; return; }
            if (error == null)
            {
                try
                {
                    if (!data.NamedLayouts.Contains(attempt.Layout)) throw new InvalidOperationException("原布局已更改。");
                    string message = CommitScreenSnapshot(attempt.Layout);
                    pendingScreenRestore = null;
                    ScreenNotice(message, manager);
                    return;
                }
                catch (Exception ex) { error = ex.Message; }
            }
        }
        pendingScreenRestore = null;
        ScreenNotice("未能恢复布局。" + error + RollbackScreens(attempt), manager);
    }

    private string RollbackScreens(ScreenRestore attempt, bool applyFailed = false)
    {
        try
        {
            var actual = ReadScreens();
            if (ScreenSnapshots.SameModes(actual, attempt.Before, true)) return " Windows 已处于切换前的配置。";
            if (!ScreenSnapshots.SameDevices(actual, attempt.Before))
                return " 显示器连接已改变，请检查 Windows 显示设置。";
            if (!applyFailed && !ScreenSnapshots.SameModes(actual, attempt.Layout.Screens, true))
                return " Windows 的显示设置已另行改变，已保留当前配置。";
            systemDisplays.Validate(attempt.Before);
            systemDisplays.Apply(attempt.Before);
            transition.MarkChanged(clock.ElapsedMilliseconds);
            nextDisplayRead = 0;
            return ScreenSnapshots.SameModes(ReadScreens(), attempt.Before, true) ? " 已还原切换前的 Windows 显示设置。" :
                " 已请求 Windows 还原，请检查显示设置。";
        }
        catch (Exception error) { return " Windows 无法还原先前配置。" + error.Message; }
    }
}
