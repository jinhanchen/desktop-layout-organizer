using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using Microsoft.Win32;
using Microsoft.CSharp.RuntimeBinder;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using UiTimer = System.Windows.Forms.Timer;

internal sealed partial class Organizer : ApplicationContext
{
    private readonly DataFile file;
    internal readonly GroupIconLoader GroupIcons = new GroupIconLoader();
    private readonly DesktopInventoryReader desktopInventory = new DesktopInventoryReader(ReadDesktopItems);
    private readonly OrganizerData data;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu;
    private readonly ToolStripMenuItem forceItem, pages, recentLayouts;
    private readonly UiTimer timer;
    private int[] menuPages = new int[0];
    private NamedLayout[] recentMenuLayouts;
    private readonly EventWaitHandle activation;
    private readonly DesktopIconFilter desktopFilter;
    private readonly DesktopMarquee desktopMarquee;
    private readonly HashSet<string> desktopFolders = new HashSet<string>(GroupItems.PathComparer);
    private long nextIconCheck;
    private readonly DesktopIconRefresh iconRefresh;
    private readonly DesktopShortcutChanges shortcutChanges;
    private readonly DesktopIconAudit iconAudit;
    private bool syncingDesktopIcons;
    private SettingsWindow manager;
    private const string FixedLayoutKey = "manual-layout";
    private string LayoutKey { get { return data.AdaptiveLayout ? active.ProfileKey : FixedLayoutKey; } }
    private readonly List<GroupWindow> windows = new List<GroupWindow>();
    private GridGuideWindow verticalGuide, horizontalGuide;
    private IList<PlacedGroup> layout = new List<PlacedGroup>();
    private readonly DisplayTransition transition = new DisplayTransition();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Topology active;
    private long nextDisplayRead, wallpaperRefreshAt, foregroundUntil;
    private int displayEvent, wallpaperEvent;
    private Glass material;
    private bool wallpaperOnly;
    private IntPtr iconWindow;
    private long? iconWindowMissingSince;
    internal const string DragFormat = "DesktopLayoutOrganizer.Reference";
    private GroupItemDrag draggedItem;
    private string dragToken;
    private int page;
    private bool dragging, disposed;
    private Profile temporaryProfile;
    private string temporaryTopology;
    private Profile CurrentDraft
    {
        get { return temporaryProfile != null && active.ProfileKey == temporaryTopology &&
            temporaryProfile.Key == LayoutKey ? temporaryProfile : null; }
    }
    internal bool AutoSaveLayout { get { return data.AutoSaveLayout; } }
    private readonly Icon trayIcon;
    public bool LayoutLocked { get { return data.LayoutLocked; } }
    internal int UsageDays { get { return Math.Max(1, data.UsageDates.Count); } }
    internal IEnumerable<NamedLayout> SavedLayouts { get { return data.OrderedNamedLayouts(); } }
    internal NamedLayout MostRecentSavedLayout { get { return data.NamedLayouts.FirstOrDefault(); } }

    public Organizer(DataFile file, OrganizerData data, EventWaitHandle activation, bool quietStart = false)
        : this(file, data, activation, quietStart, new WindowsDisplayConfig()) { }

    internal Organizer(DataFile file, OrganizerData data, EventWaitHandle activation, bool quietStart, IWindowsDisplays displays)
    {
        this.systemDisplays = displays;
        this.file = file;
        this.data = data;
        this.activation = activation;
        var initial = Platform.ReadTopology();
        if (initial.Displays.Length > 0 && data.Groups.Count > 0 &&
            data.Appearance.Transparency > 0 && !SystemInformation.HighContrast)
        {
            material = new Glass(initial.Displays);
            material.PrefetchPrimary();
        }
        if (file != null)
        {
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
            {
                string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
                if (!string.IsNullOrEmpty(path)) desktopFolders.Add(path);
            }
            desktopFilter = new DesktopIconFilter();
            desktopMarquee = new DesktopMarquee(desktopFilter);
            iconRefresh = new DesktopIconRefresh(delegate { SyncDesktopIcons(true); });
            iconAudit = new DesktopIconAudit(DesktopView.Connect, iconRefresh.Schedule);
            // Start the same inventory request used by the first desktop frame while
            // the UI thread is creating group windows. Never wait on Explorer here.
            if (quietStart && DesktopLayerEnabled && initial.Displays.Length > 0 &&
                Platform.DesktopIconWindow(Platform.DesktopHost()) != IntPtr.Zero)
                desktopInventory.Request(null);
        }
        // Start the visible groups and their Shell requests before building the tray.
        timer = new UiTimer { Interval = 180 };
        timer.Tick += delegate { Tick(); };
        pages = new ToolStripMenuItem("布局页面");
        forceItem = new ToolStripMenuItem("临时置顶格子（8 秒）", null, delegate {
            long now = clock.ElapsedMilliseconds;
            foregroundUntil = foregroundUntil > now ? 0 : now + 8000;
            RefreshVisibility();
        });
        if (initial.Displays.Length > 0) SetTopology(initial);
        trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("显示桌面格子", null, delegate { foregroundUntil = 0; RefreshVisibility(); });
        trayMenu.Items.Add("打开管理面板…", null, delegate { Open(); });
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("新建分组…", null, delegate { AddGroup(); });
        var lockItem = new ToolStripMenuItem("锁定格子位置和尺寸", null, delegate { ToggleLock(); });
        trayMenu.Opening += delegate { lockItem.Checked = data.LayoutLocked; };
        trayMenu.Items.Add(lockItem);
        if (file != null) AddDesktopLayerMenu();
        trayMenu.Items.Add("查找项目…", null, delegate { SearchItems(); });
        trayMenu.Items.Add(forceItem);
        trayMenu.Items.Add(pages);
        trayMenu.Items.Add("保存布局…", null, delegate {
            var saved = SaveCurrent(manager);
            if (manager != null && saved != null) manager.SavedLayoutChanged(saved);
        });
        recentLayouts = new ToolStripMenuItem("最近保存的布局");
        trayMenu.Items.Add(recentLayouts);
        trayMenu.Opening += delegate { UpdateNamedLayoutMenu(); };
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出", null, delegate {
            if (desktopFilter != null && !desktopFilter.Restore())
                MessageBox.Show("资源管理器暂时没有响应。可以重新打开整理器，关闭设置里的隐藏选项，或重新登录以恢复原桌面图标。", "恢复桌面图标");
            ExitThread();
        });
        trayIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        tray = new NotifyIcon { Text = "多屏桌面整理器", Icon = trayIcon ?? SystemIcons.Application,
            ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += delegate { Open(); };
        if (file != null && !quietStart) Open();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        if (desktopFolders.Count > 0) shortcutChanges = new DesktopShortcutChanges(desktopFolders);
        timer.Start();
        if (file != null && file.Recovered)
            tray.ShowBalloonTip(4500, "已从备份恢复", "上次的布局文件无法读取，已加载最近可用的备份。", ToolTipIcon.Info);
    }

    private void Open()
    {
        RecordUsage();
        ShowSettings();
        RefreshVisibility();
    }

    private void RecordUsage()
    {
        if (file == null) return;
        DateTime today = DateTime.Today;
        var days = data.UsageDates.ToList();
        if (days.Count == 0)
        {
            DateTime? first = file.FirstKnownUse;
            if (first.HasValue && first.Value < today)
                days.Add(first.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
        string current = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (days.Contains(current)) return;
        var previous = data.UsageDates;
        days.Add(current);
        data.UsageDates = days;
        // Keep the recovered state and its warning until the user explicitly saves a change.
        if (!file.Recovered)
        {
            try { file.Save(data); }
            catch (IOException) { data.UsageDates = previous; }
            catch (UnauthorizedAccessException) { data.UsageDates = previous; }
            catch (InvalidOperationException) { data.UsageDates = previous; }
        }
        if (manager != null) manager.SyncGroups();
    }

    private void OnDisplaySettingsChanged(object sender, EventArgs args)
    {
        Interlocked.Exchange(ref displayEvent, 1);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume || args.Mode == PowerModes.Suspend)
            Interlocked.Exchange(ref displayEvent, 1);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (args.Category == UserPreferenceCategory.Desktop || args.Category == UserPreferenceCategory.Color ||
            args.Category == UserPreferenceCategory.Accessibility || args.Category == UserPreferenceCategory.General)
            Interlocked.Exchange(ref wallpaperEvent, 1);
    }

    public void PaintGlass(Graphics target, Rectangle bounds, bool translucent, Color tint)
    {
        if (material != null) material.Paint(target, bounds, translucent, wallpaperOnly, data.Appearance, tint);
        else target.Clear(SystemInformation.HighContrast ? SystemColors.Window : tint);
    }

    internal int FrostRevision { get; private set; }

    internal void PaintManagementFrost(Graphics target, Rectangle bounds, Color tint, bool rail)
    {
        if (material != null && !SystemInformation.HighContrast)
            material.PaintWorkspace(target, bounds, tint, rail, data.Appearance);
        else
            using (var brush = new SolidBrush(tint)) target.FillRectangle(brush, 0, 0, bounds.Width, bounds.Height);
    }

    private void ResetMaterial()
    {
        if (material != null) material.Dispose();
        material = active == null ? null : new Glass(active.Displays);
        FrostRevision++;
        if (manager != null) manager.Invalidate(true);
    }

    private void Tick()
    {
        long now = clock.ElapsedMilliseconds;
        if (Interlocked.Exchange(ref wallpaperEvent, 0) != 0) wallpaperRefreshAt = now + 360;
        if (Interlocked.Exchange(ref displayEvent, 0) != 0)
        {
            transition.MarkChanged(now);
            if (desktopMarquee != null) desktopMarquee.Cancel();
            ClearAlignment();
            nextDisplayRead = now;
            nextIconCheck = 0;
            if (desktopFilter != null) desktopFilter.ViewChanged();
        }
        if (now >= nextDisplayRead)
        {
            var observed = Platform.ReadTopology();
            if (transition.Observe(observed, active, now, dragging)) SetTopology(observed);
            nextDisplayRead = now + (transition.Pending ? 180 : 720);
        }
        FinishPendingScreenRestore(now);
        if (wallpaperRefreshAt > 0 && now >= wallpaperRefreshAt && !transition.Pending && !dragging)
        {
            wallpaperRefreshAt = 0;
            ResetMaterial();
            foreach (var window in windows) window.RefreshPanel();
        }
        if (activation != null && activation.WaitOne(0)) Open();
        RefreshVisibility();
        if (shortcutChanges != null && !dragging && !DisplaySwitching)
            RefreshShortcutImages(shortcutChanges.TakeReady());
        if (now >= nextIconCheck) SyncDesktopIcons(false);
    }

    internal void RefreshShortcutImages(string[] paths)
    {
        if (disposed || paths == null) return;
        foreach (var window in windows) window.InvalidateShortcutImages(paths);
        if (DesktopLayerReady && desktopLayer.InvalidateShortcutImages(paths))
            LoadDesktopLayerImages(desktopLayer);
    }

    private void SyncDesktopIcons(bool forceScan)
    {
        if (disposed || desktopFilter == null || syncingDesktopIcons) return;
        if (forceScan)
        {
            nextIconCheck = 0;
            desktopFilter.ViewChanged();
        }
        if (dragging || desktopMarquee.IsTracking) return;
        if (DesktopLayerEnabled)
        {
            UpdateDesktopLayer(clock.ElapsedMilliseconds);
            return;
        }
        syncingDesktopIcons = true;
        try
        {
            long now = clock.ElapsedMilliseconds;
            if (!data.HideGroupedIcons || !desktopMarquee.IsAvailable ||
                (iconWindowMissingSince.HasValue && now - iconWindowMissingSince.Value >= 2700))
                desktopFilter.Restore();
            else if (iconWindow != IntPtr.Zero)
            {
                bool arrange = data.AdaptiveLayout && !transition.Pending && Volatile.Read(ref displayEvent) == 0;
                desktopFilter.Apply(data.Groups.SelectMany(group => group.Paths), now, arrange ? active : null, IsStable,
                    iconWindow, windows.Select(window => window.Bounds).ToArray(), iconAudit);
            }
            nextIconCheck = now + 900;
            if (desktopFilter.NeedsRetry) iconRefresh.Schedule();
        }
        finally { syncingDesktopIcons = false; }
    }

    private bool IsStable()
    {
        var observed = Platform.ReadTopology();
        return pendingScreenRestore == null && transition.CanSave(observed, active, Volatile.Read(ref displayEvent) != 0);
    }

    private void SetTopology(Topology topology)
    {
        bool initialMaterial = active == null && material != null;
        bool changed = active == null || active.ProfileKey != topology.ProfileKey;
        active = topology;
        if (changed)
        {
            // A Windows mode change may still fail and return to its starting desktop.
            if (pendingScreenRestore == null && CurrentDraft == null) temporaryProfile = null;
            var draft = CurrentDraft;
            page = draft == null ? ProfilePage(LayoutKey) : draft.Page;
        }
        if (!initialMaterial) ResetMaterial();
        Reflow();
    }

    private int ProfilePage(string key)
    {
        var profile = data.Find(key);
        return profile == null ? 0 : profile.Page;
    }

    private void Reflow()
    {
        if (active == null) return;
        ShowLayout(GroupLayout.Arrange(active, data, CurrentDraft ?? data.Find(LayoutKey)));
    }

    private void ShowLayout(IList<PlacedGroup> placements)
    {
        layout = placements;
        var available = layout.Select(p => p.Page).Distinct().OrderBy(n => n).ToArray();
        if (available.Length > 0 && !available.Contains(page)) page = available[0];
        if (!menuPages.SequenceEqual(available))
        {
            while (pages.DropDownItems.Count > 0) pages.DropDownItems[0].Dispose();
            for (int index = 0; index < available.Length; index++)
                pages.DropDownItems.Add(new ToolStripMenuItem("第 " + (index + 1) + " 页", null, SelectPage) { Tag = available[index] });
            menuPages = available;
        }
        pages.Enabled = available.Length > 1;
        ShowPage();
    }

    private void SelectPage(object sender, EventArgs args)
    {
        int target = (int)((ToolStripMenuItem)sender).Tag;
        if (target == page || !CanChangeLayout()) return;
        if (!WritePosition((store, key) => store.SavePage(key, target))) return;
        page = target;
        ShowPage();
    }

    private void ReflowGroups()
    {
        Reflow();
        if (manager != null) manager.SyncGroups();
    }

    private void ShowPage()
    {
        foreach (ToolStripMenuItem choice in pages.DropDownItems) choice.Checked = (int)choice.Tag == page;
        var previous = windows.ToDictionary(window => window.Group);
        var next = new List<GroupWindow>();
        var created = new List<GroupWindow>();
        try
        {
            foreach (var found in layout.Where(p => p.Page == page))
            {
                GroupWindow window;
                if (previous.TryGetValue(found.Group, out window))
                {
                    previous.Remove(found.Group);
                    window.UpdatePlacement(found);
                }
                else
                {
                    window = new GroupWindow(this, found);
                    created.Add(window);
                    window.QueueVisibleIcons();
                }
                next.Add(window);
            }
        }
        catch
        {
            foreach (var window in created) window.Dispose();
            throw;
        }
        windows.Clear();
        windows.AddRange(next);
        foreach (var removed in previous.Values) removed.Dispose();
        foreach (ToolStripMenuItem menuPage in pages.DropDownItems) menuPage.Checked = false;
        var keys = layout.Select(p => p.Page).Distinct().OrderBy(n => n).ToList();
        int selected = keys.IndexOf(page);
        if (selected >= 0 && selected < pages.DropDownItems.Count)
            ((ToolStripMenuItem)pages.DropDownItems[selected]).Checked = true;
        RefreshVisibility();
    }

    private bool DisplaySwitching { get { return transition.Pending || Volatile.Read(ref displayEvent) != 0; } }

    private void RefreshVisibility()
    {
        long now = clock.ElapsedMilliseconds;
        bool foreground = now < foregroundUntil;
        forceItem.Checked = foreground;
        bool switching = DisplaySwitching;
        IntPtr desktop = Platform.DesktopHost();
        var nextIconWindow = Platform.DesktopIconWindow(desktop);
        iconWindowMissingSince = nextIconWindow == IntPtr.Zero ? iconWindowMissingSince ?? now : (long?)null;
        if (iconRefresh != null) iconRefresh.Watch((data.HideGroupedIcons || DesktopLayerEnabled) ? nextIconWindow : IntPtr.Zero);
        bool iconWindowChanged = nextIconWindow != iconWindow;
        if (iconWindowChanged)
        {
            CloseDesktopLayer();
            if (iconWindow != IntPtr.Zero) desktopInventory.Invalidate();
            iconWindow = nextIconWindow;
            nextIconCheck = 0;
        }
        if (iconWindow != IntPtr.Zero && !switching)
        {
            bool competingPanels = Platform.HasTencentGridSurface(desktop);
            if (wallpaperOnly != competingPanels)
            {
                wallpaperOnly = competingPanels;
                foreach (var window in windows) window.RefreshPanel();
            }
        }
        // Keep Explorer usable until the filtered desktop has actually painted.
        // Loading shell icons and the wallpaper can proceed while the groups are hidden.
        if (DesktopLayerEnabled && !wallpaperOnly && !DesktopLayerReady)
        {
            if (!switching && iconWindow != IntPtr.Zero && (iconWindowChanged || now >= nextIconCheck))
                SyncDesktopIcons(iconWindowChanged);
            return;
        }
        foreach (var window in windows)
            if (window.TopMost != foreground) window.TopMost = foreground;
        if (foreground)
        {
            foreach (var window in windows)
                window.ShowInDesktopOrder();
        }
        else
        {
            var handles = windows.Select(window => window.Handle).ToArray();
            // While Explorer replaces or raises its host, keep the same windows behind
            // all apps and let the next tick re-anchor them without a focus-based hide.
            bool placed = (desktop != IntPtr.Zero && Platform.KeepAboveDesktop(desktop, handles)) ||
                Platform.KeepAtBottom(handles);
            foreach (var window in windows)
            {
                if (placed) window.ShowInDesktopOrder();
                else if (window.Visible) window.Hide();
            }
        }
        if (iconWindowChanged && iconRefresh != null && iconWindow != IntPtr.Zero) SyncDesktopIcons(true);
    }

    private bool Write(Action rollback = null, IWin32Window owner = null)
    {
        if (file == null) return true;
        try { file.Save(data); return true; }
        catch (Exception error)
        {
            string message = error.Message;
            try { if (rollback != null) rollback(); }
            catch (Exception recovery) { message += Environment.NewLine + recovery.Message; }
            MessageBox.Show(owner, message, "布局保存失败");
            return false;
        }
    }

    private void ShowSettings()
    {
        if (manager != null)
        {
            if (manager.WindowState == FormWindowState.Minimized) manager.WindowState = FormWindowState.Normal;
            Platform.EnsureWindowShown(manager.Handle);
            manager.Activate();
            return;
        }
        try
        {
            bool? registered;
            try { registered = StartupRegistration.Enabled; }
            catch (UnauthorizedAccessException) { registered = null; }
            catch (System.Security.SecurityException) { registered = null; }
            catch (IOException) { registered = null; }
            var window = new SettingsWindow(this, data.Groups, desktopInventory,
                registered, data.AdaptiveLayout, data.HideGroupedIcons, null, Screen.FromPoint(Cursor.Position));
            manager = window;
            window.FormClosed += delegate { if (manager == window) manager = null; };
            window.Show();
            Platform.EnsureWindowShown(window.Handle);
            window.Activate();
        }
        catch (Exception error)
        {
            if (manager != null) manager.Dispose();
            manager = null;
            MessageBox.Show(error.Message, "无法打开管理面板");
        }
    }

    private static DesktopView.DesktopItem[] ReadDesktopItems()
    {
        try
        {
            using (var view = DesktopView.Connect()) return view.Inventory();
        }
        catch (COMException) { return null; }
        catch (RuntimeBinderException) { return null; }
        catch (InvalidCastException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal bool ApplySettings(bool? startWithWindows, bool adaptiveLayout, bool hideGroupedIcons, IWin32Window owner,
        bool? autoSaveLayout = null)
    {
        bool previousAutoSave = data.AutoSaveLayout;
        bool adaptive = data.AdaptiveLayout;
        bool startup = data.StartWithWindows;
        bool hide = data.HideGroupedIcons;
        if (adaptive != adaptiveLayout && !IsStable())
        {
            MessageBox.Show(owner, "显示器配置正在切换，等格子恢复后再调整自适应布局。", "显示器正在切换");
            return false;
        }
        Profile fixedLayout = data.Find(FixedLayoutKey);
        try
        {
            bool? priorStartupRegistration = startWithWindows.HasValue ? (bool?)StartupRegistration.Enabled : null;
            if (priorStartupRegistration != startWithWindows) StartupRegistration.SetEnabled(startWithWindows.Value);
            if (adaptive && !adaptiveLayout)
            {
                // Switching profile modes must never promote unsaved drag positions.
                var source = data.Find(LayoutKey);
                var fixedProfile = source == null ? new Profile() : source.Copy();
                fixedProfile.Key = FixedLayoutKey;
                if (CurrentDraft == null)
                {
                    fixedProfile.Positions = layout.Select(item => item.ToPosition()).ToList();
                    fixedProfile.Page = page;
                }
                data.ReplaceProfile(FixedLayoutKey, fixedProfile);
            }
            data.AdaptiveLayout = adaptiveLayout;
            data.AutoSaveLayout = autoSaveLayout ?? previousAutoSave;
            if (startWithWindows.HasValue) data.StartWithWindows = startWithWindows.Value;
            data.HideGroupedIcons = hideGroupedIcons;
            if (!Write(delegate {
                data.AdaptiveLayout = adaptive;
                data.StartWithWindows = startup;
                data.HideGroupedIcons = hide;
                data.AutoSaveLayout = previousAutoSave;
                data.ReplaceProfile(FixedLayoutKey, fixedLayout);
                if (priorStartupRegistration != startWithWindows) StartupRegistration.SetEnabled(priorStartupRegistration.Value);
            }, owner)) return false;
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, error.Message, "无法修改设置");
            return false;
        }
        if (adaptive != data.AdaptiveLayout || (data.AutoSaveLayout && temporaryProfile != null))
        {
            temporaryProfile = null;
            page = ProfilePage(LayoutKey);
            Reflow();
        }
        if (desktopFilter != null && !data.HideGroupedIcons) desktopFilter.Restore();
        nextIconCheck = 0;
        return true;
    }

    private void UpdateNamedLayoutMenu()
    {
        if (recentMenuLayouts != null && data.NamedLayouts.SequenceEqual(recentMenuLayouts)) return;
        recentMenuLayouts = data.NamedLayouts.ToArray();
        while (recentLayouts.DropDownItems.Count > 0) recentLayouts.DropDownItems[0].Dispose();
        foreach (var saved in data.NamedLayouts.Take(4)) AddLayoutMenuItem(recentLayouts, saved);
        if (data.NamedLayouts.Count == 0)
            recentLayouts.DropDownItems.Add(new ToolStripMenuItem("尚未保存布局") { Enabled = false });
        if (data.NamedLayouts.Count <= 4) return;
        recentLayouts.DropDownItems.Add(new ToolStripSeparator());
        var older = new ToolStripMenuItem("更早保存的布局");
        foreach (var saved in data.NamedLayouts.Skip(4)) AddLayoutMenuItem(older, saved);
        recentLayouts.DropDownItems.Add(older);
    }

    private void AddLayoutMenuItem(ToolStripMenuItem menu, NamedLayout saved)
    {
        menu.DropDownItems.Add(saved.Name.Replace("&", "&&"), null, delegate {
            string result = RestoreLayout(saved);
            tray.ShowBalloonTip(2000, "桌面布局", result, ToolTipIcon.Info);
        });
    }

    private bool CanChangeLayout(string expectedGeometry = null, string expectedKey = null)
    {
        if (!dragging && IsStable())
        {
            if (expectedGeometry == null || (active.GeometryKey == expectedGeometry && LayoutKey == expectedKey))
                return true;
            tray.ShowBalloonTip(2500, "显示配置已改变", "请在当前显示配置下重新保存布局。", ToolTipIcon.Info);
            return false;
        }
        tray.ShowBalloonTip(2500, "布局暂时不可更改", "请结束拖动或等显示配置稳定后重试。", ToolTipIcon.Info);
        return false;
    }

    internal NamedLayout SaveCurrent(IWin32Window owner)
    {
        if (!CanChangeLayout()) { ScreenNotice("当前屏幕无法保存。请结束拖动或等显示配置稳定后重试。", owner); return null; }
        string geometry = active.GeometryKey;
        string key = LayoutKey;
        string name = Prompt("保存布局", "布局 " + DateTime.Now.ToString("MM-dd HH-mm"), owner);
        if (name == null) return null;
        if (!CanChangeLayout(geometry, key)) { ScreenNotice("当前屏幕无法保存。显示配置已变化，请重新保存。", owner); return null; }
        return SaveSnapshot(name, data.FindNamedLayout(name), geometry, key, owner);
    }

    internal NamedLayout UpdateLayout(NamedLayout target, IWin32Window owner)
    {
        if (!data.NamedLayouts.Contains(target)) return null;
        if (!CanChangeLayout()) { ScreenNotice("当前屏幕无法保存。请等显示配置稳定后重试。", owner); return null; }
        return SaveSnapshot(target.Name, target, active.GeometryKey, LayoutKey, owner);
    }

    private NamedLayout SaveSnapshot(string name, NamedLayout previous, string geometry, string key, IWin32Window owner)
    {
        if (previous != null && MessageBox.Show(owner, "要用当前桌面更新「" + previous.Name + "」吗？原有布局将被替换。",
            "更新已保存布局", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.OK) return null;
        if (data.FindNamedLayout(name) != previous) return null;
        if (!CanChangeLayout(geometry, key)) { ScreenNotice("当前屏幕无法保存。确认期间显示配置已变化，请重试。", owner); return null; }
        List<SavedScreen> screens;
        try { screens = CaptureScreens(previous); }
        catch (Exception error)
        {
            ScreenNotice("当前屏幕无法保存。" + error.Message, owner);
            return null;
        }
        var saved = EditSavedLayout(() => data.SaveNamedLayout(name, page, layout, screens), owner, key);
        if (saved != null) tray.ShowBalloonTip(2200, "布局已保存", saved.Name, ToolTipIcon.Info);
        return saved;
    }

    internal NamedLayout RenameLayout(NamedLayout target, IWin32Window owner)
    {
        string name = target.Name;
        while (data.NamedLayouts.Contains(target))
        {
            name = Prompt("重命名布局", name, owner);
            if (name == null || !data.NamedLayouts.Contains(target)) return null;
            if (name == target.Name) return target;
            var existing = data.FindNamedLayout(name);
            if (existing == null || existing == target)
                return EditSavedLayout(() => data.RenameNamedLayout(target, name), owner, renamedFrom: target.Name);
            MessageBox.Show(owner, "已有名为「" + existing.Name + "」的布局，请换一个名称。", "布局名称已使用",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        return null;
    }

    internal NamedLayout DuplicateLayout(NamedLayout target, IWin32Window owner)
    {
        return EditSavedLayout(() => data.DuplicateNamedLayout(target), owner);
    }

    internal NamedLayout MoveLayout(NamedLayout target, int direction, IWin32Window owner)
    {
        return EditSavedLayout(() => data.MoveNamedLayout(target, direction), owner);
    }

    private NamedLayout EditSavedLayout(Func<NamedLayout> change, IWin32Window owner, string key = null, string renamedFrom = null)
    {
        var previousLayouts = data.NamedLayouts;
        var previousOrder = data.NamedLayoutOrder;
        var previousProfile = key == null ? null : data.Find(key);
        var renamedProfiles = data.Profiles.Where(p => renamedFrom != null && string.Equals(p.ActiveLayoutName,
            renamedFrom, StringComparison.OrdinalIgnoreCase)).ToArray();
        var saved = change();
        if (saved == null) return null;
        if (key != null)
        {
            var profile = new Profile { Key = key, Page = page, Positions = layout.Select(item => item.ToPosition()).ToList() };
            BindLayout(profile, saved);
            data.ReplaceProfile(key, profile);
        }
        foreach (var profile in renamedProfiles) profile.ActiveLayoutName = saved.Name;
        if (!Write(delegate {
            data.NamedLayouts = previousLayouts;
            data.NamedLayoutOrder = previousOrder;
            foreach (var profile in renamedProfiles) profile.ActiveLayoutName = renamedFrom;
            if (key != null) data.ReplaceProfile(key, previousProfile);
        }, owner)) return null;
        if (key != null) temporaryProfile = null;
        return saved;
    }

    internal string RestoreLayout(NamedLayout saved)
    {
        if (pendingScreenRestore != null) return "正在切换显示配置，请稍候。";
        if (!data.NamedLayouts.Contains(saved)) return "这个布局已更改，请重新选择。";
        if (!CanChangeLayout()) return "尚未切换。请结束拖动或等屏幕稳定后再点一次。";
        if (saved.HasScreenSnapshot) return RestoreScreenSnapshot(saved);
        string key = LayoutKey;
        var previousProfile = data.Find(key);
        var target = new OrganizerData { Groups = data.Groups };
        if (!target.ApplyNamedLayout(key, saved, active)) return "这个布局里没有可恢复的格子。";
        var profile = target.Find(key);
        BindLayout(profile, saved);
        data.ReplaceProfile(key, profile);
        if (!Write(() => data.ReplaceProfile(key, previousProfile), manager))
            return "切换失败，未能保存当前屏幕的布局。";
        temporaryProfile = null;
        page = profile.Page;
        Reflow();
        return "已切换至「" + saved.Name + "」";
    }

    public void BeginDrag() { dragging = true; }

    public void CancelDrag()
    {
        dragging = false;
        ClearAlignment();
    }

    internal Rectangle AlignGroupDrag(Group group, Rectangle raw, ResizeEdge resizeEdges, Size minimumSize)
    {
        if (active == null || transition.Pending || Volatile.Read(ref displayEvent) != 0)
        {
            ClearAlignment();
            return raw;
        }
        var placement = resizeEdges == ResizeEdge.None ? null : layout.FirstOrDefault(item => item.Group == group);
        var display = placement != null ? placement.Display : active.Displays.OrderByDescending(screen => {
            var overlap = Rectangle.Intersect(screen.Bounds, raw);
            return (long)overlap.Width * overlap.Height;
        }).FirstOrDefault();
        if (display == null) return raw;
        var others = windows.Where(window => window.Group != group && window.Visible &&
            display.Work.IntersectsWith(window.Bounds)).Select(window => window.Bounds);
        if (placement != null)
            raw = GridResize.Constrain(raw, GroupLayout.ResizeArea(display, group),
                new Size(display.Pixels(1400), display.Pixels(1000)), resizeEdges);
        var result = GridAlignment.Find(raw, others, display.Work, Math.Max(1, display.Pixels(6)), resizeEdges, minimumSize);
        Position resize;
        if (placement != null && !GroupLayout.TryResizePosition(layout, placement, result.Bounds, out resize))
        {
            ClearAlignment();
            if (GroupLayout.TryResizePosition(layout, placement, raw, out resize)) return raw;
            return windows.First(window => window.Group == group).Bounds;
        }
        var dragged = windows.FirstOrDefault(window => window.Group == group);
        if (dragged != null)
        {
            ShowAlignment(ref verticalGuide, result.Vertical, dragged.Handle);
            ShowAlignment(ref horizontalGuide, result.Horizontal, dragged.Handle);
        }
        return result.Bounds;
    }

    private static void ShowAlignment(ref GridGuideWindow window, Rectangle line, IntPtr? belowWindow = null)
    {
        if (window == null && line.Width > 0 && line.Height > 0) window = new GridGuideWindow();
        if (window != null) window.SetLine(line, belowWindow);
    }

    private void ClearAlignment()
    {
        ShowAlignment(ref verticalGuide, Rectangle.Empty);
        ShowAlignment(ref horizontalGuide, Rectangle.Empty);
    }

    public void FinishDrag(PlacedGroup item, Rectangle bounds, ResizeEdge edges)
    {
        CancelDrag();
        if (LayoutLocked || item.Group.Locked || !IsStable())
        {
            Reflow();
            return;
        }
        Position position;
        bool fits = edges == ResizeEdge.None ? GroupLayout.TryDragPosition(active, layout, item, bounds, out position) :
            GroupLayout.TryResizePosition(layout, item, bounds, out position);
        if (!fits)
        {
            Reflow();
            return;
        }
        if (WritePosition((store, key) => {
            store.SaveProfile(key, layout);
            store.SavePosition(key, position);
        }, item.Group.Id, Reflow)) Reflow();
    }

    public void SetIcon(PlacedGroup item, int icon)
    {
        if (!IsStable() || item.Icon == icon) return;
        if (WritePosition((store, key) => store.SaveIcon(key, item, icon), item.Group.Id)) Reflow();
    }

    private static string Prompt(string title, string current, IWin32Window owner)
    {
        using (var dialog = new Form { Text = title, Width = 375, Height = 146, ShowInTaskbar = false,
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, Font = SystemFonts.MessageBoxFont })
        {
            var text = new TextBox { Left = 16, Top = 17, Width = 328, Text = current, MaxLength = 64 };
            var confirm = new Button { Left = 182, Top = 54, Width = 76, Text = "确定", DialogResult = DialogResult.OK };
            var cancel = new Button { Left = 268, Top = 54, Width = 76, Text = "取消", DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange(new Control[] { text, confirm, cancel });
            dialog.AcceptButton = confirm;
            dialog.CancelButton = cancel;
            text.SelectAll();
            if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
            return string.IsNullOrWhiteSpace(text.Text) ? null : text.Text.Trim();
        }
    }

    public void ToggleLock()
    {
        bool previous = data.LayoutLocked;
        data.LayoutLocked = !previous;
        if (Write(() => data.LayoutLocked = previous)) RefreshItems();
    }

    internal bool SetListDisplay(Group group, bool list)
    {
        if (!data.Groups.Contains(group)) return false;
        if (group.ListDisplay == list) return true;
        bool previous = group.ListDisplay;
        group.ListDisplay = list;
        if (!Write(() => group.ListDisplay = previous, manager)) return false;
        RefreshItems(group);
        return true;
    }

    public void ToggleGroupLock(Group group)
    {
        bool previous = group.Locked;
        group.Locked = !previous;
        if (Write(() => group.Locked = previous)) RefreshItems(group);
    }

    public bool ToggleCollapsed(PlacedGroup item)
    {
        if (!IsStable()) return false;
        bool collapsed = !item.Collapsed;
        if (!WritePosition((store, key) => store.SaveCollapsed(key, item, collapsed), item.Group.Id)) return false;
        item.Collapsed = collapsed;
        return true;
    }

    public void AddGroup()
    {
        CreateGroup(null);
    }

    internal Group CreateGroup(IWin32Window owner)
    {
        string name = Prompt("新建格子", "新格子", owner);
        if (name == null) return null;
        var group = new Group { Name = name };
        data.Groups.Add(group);
        if (!Write(() => data.Groups.Remove(group), owner)) return null;
        ReflowGroups();
        return group;
    }

    public void Rename(Group group) { RenameGroup(group, null); }

    internal void RenameGroup(Group group, IWin32Window owner)
    {
        if (!data.Groups.Contains(group)) return;
        TryRenameGroup(group, Prompt("重命名格子", group.Name, owner), owner);
    }

    internal bool TryRenameGroup(Group group, string input, IWin32Window owner)
    {
        if (!data.Groups.Contains(group) || string.IsNullOrWhiteSpace(input)) return false;
        string name = input.Trim();
        if (name.Length > 64) return false;
        if (name == group.Name) return true;
        string previous = group.Name;
        group.Name = name;
        if (!Write(() => group.Name = previous, owner)) return false;
        ReflowGroups();
        return true;
    }

    public void RemoveGroup(Group group) { DeleteGroup(group, null); }

    internal void DeleteGroup(Group group, IWin32Window owner)
    {
        if (!data.Groups.Contains(group)) return;
        if (MessageBox.Show(owner, "解散「" + group.Name + "」？格子里的项目会回到「未分类」，文件、文件夹和快捷方式都保留在原来的位置。", "解散格子",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        int index = data.Groups.IndexOf(group);
        if (index < 0) return;
        var previous = data.Profiles.ToDictionary(profile => profile, profile => profile.Positions);
        data.Groups.RemoveAt(index);
        foreach (var profile in data.Profiles)
            profile.Positions = profile.Positions.Where(position => position.GroupId != group.Id).ToList();
        if (!WriteMembership(group.Paths, delegate {
            data.Groups.Insert(index, group);
            foreach (var record in previous) record.Key.Positions = record.Value;
        }, owner)) return;
        nextIconCheck = 0;
        ReflowGroups();
    }

    internal DesktopView.DesktopItem[] UnassignedItems(DesktopView.DesktopItem[] inventory)
    {
        return GroupItems.UnassignedItems(data, inventory, desktopFolders);
    }

    private bool WriteMembership(IEnumerable<string> released, Action rollback, IWin32Window owner)
    {
        var previous = data.UnassignedPaths;
        data.UnassignedPaths = GroupItems.ReleasedPaths(data, released);
        return Write(delegate {
            data.UnassignedPaths = previous;
            rollback();
        }, owner);
    }

    internal bool ChangeMembership(Group source, Group target, IEnumerable<string> paths, IWin32Window owner)
    {
        if (source == target || (source != null && !data.Groups.Contains(source)) ||
            (target != null && !data.Groups.Contains(target))) return false;

        var sourceBefore = source == null ? null : source.Paths.ToArray();
        var targetBefore = target == null ? null : target.Paths.ToArray();
        var requested = paths.Distinct(GroupItems.PathComparer).ToArray();
        IEnumerable<string> released = Enumerable.Empty<string>();
        if (source == null)
        {
            var grouped = GroupItems.AssignedPaths(data.Groups);
            var retained = new HashSet<string>(data.UnassignedPaths, GroupItems.PathComparer);
            if (requested.Any(grouped.Contains) || requested.Any(path =>
                (!retained.Contains(path) || GroupItems.OnDesktop(path, desktopFolders)) && !File.Exists(path) && !Directory.Exists(path)))
                return false;
            if (!GroupItems.Add(target, requested, target.Paths.Count, path => true)) return false;
        }
        else
        {
            var picked = new HashSet<string>(requested, GroupItems.PathComparer);
            var selected = source.Paths.Where(picked.Contains).ToArray();
            if (selected.Length == 0) return false;
            if (target != null)
            {
                var elsewhere = GroupItems.AssignedPaths(data.Groups.Where(group => group != source && group != target));
                if (selected.Any(elsewhere.Contains)) return false;
                GroupItems.Add(target, selected, target.Paths.Count, path => true);
            }
            else released = selected;
            source.Paths.RemoveAll(picked.Contains);
        }
        if (!WriteMembership(released, delegate {
            if (source != null) source.Paths = sourceBefore.ToList();
            if (target != null) target.Paths = targetBefore.ToList();
        }, owner)) return false;
        if (source == null && DesktopLayerReady) desktopLayer.ExcludeGroupedItems(target.Paths);
        RefreshItems(source, target);
        nextIconCheck = 0;
        return true;
    }

    public void SearchItems()
    {
        using (var search = new ItemSearch(data.Groups))
            search.ShowDialog();
    }

    public static string ItemName(string path)
    {
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        return path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(name) :
            string.IsNullOrEmpty(name) ? path : name;
    }

    public static void OpenPath(string path)
    {
        ItemLauncher.Open(path);
    }

    public void AddFiles(Group group)
    {
        using (var dialog = new OpenFileDialog { Multiselect = true, DereferenceLinks = false,
            Title = "添加文件或快捷方式" })
            if (dialog.ShowDialog() == DialogResult.OK) AddPaths(group, dialog.FileNames);
    }

    public void AddFolder(Group group)
    {
        using (var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, Description = "添加文件夹引用" })
            if (dialog.ShowDialog() == DialogResult.OK) AddPaths(group, new[] { dialog.SelectedPath });
    }

    public void AddPaths(Group group, IEnumerable<string> paths, int index = int.MaxValue)
    {
        if (!data.Groups.Contains(group)) return;
        var assigned = GroupItems.AssignedPaths(data.Groups);
        var previous = group.Paths.ToList();
        if (!GroupItems.Add(group, paths, index,
            path => !assigned.Contains(path) && (File.Exists(path) || Directory.Exists(path)))) return;
        if (WriteMembership(Enumerable.Empty<string>(), () => group.Paths = previous, null))
        {
            if (DesktopLayerReady) desktopLayer.ExcludeGroupedItems(group.Paths);
            nextIconCheck = 0;
            RefreshItems(group);
        }
    }

    public void RemovePath(Group group, string path)
    {
        ChangeMembership(group, null, new[] { path }, null);
    }

    private void RefreshItems(params Group[] changed)
    {
        foreach (var window in windows)
            if (changed.Length == 0 || Array.IndexOf(changed, window.Group) >= 0)
            {
                window.DiscardRemovedIcons();
                window.RefreshPanel();
            }
        if (manager != null) manager.SyncGroups();
    }

    public void StartItemDrag(Control window, Group group, string path)
    {
        draggedItem = new GroupItemDrag(group, path);
        dragToken = Guid.NewGuid().ToString("N");
        BeginDrag();
        try
        {
            window.DoDragDrop(new DataObject(DragFormat, dragToken), DragDropEffects.Move);
        }
        finally
        {
            draggedItem = null;
            dragToken = null;
            CancelDrag();
        }
    }

    public GroupItemDrag ResolveDrag(IDataObject payload)
    {
        return draggedItem != null && payload.GetDataPresent(DragFormat, false) &&
            string.Equals(payload.GetData(DragFormat, false) as string, dragToken, StringComparison.Ordinal)
            ? draggedItem : null;
    }

    public void MoveItem(GroupItemDrag drag, Group target, int insertAt)
    {
        if (!data.Groups.Contains(drag.Source) || !data.Groups.Contains(target)) return;
        if (drag.Source != target && data.Groups.Any(group => group != drag.Source && group != target &&
            group.Paths.Contains(drag.Path, GroupItems.PathComparer))) return;
        var sourceBefore = drag.Source.Paths.ToList();
        var targetBefore = drag.Source == target ? sourceBefore : target.Paths.ToList();
        if (!GroupItems.Move(drag.Source, target, drag.Path, insertAt)) return;
        if (Write(delegate {
            drag.Source.Paths = sourceBefore;
            target.Paths = targetBefore;
        })) RefreshItems(drag.Source, target);
    }

    public string Smoke()
    {
        if (active == null || active.Displays.Length == 0 || windows.Count == 0)
            throw new InvalidOperationException("没有显示器或分组窗口。");
        RefreshVisibility();
        if (windows.Any(w => !w.Visible || !w.IsHandleCreated || !w.HasPresentedLayer))
            throw new InvalidOperationException("分组窗口创建失败。");
        if (windows.Count == 2)
        {
            var source = data.Groups[0];
            var target = data.Groups[1];
            string path = Application.ExecutablePath;
            AddPaths(source, new[] { path });
            AddPaths(target, new[] { path });
            if (target.Paths.Count != 0) throw new InvalidOperationException("同一个项目被加入了多个格子。");
            MoveItem(new GroupItemDrag(source, path), target, 0);
            if (source.Paths.Count != 0 || !target.Paths.SequenceEqual(new[] { path }) || !File.Exists(path))
                throw new InvalidOperationException("跨组移动了错误的项目。");
            var first = windows[0];
            var firstHandle = first.Handle;
            Reflow();
            if (windows[0] != first || first.Handle != firstHandle || !first.Visible)
                throw new InvalidOperationException("重新排版重建或隐藏了格子。");
            var grips = new[] { new Point(2, 2), new Point(first.Width / 2, 2), new Point(first.Width - 3, 2),
                new Point(2, first.Height / 2), new Point(first.Width - 3, first.Height / 2),
                new Point(2, first.Height - 3), new Point(first.Width / 2, first.Height - 3),
                new Point(first.Width - 3, first.Height - 3) };
            if (grips.Select(first.ResizeHit).Distinct().Count() != 8 ||
                grips.Any(point => first.ResizeHit(point) == ResizeEdge.None))
                throw new InvalidOperationException("桌面格子的四边与四角没有独立的缩放热区。");
            int fullHeight = first.Height;
            for (int i = 0; i < 12; i++)
            {
                first.ToggleCollapsed();
                if (first.Height >= fullHeight || first.Handle != firstHandle || !first.HasPresentedLayer)
                    throw new InvalidOperationException("分组折叠时丢失窗口或画面。");
                first.ToggleCollapsed();
                if (first.Height != fullHeight || first.Handle != firstHandle || !first.HasPresentedLayer)
                    throw new InvalidOperationException("分组展开时丢失窗口或画面。");
            }
            SetIcon(layout.First(placement => placement.Group == source), 54);
            if (first.Handle != firstHandle || !first.HasPresentedLayer ||
                layout.First(placement => placement.Group == source).Icon != 54)
                throw new InvalidOperationException("切换图标大小时丢失窗口或画面。");
        }
        using (var guide = new GridGuideWindow())
        {
            var work = active.Displays[0].Work;
            var line = new Rectangle(work.Left + 100, work.Top + 100, 1, 90);
            guide.SetLine(line);
            if (!guide.Visible || guide.Bounds != line) throw new InvalidOperationException("对齐线未按位置显示。");
            guide.SetLine(Rectangle.Empty);
            if (guide.Visible) throw new InvalidOperationException("拖动结束后对齐线未隐藏。");
        }
        using (var search = new ItemSearch(data.Groups))
        {
            search.Show();
            Application.DoEvents();
            if (!search.Visible || !search.IsHandleCreated) throw new InvalidOperationException("搜索窗口创建失败。");
        }
        for (int i = 1; i <= 5; i++) data.SaveNamedLayout("布局 " + i, page, layout);
        UpdateNamedLayoutMenu();
        if (!recentLayouts.DropDownItems.Cast<ToolStripItem>().Take(4).Select(item => item.Text)
            .SequenceEqual(new[] { "布局 5", "布局 4", "布局 3", "布局 2" }) ||
            ((ToolStripMenuItem)recentLayouts.DropDownItems[5]).DropDownItems[0].Text != "布局 1")
            throw new InvalidOperationException("托盘未按保存顺序显示最近四份布局。");
        recentLayouts.DropDownItems[0].PerformClick();
        if (data.Find(LayoutKey) == null || windows.Any(window => !window.Visible || !window.HasPresentedLayer))
            throw new InvalidOperationException("托盘选择没有立即显示保存的桌面布局。");
        var staged = System.IO.Path.GetTempFileName();
        try
        {
            var sampleDesktop = new[] {
                new DesktopView.DesktopItem { Name = "桌面测试项目", Path = staged },
                new DesktopView.DesktopItem { Name = "此电脑" }
            };
            var opened = new List<string>();
            using (var run = new SettingsWindow(this, data.Groups, () => sampleDesktop, true, true, true, opened.Add))
            {
                run.Show();
                Application.DoEvents();
                run.VerifyInteractions(staged);
                if (opened.Count != 1 || opened[0] != staged)
                    throw new InvalidOperationException("格子管理没有准确打开所选项目。");
            }
        }
        finally { File.Delete(staged); }

        return "PASS UI windows=" + windows.Count + "; search=visible; management=verified; gallery launch=verified; named layouts=verified; resize grips=8; fold cycles=12; monitors=" + active.Displays.Length + "; primary DPI=" +
            active.Displays[0].Dpi + "; work=" + active.Displays[0].Work;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            if (material != null) material.Dispose();
            if (pendingScreenRestore != null)
            {
                RollbackScreens(pendingScreenRestore);
                pendingScreenRestore = null;
            }
            timer.Dispose();
            CloseDesktopLayer();
            if (verticalGuide != null) verticalGuide.Dispose();
            if (horizontalGuide != null) horizontalGuide.Dispose();
            if (manager != null) manager.Dispose();
            if (iconAudit != null) iconAudit.Dispose();
            if (iconRefresh != null) iconRefresh.Dispose();
            if (shortcutChanges != null) shortcutChanges.Dispose();
            if (desktopMarquee != null) desktopMarquee.Dispose();
            if (desktopFilter != null) desktopFilter.Dispose();
            foreach (var window in windows) window.Dispose();
            GroupIcons.Dispose();
            desktopIcons.Dispose();
            tray.Visible = false;
            tray.Dispose();
            trayMenu.Dispose();
            if (trayIcon != null) trayIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}














