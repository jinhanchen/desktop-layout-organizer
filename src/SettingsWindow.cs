using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow : Form
{
    private static readonly Color Ink = Color.FromArgb(22, 40, 60);
    private static readonly Color Muted = Color.FromArgb(79, 96, 114);
    private static readonly Color Canvas = Color.FromArgb(224, 232, 241);
    private static readonly Color Rail = Color.FromArgb(211, 223, 235);
    private static readonly Color RailText = Color.FromArgb(42, 58, 76);
    private static readonly Color Accent = Color.FromArgb(79, 115, 150);
    private static readonly Color Paper = Color.FromArgb(239, 244, 249);
    private static readonly Color SelectedPaper = Color.FromArgb(216, 228, 241);
    private static readonly Color Border = Color.FromArgb(195, 208, 222);

    private readonly Organizer organizer;
    private readonly IList<Group> groups;
    private readonly DesktopInventoryReader inventoryReader;
    private readonly Action<string> openItem;
    private readonly FlowLayoutPanel navigation;
    private readonly Label title, subtitle, status, empty;
    private readonly Panel body, itemsPage, preferences, itemSurface;
    private readonly TextBox query;
    private readonly ListView items;
    private readonly Button iconMode, listMode;
    private readonly CheckBox startup, adaptive, hide, autoSave;
    private readonly Action showPendingSettings;
    private readonly ImageList icons, largeIcons;
    private readonly List<Bitmap> catalogImages = new List<Bitmap>();
    private sealed class CatalogIcon
    {
        internal int Index, RequestedPixels;
    }
    private readonly Dictionary<string, CatalogIcon> imageKeys = new Dictionary<string, CatalogIcon>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ListViewItem> pendingRows =
        new Dictionary<string, ListViewItem>(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<string> catalogRequests = new BlockingCollection<string>();
    private readonly Dictionary<string, List<GalleryEntry>> waitingIcons =
        new Dictionary<string, List<GalleryEntry>>(StringComparer.OrdinalIgnoreCase);
    private Thread catalogWorker;
    private volatile bool catalogClosing;
    private volatile int catalogPixels = 44;
    private DesktopView.DesktopItem[] inventory;
    private DesktopView.DesktopItem[] unassigned = new DesktopView.DesktopItem[0];
    private Group current;
    private bool unassignedList;
    private DateTime lastInventoryRead;
    private bool readingInventory, refreshAgain;
    private int scaleDpi = 96;

    public SettingsWindow(Organizer organizer, IList<Group> groups, Func<DesktopView.DesktopItem[]> readDesktop,
        bool? start, bool adapt, bool hideGrouped, Action<string> openItem = null)
        : this(organizer, groups, readDesktop, start, adapt, hideGrouped, openItem, Screen.FromPoint(Cursor.Position))
    {
    }

    internal SettingsWindow(Organizer organizer, IList<Group> groups, Func<DesktopView.DesktopItem[]> readDesktop,
        bool? start, bool adapt, bool hideGrouped, Action<string> openItem, Screen launchScreen)
        : this(organizer, groups, new DesktopInventoryReader(readDesktop), start, adapt, hideGrouped, openItem, launchScreen) { }

    internal SettingsWindow(Organizer organizer, IList<Group> groups, DesktopInventoryReader reader,
        bool? start, bool adapt, bool hideGrouped, Action<string> openItem, Screen launchScreen)
    {
        this.organizer = organizer;
        this.groups = groups;
        this.inventoryReader = reader;
        this.openItem = openItem ?? Organizer.OpenPath;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Text = "多屏桌面整理器 · 管理";
        FormBorderStyle = FormBorderStyle.None;
        ShowIcon = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Font = PanelFont(9);
        BackColor = Canvas;
        ForeColor = Ink;
        var bounds = launchScreen.WorkingArea;
        Location = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        int startupDpi = StartupPanelDpi();
        MinimumSize = new Size(Math.Min(bounds.Width, ScalePixels(620)), Math.Min(bounds.Height, ScalePixels(420)));
        Size = new Size(Math.Min(bounds.Width, ScalePixels(940)), Math.Min(bounds.Height, ScalePixels(794)));
        Location = new Point(bounds.Left + (bounds.Width - Width) / 2, bounds.Top + (bounds.Height - Height) / 2);
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.F2 && e.Modifiers == Keys.None &&
                activePage == ManagementPage.Collection && current != null)
            {
                BeginDetailRename();
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.F && e.Control && activePage == ManagementPage.Collection)
            {
                query.Focus();
                query.SelectAll();
                e.SuppressKeyPress = true;
            }
        };

        var root = new FrostedTable(organizer, false) { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
            Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePixels(174)));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(48)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        BuildCaption(root);
        LocationChanged += delegate { if (!root.Moving) root.Invalidate(true); };
        ClientSizeChanged += delegate {
            root.ColumnStyles[0].Width = ScalePixels(ClientSize.Width < ScalePixels(760) ? 139 : 174);
        };

        var left = new FrostedTable(organizer, true) { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ResizeBegin += delegate { root.Moving = left.Moving = true; };
        ResizeEnd += delegate { root.Moving = left.Moving = false; root.Invalidate(true); };
        left.Margin = Padding.Empty;
        left.Padding = new Padding(ScalePixels(12), 0, ScalePixels(10), ScalePixels(12));
        left.BackColor = Color.Transparent;
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(76)));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(left, 0, 0);
        root.SetRowSpan(left, 2);
        var badge = new ChromeDragPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent,
            Margin = new Padding(ScalePixels(16), 0, 0, ScalePixels(20)), AccessibleName = "多屏桌面整理器" };
        badge.Paint += delegate(object sender, PaintEventArgs args) { DrawBrandMark(badge, args.Graphics); };
        left.Controls.Add(badge, 0, 0);
        navigation = new MaterialFlow { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = false, Margin = Padding.Empty, BackColor = Color.Transparent };
        navigation.SizeChanged += delegate { SizeNavigation(); };
        left.Controls.Add(navigation, 0, 1);
        AddNavigation("首页", ManagementPage.Home);
        AddNavigation("格子管理", ManagementPage.Gallery);
        AddNavigation("布局", ManagementPage.Layouts);
        AddNavigation("外观", ManagementPage.Appearance);
        AddNavigation("设置", ManagementPage.Settings);

        var main = Table(1, 3);
        main.Margin = Padding.Empty;
        main.BackColor = Color.Transparent;
        main.Padding = new Padding(ScalePixels(25), ScalePixels(2), ScalePixels(15), ScalePixels(14));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(64)));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(main, 1, 1);

        var header = Table(1, 2);
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(43)));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        title = EditorialLabel("", Ink, 24);
        title.AutoEllipsis = true;
        var titleHost = new MaterialPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        titleHost.Controls.Add(title);
        title.MouseUp += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && title.ClientRectangle.Contains(e.Location)) BeginDetailRename();
        };
        subtitle = Label("", Muted, 11, false);
        header.Controls.Add(titleHost, 0, 0);
        header.Controls.Add(subtitle, 0, 1);
        main.Controls.Add(header, 0, 0);
        body = new MaterialPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 3), BackColor = Color.Transparent };
        main.Controls.Add(body, 0, 1);
        status = Label("", Muted, 9, false);
        status.AutoEllipsis = true;
        status.AutoSize = true;
        status.Visible = false;
        status.TextChanged += delegate { status.Visible = status.Text.Length > 0; };
        main.Controls.Add(status, 0, 2);

        itemsPage = new MaterialPanel { Dock = DockStyle.Fill };
        var collection = Table(1, 3);
        collection.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        collection.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        collection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        itemsPage.Controls.Add(collection);
        var modes = Table(4, 1);
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        var backToGallery = CollectionButton("返回", "返回格子管理", Mark.Back, delegate { ShowPage(ManagementPage.Gallery); });
        iconMode = CollectionButton("图标", "图标显示模式", Mark.Grid, delegate { SetDisplayMode(false); });
        listMode = CollectionButton("列表", "列表显示模式", Mark.List, delegate { SetDisplayMode(true); });
        ((GlassButton)iconMode).Segment = SegmentSide.Left;
        ((GlassButton)listMode).Segment = SegmentSide.Right;
        iconMode.Margin = listMode.Margin = new Padding(0, 1, 0, 4);
        modes.Controls.Add(backToGallery, 0, 0);
        modes.Controls.Add(iconMode, 2, 0);
        modes.Controls.Add(listMode, 3, 0);
        collection.Controls.Add(modes, 0, 0);
        var search = Table(3, 1);
        search.Margin = Padding.Empty;
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Controls.Add(Label("搜索", Muted, 9, true), 0, 0);
        query = new TextBox { Dock = DockStyle.Fill, AccessibleName = "搜索项目", BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 5, 10, 1) };
        query.TextChanged += delegate { FillItems(); };
        search.Controls.Add(query, 1, 0);
        search.Controls.Add(MakeButton("刷新", false, delegate { RefreshDesktop(); }), 2, 0);
        collection.Controls.Add(search, 0, 1);

        icons = new ImageList { ImageSize = new Size(24, 24), ColorDepth = ColorDepth.Depth32Bit };
        largeIcons = new ImageList { ImageSize = new Size(44, 44), ColorDepth = ColorDepth.Depth32Bit };
        using (var bitmap = SystemIcons.Application.ToBitmap()) CacheIcon(bitmap);
        items = new LaunchListView { Dock = DockStyle.Fill, View = View.LargeIcon, FullRowSelect = true,
            HideSelection = false, ShowItemToolTips = true, SmallImageList = icons, LargeImageList = largeIcons,
            BorderStyle = BorderStyle.None, Margin = Padding.Empty, BackColor = Paper, ForeColor = Ink,
            AccessibleName = "桌面项目" };
        items.Columns.Add("项目");
        items.Columns.Add("位置");
        items.SizeChanged += delegate { ResizeColumns(); };
        items.SelectedIndexChanged += delegate { UpdateActions(); };
        ConnectCollectionActivation();
        AttachCollectionMenu();
        empty = Label("", Muted, 11, false);
        empty.BackColor = Paper;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        var listFrame = new SurfaceCard(Paper, Border) { Name = "collectionFrame", Dock = DockStyle.Fill, Padding = new Padding(8),
            Margin = new Padding(0, 3, 0, 0) };
        itemSurface = new MaterialPanel { Dock = DockStyle.Fill, BackColor = Paper, Margin = Padding.Empty };
        itemSurface.Controls.Add(items);
        itemSurface.Controls.Add(empty);
        listFrame.Controls.Add(itemSurface);
        itemSurface.SizeChanged += delegate { LayoutCollection(); };
        collection.Controls.Add(listFrame, 0, 2);

        body.Controls.Add(itemsPage);

        preferences = new MaterialPanel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
        var settingsCard = new SurfaceCard(Paper, Border) { Dock = DockStyle.Top,
            Margin = Padding.Empty, Padding = new Padding(20, 10, 20, 18) };
        var choices = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, BackColor = Paper };
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        startup = AddOption(choices, "登录后自动启动", start.HasValue ? "登录 Windows 后在任务栏通知区域运行。" :
            "Windows 当前无法读取开机启动状态。", start.GetValueOrDefault());
        startup.Enabled = start.HasValue;
        adaptive = AddOption(choices, "自适应布局", "切换显示器时恢复对应布局。", adapt);
        autoSave = AddOption(choices, "自动保存当前布局",
            "开启后会记住格子的位置和大小。如果正在使用已保存的布局，也会更新该布局。关闭后，恢复布局或重启时会回到上次保存的状态。",
            organizer.AutoSaveLayout);
        hide = AddOption(choices, "隐藏已收纳的桌面图标", "与自适应布局同时开启时，剩余桌面图标会靠左排列。", hideGrouped);
        var save = MakeButton("保存设置", true, delegate {
            bool? selected = startup.Enabled ? (bool?)startup.Checked : null;
            if (!organizer.ApplySettings(selected, adaptive.Checked, hide.Checked, this, autoSave.Checked)) return;
            start = selected;
            adapt = adaptive.Checked;
            hideGrouped = hide.Checked;
            status.Text = "设置已保存";
        });
        save.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        showPendingSettings = delegate {
            status.Text = (start.HasValue && start != startup.Checked) || adapt != adaptive.Checked ||
                hideGrouped != hide.Checked || organizer.AutoSaveLayout != autoSave.Checked ? "有未保存的设置" : "";
        };
        foreach (var option in new[] { startup, adaptive, autoSave, hide })
            option.CheckedChanged += delegate { showPendingSettings(); };
        choices.Controls.Add(save);
        // The scrollbar changes the wrapping width. Size the card to the rows actually laid out at that width.
        Action fitSettingsCard = delegate { settingsCard.Height = choices.Height + settingsCard.Padding.Vertical; };
        choices.SizeChanged += delegate { fitSettingsCard(); };
        settingsCard.PaddingChanged += delegate { fitSettingsCard(); };
        settingsCard.Controls.Add(choices);
        fitSettingsCard();
        preferences.Controls.Add(settingsCard);
        body.Controls.Add(preferences);
        overview = BuildOverview();
        design = BuildGallery();
        layoutPage = BuildLayoutPage();
        BuildAppearancePage();
        body.Controls.AddRange(new Control[] { overview, design, layoutPage });
        CaptureDpiMetrics(this, dpiMetrics, 96);
        var initialSize = new Size(Math.Min(bounds.Width, (int)Math.Round(940 * startupDpi / 96.0)),
            Math.Min(bounds.Height, (int)Math.Round(794 * startupDpi / 96.0)));
        ApplyPanelDpi(startupDpi, new Rectangle(bounds.Left + (bounds.Width - initialSize.Width) / 2,
            bounds.Top + (bounds.Height - initialSize.Height) / 2, initialSize.Width, initialSize.Height), bounds);

        Shown += delegate { RefreshDesktop(false); };
        Activated += delegate {
            if ((activePage != ManagementPage.Collection || current == null) && lastInventoryRead != default(DateTime) &&
                DateTime.UtcNow - lastInventoryRead > TimeSpan.FromSeconds(1)) RefreshDesktop(false);
        };
        ShowPage(ManagementPage.Home);
    }

    internal void RefreshDesktop(bool explicitRequest = true)
    {
        if (Disposing || IsDisposed || !IsHandleCreated) return;
        if (readingInventory)
        {
            refreshAgain |= explicitRequest;
            return;
        }
        readingInventory = true;
        inventoryReader.Request(InventoryReadCompleted);
    }

    private void InventoryReadCompleted(DesktopView.DesktopItem[] result)
    {
        if (Disposing || IsDisposed) return;
        readingInventory = false;
        if (refreshAgain)
        {
            refreshAgain = false;
            RefreshDesktop(false);
            return;
        }
        var previous = inventory;
        inventory = result;
        lastInventoryRead = DateTime.UtcNow;
        if (activePage == ManagementPage.Layouts || activePage == ManagementPage.Appearance ||
            activePage == ManagementPage.Settings || (activePage == ManagementPage.Collection && current != null)) return;
        if (previous != null && inventory != null && previous.Length == inventory.Length &&
            previous.Zip(inventory, (first, next) => string.Equals(first.Path, next.Path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(first.Name, next.Name, StringComparison.Ordinal)).All(same => same)) return;
        SyncGroups();
    }

    internal void SyncGroups()
    {
        if (current != null && !groups.Contains(current)) current = null;
        unassigned = organizer.UnassignedItems(inventory);
        switch (activePage)
        {
            case ManagementPage.Home: FillOverview(); break;
            case ManagementPage.Gallery: FillGallery(); break;
            case ManagementPage.Collection: FillItems(); break;
            case ManagementPage.Layouts: FillLayouts(); break;
        }
    }

    private void AddNavigation(string name, ManagementPage destination)
    {
        var button = (GlassButton)MakeButton(name, false, delegate { ShowPage(destination); });
        button.Navigation = true;
        button.Glyph = destination == ManagementPage.Home ? Mark.Home : destination == ManagementPage.Gallery ?
            Mark.Grid : destination == ManagementPage.Layouts ? Mark.Layout :
            destination == ManagementPage.Appearance ? Mark.Palette : Mark.Gear;
        button.Font = PanelFont(11);
        button.Tag = destination;
        button.AutoSize = false;
        button.AutoEllipsis = true;
        button.AccessibleName = name;
        button.UseMnemonic = false;
        button.Width = Math.Max(1, navigation.ClientSize.Width);
        button.Height = ScalePixels(44);
        button.TextAlign = ContentAlignment.MiddleLeft;
        button.Padding = new Padding(ScalePixels(32), 0, 0, 0);
        button.Margin = new Padding(0, 0, 0, ScalePixels(5));
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = SelectedPaper;
        navigation.Controls.Add(button);
    }

    private void ShowPage(ManagementPage destination)
    {
        if (destination != activePage)
        {
            if (activePage == ManagementPage.Gallery) galleryCards.ClearHover();
            if (activePage == ManagementPage.Collection) ((LaunchListView)items).ClearHover();
        }
        activePage = destination;
        title.Cursor = destination == ManagementPage.Collection && current != null ? Cursors.IBeam : Cursors.Default;
        title.AccessibleDescription = destination == ManagementPage.Collection && current != null ? "单击修改格子名称" : null;
        status.Text = "";
        body.SuspendLayout();
        try
        {
            overview.Visible = destination == ManagementPage.Home;
            design.Visible = destination == ManagementPage.Gallery;
            itemsPage.Visible = destination == ManagementPage.Collection;
            layoutPage.Visible = destination == ManagementPage.Layouts;
            appearancePage.Visible = destination == ManagementPage.Appearance;
            preferences.Visible = destination == ManagementPage.Settings;
        }
        finally { body.ResumeLayout(true); }
        var selection = destination == ManagementPage.Collection ? ManagementPage.Gallery : destination;
        foreach (Button button in navigation.Controls)
        {
            bool selected = (ManagementPage)button.Tag == selection;
            Color surface = selected ? Accent : Color.Transparent;
            if (((GlassButton)button).Surface == surface) continue;
            button.ForeColor = selected ? Color.White : RailText;
            ((GlassButton)button).Surface = surface;
            button.Invalidate();
            button.FlatAppearance.MouseOverBackColor = selected ? Color.FromArgb(56, 82, 114) : SelectedPaper;
        }
        switch (destination)
        {
            case ManagementPage.Home:
                title.Text = "桌面概览";
                subtitle.Text = "";
                break;
            case ManagementPage.Gallery:
                title.Text = "格子管理";
                subtitle.Text = groups.Count + " 个格子 · " + groups.Sum(group => group.Paths.Count) + " 个项目";
                break;
            case ManagementPage.Layouts:
                title.Text = "布局";
                subtitle.Text = "保存当前桌面布局，或恢复已保存的布局。";
                break;
            case ManagementPage.Settings:
                title.Text = "设置";
                subtitle.Text = "管理开机启动、显示器布局和桌面图标。";
                showPendingSettings();
                break;
            case ManagementPage.Appearance:
                title.Text = "外观";
                subtitle.Text = "设置桌面格子的默认材质与颜色。";
                LoadAppearanceValues();
                break;
        }
        SyncGroups();
    }

    private int ScalePixels(int pixels)
    {
        return (int)Math.Round(pixels * scaleDpi / 96f);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x83 && message.LParam != IntPtr.Zero) // WM_NCCALCSIZE
        {
            CalculateClientFrame(ref message);
            return;
        }
        if (message.Msg == 0x46) PreventStaleResizePixels(message.LParam);
        if (message.Msg == 0x84)
        {
            base.WndProc(ref message);
            if (message.Result.ToInt32() == 1 && InCaption(message.LParam))
                message.Result = new IntPtr(CaptionHitAt(message.LParam));
            return;
        }
        if (message.Msg != 0x02E0)
        {
            base.WndProc(ref message);
            return;
        }
        int dpi = (int)(message.WParam.ToInt64() & 0xffff);
        if (dpi <= 0 || dpiMetrics == null || dpiMetrics.Updates.Count == 0)
        {
            base.WndProc(ref message);
            return;
        }
        if (dpi == scaleDpi) { message.Result = IntPtr.Zero; return; }
        var proposed = SuggestedBounds(this, message.LParam);
        ApplyPanelDpi(dpi, proposed, Screen.FromRectangle(proposed).WorkingArea);
        message.Result = IntPtr.Zero;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct DpiRectangle { public int Left, Top, Right, Bottom; }

    private void SizeNavigation()
    {
        int width = Math.Max(0, navigation.ClientSize.Width);
        foreach (Control control in navigation.Controls) control.Width = width;
    }

    private void ResizeColumns()
    {
        if (items == null || items.Disposing || items.IsDisposed || items.View != View.Details ||
            items.Columns.Count < 2) return;
        int available = Math.Max(10, items.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
        items.Columns[0].Width = available * 44 / 100;
        items.Columns[1].Width = available - items.Columns[0].Width;
    }

    private void ShowCollection(Group group)
    {
        current = group;
        query.Clear();
        ShowPage(ManagementPage.Collection);
    }

    private void SetDisplayMode(bool list)
    {
        if (current == null) unassignedList = list;
        else if (!organizer.SetListDisplay(current, list)) return;
        FillItems();
    }

    private void ConnectCollectionActivation()
    {
        ((LaunchListView)items).SingleClick = delegate(ListViewItem row) {
            if (current != null && row.Tag is string) openItem((string)row.Tag);
        };
        items.ItemActivate += delegate {
            // ListView also emits this on a double click. Managed rows already launched on the first click.
            if (current == null)
            {
                var paths = SelectedPaths();
                if (paths.Length == 1) openItem(paths[0]);
            }
        };
        items.KeyUp += delegate(object sender, KeyEventArgs e) {
            if (current != null && e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
            {
                var paths = SelectedPaths();
                if (paths.Length == 1) openItem(paths[0]);
            }
        };
    }

    private sealed partial class LaunchListView : ListView
    {
        internal Action<ListViewItem> SingleClick;
        private bool trackingClick;
        private ListViewItem pendingOpen;
        private readonly ListMenuChord menuChord = new ListMenuChord();
        public LaunchListView()
        {
            DoubleBuffered = true;
            hoverFade = new ItemHover(InvalidateHover);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct ActivateNotification
        {
            public IntPtr Window, Id;
            public int Code, Item, SubItem, NewState, OldState, Changed;
            public Point Point;
            public IntPtr Parameter;
            public uint Keys;
        }

        private void CancelClick()
        {
            trackingClick = false;
            pendingOpen = null;
            menuChord.Cancel();
        }

        protected override void OnItemDrag(ItemDragEventArgs e) { CancelClick(); ClearHover(); base.OnItemDrag(e); }
        protected override void OnLostFocus(EventArgs e) { CancelClick(); base.OnLostFocus(e); RefreshHover(); }
        protected override void WndProc(ref Message m)
        {
            const int leftDown = 0x201, leftDouble = 0x203, wheel = 0x20A, reflectedNotify = 0x204E;
            Point anchor;
            if (menuChord.TryGetMenu(ref m, ClientRectangle, out anchor) && ContextMenuStrip != null)
            {
                CancelClick();
                ShowCollectionMenuAt(anchor);
                return;
            }
            if (m.Msg == 0x204 || m.Msg == 0x206 || m.Msg == 0x001f || m.Msg == wheel)
                CancelClick();
            if ((m.Msg == 0x202 && (m.WParam.ToInt64() & 2) != 0) ||
                (m.Msg == 0x205 && (m.WParam.ToInt64() & 1) != 0)) pendingOpen = null;
            if (m.Msg == 0x007B && ContextMenuStrip != null)
            {
                CancelClick();
                ShowCollectionMenu(m.LParam);
                return;
            }
            if (m.Msg == reflectedNotify && m.LParam != IntPtr.Zero &&
                System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, IntPtr.Size * 2) == -12)
            {
                PaintHoverNotification(ref m);
                return;
            }
            if (m.Msg == leftDown) trackingClick = ((int)m.WParam & (2 | 4 | 8)) == 0 && ModifierKeys == Keys.None;
            else if (m.Msg == leftDouble) trackingClick = false;
            // The native list has a modal mouse-tracking loop. NM_CLICK reports the actual
            // release hit even when WinForms synthesizes MouseUp from the current cursor.
            if (m.Msg == reflectedNotify && m.LParam != IntPtr.Zero && trackingClick &&
                System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, IntPtr.Size * 2) == -2)
            {
                var click = (ActivateNotification)System.Runtime.InteropServices.Marshal.PtrToStructure(
                    m.LParam, typeof(ActivateNotification));
                trackingClick = false;
                base.WndProc(ref m);
                if (click.Item >= 0 && click.Item < Items.Count && click.Keys == 0 && ModifierKeys == Keys.None &&
                    SingleClick != null && (MouseButtons & MouseButtons.Right) == 0)
                {
                    // NM_CLICK can precede the queued button releases. Give a chord
                    // one message turn to cancel launch, without a double-click delay.
                    var row = pendingOpen = Items[click.Item];
                    BeginInvoke(new Action(delegate {
                        if (pendingOpen != row) return;
                        pendingOpen = null;
                        if (!IsDisposed && Visible && row.ListView == this && row.Selected) SingleClick(row);
                    }));
                }
                return;
            }
            base.WndProc(ref m);
            // Re-hit the stationary pointer after native scrolling, including keyboard navigation.
            if (m.Msg == wheel || m.Msg == 0x115 || m.Msg == 0x114 || m.Msg == 0x100 ||
                m.Msg == 0x1013 || m.Msg == 0x1014 || m.Msg == 0x1035) RefreshHover();
        }
    }

    private void FillItems()
    {
        if (activePage != ManagementPage.Collection) return;
        title.Text = current == null ? "未分类" : current.Name;
        int count = current == null ? unassigned.Length : current.Paths.Count;
        subtitle.Text = current == null
            ? inventory == null && count == 0 ? (readingInventory ? "正在读取桌面项目…" : "暂时无法读取桌面，点击「刷新」重试。") : count + " 个项目尚未收纳"
            : count + " 个项目";
        var oldSelection = new HashSet<string>(SelectedPaths(), StringComparer.OrdinalIgnoreCase);
        bool useList = current == null ? unassignedList : current.ListDisplay;
        items.View = useList ? View.Details : View.LargeIcon;
        SetModeButtonState(iconMode, !useList);
        SetModeButtonState(listMode, useList);
        string filter = query.Text.Trim();
        var entries = current == null ? unassigned.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            : current.Paths.Select(path => new DesktopView.DesktopItem { Path = path, Name = Organizer.ItemName(path) });
        items.BeginUpdate();
        try
        {
            pendingRows.Clear();
            items.Items.Clear();
            foreach (var entry in entries)
            {
                string name = entry.Name ?? (entry.Path == null ? "桌面系统图标" : Organizer.ItemName(entry.Path));
                string location = entry.Path == null ? "Windows 系统图标" : Path.GetDirectoryName(entry.Path) ?? entry.Path;
                if (name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                    location.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                var row = new ListViewItem(new[] { name, location }, GetCatalogIcon(entry.Path, null)) {
                    Tag = entry.Path, ToolTipText = entry.Path ?? "系统图标保留在桌面"
                };
                items.Items.Add(row);
                if (entry.Path != null && waitingIcons.ContainsKey(entry.Path)) pendingRows[entry.Path] = row;
                if (entry.Path != null && oldSelection.Contains(entry.Path)) row.Selected = true;
            }
        }
        finally { items.EndUpdate(); }
        empty.Text = count > 0 ? "没有匹配的项目" : current != null ? "格子里还没有项目" :
            inventory == null ? (readingInventory ? "正在读取桌面项目…" : "当前无法读取桌面项目") : "桌面项目已收纳完毕";
        empty.Visible = items.Items.Count == 0;
        if (empty.Visible) empty.BringToFront();
        LayoutCollection();
        ResizeColumns();
        ((LaunchListView)items).RefreshHover();
        UpdateActions();
    }

    private static void SetModeButtonState(Button button, bool selected)
    {
        ((GlassButton)button).Surface = selected ? Accent : Paper;
        button.ForeColor = selected ? Color.White : Ink;
        button.AccessibleDescription = selected ? "当前显示方式" : "切换显示方式";
        button.Invalidate();
        button.FlatAppearance.BorderColor = selected ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = selected ? Color.FromArgb(56, 82, 114) : SelectedPaper;
    }

    private static Button CollectionButton(string text, string name, Mark glyph, Action click)
    {
        var button = (GlassButton)MakeButton(text, false, click);
        button.Glyph = glyph;
        button.AccessibleName = name;
        button.AutoSize = false;
        button.Dock = DockStyle.Fill;
        button.Margin = new Padding(0, 1, 3, 4);
        return button;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendListMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private void LayoutCollection()
    {
        if (itemSurface == null) return;
        if (items.View != View.LargeIcon || items.Items.Count == 0)
        {
            itemSurface.Padding = Padding.Empty;
            return;
        }
        if (!items.IsHandleCreated) return;
        var area = itemSurface.ClientSize;
        if (area.Width < 2 || area.Height < 2) return;

        int side = ScalePixels(area.Width >= ScalePixels(480) ? 20 : 12);
        int labelAndIcon = largeIcons.ImageSize.Height + 2 * items.Font.Height + ScalePixels(4);
        int minPitch = Math.Max(ScalePixels(72), labelAndIcon + ScalePixels(4));
        int edge = Math.Min(ScalePixels(20), Math.Max(0, (area.Height - minPitch) / 4));
        int width = Math.Max(1, area.Width - 2 * side - ScalePixels(4));
        int height = Math.Max(1, area.Height - 2 * edge - ScalePixels(4));
        int columns = Math.Max(1, width / ScalePixels(104));
        int rows = 1 + (items.Items.Count - 1) / columns;
        if (rows > height / minPitch)
        {
            width = Math.Max(1, width - SystemInformation.VerticalScrollBarWidth);
            columns = Math.Max(1, width / ScalePixels(104));
            rows = 1 + (items.Items.Count - 1) / columns;
        }
        int cellWidth = width / columns;
        int cellHeight = Math.Max(minPitch, Math.Min(ScalePixels(92), height / rows));
        int top = edge, bottom = edge;
        if (rows >= 2 && rows <= height / cellHeight && string.IsNullOrWhiteSpace(query.Text))
        {
            // The native row includes space below its caption. Balance the visible icons and labels.
            int captionBottom = largeIcons.ImageSize.Height + items.Font.Height + ScalePixels(4);
            int trailing = Math.Min(edge, Math.Max(0, (cellHeight - captionBottom) / 2));
            top += (height - rows * cellHeight) / 2 + trailing;
            bottom -= trailing;
        }
        itemSurface.Padding = new Padding(side, top, side, bottom);
        const int setIconSpacing = 0x1035;
        SendListMessage(items.Handle, setIconSpacing, IntPtr.Zero, new IntPtr((cellHeight << 16) | cellWidth));
    }

    private int GetCatalogIcon(string path, GalleryEntry entry)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        if (path.StartsWith(@"\")) return 0;
        CatalogIcon cached;
        if (imageKeys.TryGetValue(path, out cached) && cached.RequestedPixels >= catalogPixels) return cached.Index;
        List<GalleryEntry> controls;
        if (!waitingIcons.TryGetValue(path, out controls))
        {
            controls = new List<GalleryEntry>();
            waitingIcons.Add(path, controls);
            catalogRequests.Add(path);
            if (catalogWorker == null)
            {
                catalogWorker = new Thread(LoadCatalogIcons) { IsBackground = true };
                catalogWorker.SetApartmentState(ApartmentState.STA);
                catalogWorker.Start();
            }
        }
        if (entry != null && !controls.Contains(entry)) controls.Add(entry);
        return cached == null ? 0 : cached.Index;
    }

    private void LoadCatalogIcons()
    {
        try
        {
            foreach (string path in catalogRequests.GetConsumingEnumerable())
            {
                if (catalogClosing) continue;
                int pixels = catalogPixels;
                byte[] bytes = null;
                try
                {
                    using (var bitmap = ShellIcons.ReadBitmap(path, pixels))
                    using (var stream = new MemoryStream())
                    {
                        if (bitmap != null)
                        {
                            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                            bytes = stream.ToArray();
                        }
                    }
                }
                catch (IOException) { }
                catch (System.Runtime.InteropServices.ExternalException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (OutOfMemoryException) { } // GDI+ reports this for some invalid images.
                if (catalogClosing) continue;
                string requestedPath = path;
                try { BeginInvoke(new Action(delegate {
                    if (catalogClosing) return;
                    if (pixels < catalogPixels) catalogRequests.Add(requestedPath);
                    else CompleteCatalogIcon(requestedPath, bytes);
                })); }
                catch (InvalidOperationException) { /* The panel closed during extraction. */ }
            }
        }
        finally { catalogRequests.Dispose(); }
    }

    private void CompleteCatalogIcon(string path, byte[] bytes)
    {
        if (catalogClosing) return;
        List<GalleryEntry> waiting;
        if (!waitingIcons.TryGetValue(path, out waiting)) return;
        waitingIcons.Remove(path);

        CatalogIcon cached;
        if (!imageKeys.TryGetValue(path, out cached))
        {
            cached = new CatalogIcon();
            imageKeys.Add(path, cached);
        }
        cached.RequestedPixels = catalogPixels;
        if (bytes != null)
            using (var stream = new MemoryStream(bytes))
            using (var bitmap = new Bitmap(stream))
                if (cached.Index == 0)
                {
                    CacheIcon(bitmap);
                    cached.Index = catalogImages.Count - 1;
                }
                else
                {
                    int slot = cached.Index;
                    ReplaceListIcon(icons, slot, bitmap);
                    ReplaceListIcon(largeIcons, slot, bitmap);
                    var owned = new Bitmap(bitmap);
                    catalogImages[slot].Dispose();
                    catalogImages[slot] = owned;
                }
        foreach (var entry in waiting)
        {
            entry.Icon = cached.Index;
            galleryCards.ChangedIcon(entry);
        }
        ListViewItem row;
        if (pendingRows.TryGetValue(path, out row))
        {
            pendingRows.Remove(path);
            if (row.ImageIndex != cached.Index) row.ImageIndex = cached.Index;
            else if (bytes != null && row.ListView == items) items.RedrawItems(row.Index, row.Index, true);
        }
    }

    private void CacheIcon(Bitmap bitmap)
    {
        var owned = new Bitmap(bitmap);
        catalogImages.Add(owned);
        icons.Images.Add(owned);
        largeIcons.Images.Add(owned);
    }

    private static void ReplaceListIcon(ImageList list, int slot, Bitmap source)
    {
        // Unlike Images.Add, the .NET Framework indexer crops a larger source to the native slot.
        if (source.Size == list.ImageSize) { list.Images[slot] = source; return; }
        using (var scaled = ShellIcons.ScaleBitmap(source, list.ImageSize.Width))
            list.Images[slot] = scaled;
    }

    private string[] SelectedPaths()
    {
        return items.SelectedItems.Cast<ListViewItem>().Select(item => item.Tag as string)
            .Where(path => path != null).ToArray();
    }

    private void UpdateActions()
    {
        int selected = SelectedPaths().Length;
        bool isGroup = current != null;
        status.Text = selected > 0 ? "已选 " + selected + " 项" :
            items.SelectedItems.Count > 0 ? "系统图标由 Windows 管理" :
            items.Items.Count > 0 ? (isGroup ? "单击打开" : "双击打开") + " · Ctrl 或 Shift 多选 · 右键整理" : "";
    }

    private void ApplyMove(Group target)
    {
        var selected = SelectedPaths();
        if (selected.Length == 0) return;
        if (!organizer.ChangeMembership(current, target, selected, this))
        {
            RefreshDesktop();
            return;
        }
        string message = target == null ? "已移出 " + selected.Length + " 项" :
            "已将 " + selected.Length + " 项移入「" + target.Name + "」";
        SyncGroups();
        status.Text = message;
    }

    private static TableLayoutPanel Table(int columns, int rows)
    {
        var table = new MaterialTable { Dock = DockStyle.Fill, BackColor = Color.Transparent, ColumnCount = columns, RowCount = rows,
            Margin = Padding.Empty };
        if (columns == 1) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return table;
    }

    private Label Label(string text, Color color, float size, bool bold)
    {
        return new MaterialLabel { Dock = DockStyle.Fill, Text = text, ForeColor = color, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent, Font = PanelFont(size,
                bold ? FontStyle.Bold : FontStyle.Regular) };
    }

    private Label EditorialLabel(string text, Color color, float size)
    {
        return new MaterialLabel { Dock = DockStyle.Fill, Text = text, ForeColor = color, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent, Font = PanelFont(size, FontStyle.Bold) };
    }

    private sealed class FrostedTable : TableLayoutPanel
    {
        private readonly Organizer organizer;
        private readonly bool rail;
        private Bitmap backdrop;
        private Rectangle paintedBounds;
        private int paintedRevision;
        private bool paintingBackdrop;
        public bool Moving;

        public FrostedTable(Organizer organizer, bool rail)
        {
            this.organizer = organizer;
            this.rail = rail;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84)
            {
                var window = FindForm() as SettingsWindow;
                if (window != null && window.InCaption(message.LParam))
                { message.Result = new IntPtr(-1); return; }
            }
            base.WndProc(ref message);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            DrawSample(e.Graphics, e.ClipRectangle, Point.Empty);
        }

        internal void DrawSample(Graphics target, Rectangle clip, Point offset)
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
            if (paintingBackdrop)
            {
                using (var brush = new SolidBrush(rail ? Rail : Canvas)) target.FillRectangle(brush, clip);
                return;
            }
            var bounds = RectangleToScreen(ClientRectangle);
            int revision = organizer.FrostRevision;
            if (backdrop == null || bounds.Size != paintedBounds.Size || (!Moving && bounds != paintedBounds) || revision != paintedRevision)
            {
                // Windows can dispatch another paint or close the window while the wallpaper provider is active.
                // Publish only the finished bitmap so nested paints cannot resize or dispose its drawing surface.
                var next = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                paintingBackdrop = true;
                try
                {
                    using (var painter = Graphics.FromImage(next))
                    {
                        organizer.PaintManagementFrost(painter, bounds, rail ? Rail : Canvas, rail);
                        PaintMist(painter, bounds.Size, rail);
                    }
                    if (IsDisposed || Disposing) return;
                    if (backdrop != null) backdrop.Dispose();
                    backdrop = next;
                    next = null;
                    paintedBounds = bounds;
                    paintedRevision = revision;
                }
                finally
                {
                    paintingBackdrop = false;
                    if (next != null) next.Dispose();
                }
            }
            var source = clip;
            source.Offset(offset);
            if (clip.Width > 0 && clip.Height > 0) target.DrawImage(backdrop, clip, source, GraphicsUnit.Pixel);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && backdrop != null)
            {
                backdrop.Dispose();
                backdrop = null;
            }
            base.Dispose(disposing);
        }
    }

    private static Button MakeButton(string text, bool primary, Action click)
    {
        var button = new GlassButton { Text = text, AutoSize = true,
            ForeColor = primary ? Color.White : Ink, Surface = primary ? Accent : Paper,
            Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 0, 7, 3), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(56, 82, 114) : SelectedPaper;
        button.Click += delegate { click(); };
        return button;
    }

    private CheckBox AddOption(TableLayoutPanel panel, string text, string hint, bool value)
    {
        var input = new CheckBox { Text = text, Checked = value, AutoSize = true, AccessibleDescription = hint,
            Margin = new Padding(0, 9, 0, 3) };
        var description = Label(hint, Muted, 9, false);
        description.AutoSize = true;
        description.Margin = new Padding(20, 0, 0, 16);
        panel.Controls.Add(input);
        panel.Controls.Add(description);
        return input;
    }

    internal void VerifyInteractions(string samplePath)
    {
        if (!Visible || !IsHandleCreated || groups.Count < 2)
            throw new InvalidOperationException("管理面板创建失败。");
        if (activePage != ManagementPage.Home || !overview.Visible || title.Text != "桌面概览" ||
            groupTotal.Text != groups.Count.ToString() || usageTotal.Text != organizer.UsageDays.ToString() ||
            itemTotal.Text != groups.SelectMany(group => group.Paths).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString())
            throw new InvalidOperationException("首页和整理统计显示失败。");
        if (!navigation.Controls.Cast<Button>().Select(button => button.Text)
            .SequenceEqual(new[] { "首页", "格子管理", "布局", "外观", "设置" }))
            throw new InvalidOperationException("固定管理导航显示失败。");
        var homeBounds = overview.RectangleToScreen(overview.ClientRectangle);
        foreach (var metric in new[] { groupTotal, itemTotal, usageTotal, progressValue })
        {
            var bounds = metric.RectangleToScreen(metric.ClientRectangle);
            if (bounds.Left < homeBounds.Left || bounds.Right > homeBounds.Right)
                throw new InvalidOperationException("首页统计超出可见宽度。");
        }
        ClickNavigation(ManagementPage.Gallery);
        galleryJump.PerformClick();
        jumpMenu.Items[jumpMenu.Items.Count - 1].PerformClick();
        if (!design.Visible || overview.Visible || galleryCards.Sections.Count != groups.Count)
            throw new InvalidOperationException("格子管理页未显示所有格子。");
        foreach (var section in galleryCards.Sections)
            if (!section.ItemNames.SequenceEqual(section.Group.Paths.Select(Organizer.ItemName)))
                throw new InvalidOperationException("格子管理页截掉了项目，或项目顺序不一致。");
        unassignedEntry.PerformClick();
        if (items.Items.Count != 2 || !items.Visible) throw new InvalidOperationException("未分类项目读取失败。");
        query.Text = "桌面测试";
        if (items.Items.Count != 1) throw new InvalidOperationException("未分类搜索失败。");
        items.Items[0].Selected = true;
        items.ContextMenuStrip.Show(items, Point.Empty);
        var moveTo = (ToolStripMenuItem)items.ContextMenuStrip.Items[0];
        if (!items.ContextMenuStrip.Visible || !moveTo.Enabled) throw new InvalidOperationException("未分类项目无法选择目标。");
        moveTo.DropDownItems.Cast<ToolStripItem>().Single(action => action.Tag == groups[0]).PerformClick();
        items.ContextMenuStrip.Close();
        if (items.Items.Count != 0 || !groups[0].Paths.Contains(samplePath))
            throw new InvalidOperationException("未分类项目未移入格子。");
        ClickNavigation(ManagementPage.Gallery);
        var catalog = galleryCards.AccessibilityObject;
        Enumerable.Range(0, catalog.GetChildCount()).Select(catalog.GetChild)
            .Single(node => node.Name == Organizer.ItemName(samplePath)).DoDefaultAction();
        OpenGalleryGroup(groups[0]);
        if (items.View != View.LargeIcon || current != groups[0]) throw new InvalidOperationException("格子未以图标模式打开。");
        listMode.PerformClick();
        if (items.View != View.Details || !groups[0].ListDisplay)
            throw new InvalidOperationException("格子列表模式未应用。");
        OpenGalleryGroup(groups[0]);
        if (items.View != View.Details)
            throw new InvalidOperationException("重新打开格子时没有保留列表模式。");
        iconMode.PerformClick();
        if (items.View != View.LargeIcon || groups[0].ListDisplay)
            throw new InvalidOperationException("格子图标模式未恢复。");
        items.Items[0].Selected = true;
        ApplyMove(groups[1]);
        if (groups[0].Paths.Contains(samplePath) || !groups[1].Paths.Contains(samplePath))
            throw new InvalidOperationException("项目未在格子之间移动。");
        OpenGalleryGroup(groups[1]);
        items.Items.Cast<ListViewItem>().Single(item => samplePath.Equals(item.Tag)).Selected = true;
        items.ContextMenuStrip.Show(items, Point.Empty);
        items.ContextMenuStrip.Items[1].PerformClick();
        items.ContextMenuStrip.Close();
        ShowCollection(null);
        if (groups[1].Paths.Contains(samplePath) || items.Items.Count != 2 || !File.Exists(samplePath))
            throw new InvalidOperationException("移出格子时项目引用或原文件状态错误。");
        var testGroup = groups[0];
        var originalPaths = testGroup.Paths.ToList();
        try
        {
            for (int i = 0; i < 9; i++)
                testGroup.Paths.Add(Path.Combine(Path.GetDirectoryName(samplePath), "完整项目名称-" + i + ".lnk"));
            ClickNavigation(ManagementPage.Gallery);
            var section = galleryCards.Sections.Single(card => card.Group == testGroup);
            if (!section.ItemNames.SequenceEqual(testGroup.Paths.Select(Organizer.ItemName)))
                throw new InvalidOperationException("完整格子清单没有呈现超过四个项目。");
            OpenGalleryGroup(testGroup);
            if (items.View != View.LargeIcon || (itemSurface.Height >= ScalePixels(180) &&
                (itemSurface.Padding.Top < ScalePixels(12) || itemSurface.Padding.Left < ScalePixels(12))))
                throw new InvalidOperationException("图标视图没有为应用留出边距。");
            query.Text = "完整项目名称-0";
            if (items.Items.Count != 1 || itemSurface.Padding.Top > ScalePixels(20))
                throw new InvalidOperationException("单项搜索结果没有靠近搜索框。");
            listMode.PerformClick();
            if (itemSurface.Padding != Padding.Empty)
                throw new InvalidOperationException("切换列表后仍然沿用了图标区的边距。");
            iconMode.PerformClick();
            query.Clear();
        }
        finally { testGroup.Paths = originalPaths; }
        ClickNavigation(ManagementPage.Layouts);
        if (!layoutPage.Visible || itemsPage.Visible || savedLayouts.Items.Count == 0 ||
            !savedLayouts.Items.Cast<LayoutChoice>().Select(row => row.Layout.Name)
                .SequenceEqual(organizer.SavedLayouts.Select(entry => entry.Name)))
            throw new InvalidOperationException("布局页未显示全部已命名的布局。");
        string restore = savedLayouts.Items[0].ToString();
        savedLayouts.SelectedIndex = 0;
        if (!restoreLayout.Enabled) throw new InvalidOperationException("已选布局无法恢复。");
        restoreLayout.PerformClick();
        if (savedLayouts.SelectedIndex < 0 || savedLayouts.SelectedItem.ToString() != restore)
            throw new InvalidOperationException("恢复已保存布局后丢失当前选择。");
        ClickNavigation(ManagementPage.Appearance);
        if (!appearancePage.Visible || title.Text != "外观") throw new InvalidOperationException("外观页显示失败。");
        var originalAppearance = organizer.Appearance;
        blurInput.Value = (originalAppearance.Blur + 37) % 101;
        transparencyInput.Value = (originalAppearance.Transparency + 19) % 101;
        var groupBefore = groups[0].AccentColor;
        if (!applyAppearance.Enabled || organizer.Appearance.Blur != originalAppearance.Blur)
            throw new InvalidOperationException("外观预览提前改动了桌面。");
        applyAppearance.PerformClick();
        if (organizer.Appearance.Blur != blurInput.Value || organizer.Appearance.Transparency != transparencyInput.Value ||
            groups[0].AccentColor != groupBefore || applyAppearance.Enabled)
            throw new InvalidOperationException("全局外观没有正确应用。");
        blurInput.Value = originalAppearance.Blur;
        revertAppearance.PerformClick();
        if (blurInput.Value != organizer.Appearance.Blur) throw new InvalidOperationException("撤销外观草稿失败。");
        ClickNavigation(ManagementPage.Settings);
        if (!preferences.Visible || itemsPage.Visible || !startup.Checked || !adaptive.Checked || !hide.Checked)
            throw new InvalidOperationException("设置页显示失败。");
        ClickNavigation(ManagementPage.Home);
        if (!overview.Visible || preferences.Visible) throw new InvalidOperationException("返回首页失败。");
    }

    private void ClickNavigation(ManagementPage destination)
    {
        navigation.Controls.OfType<Button>().Single(button => (ManagementPage)button.Tag == destination).PerformClick();
    }

    private void OpenGalleryGroup(Group group)
    {
        ClickNavigation(ManagementPage.Gallery);
        var card = galleryCards.Sections.Single(item => item.Group == group);
        galleryCards.ActivateEntry(card.Manage);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && inventoryReader != null) inventoryReader.Forget(InventoryReadCompleted);
        if (disposing && !catalogClosing)
        {
            catalogClosing = true;
            if (catalogWorker == null) catalogRequests.Dispose();
            else catalogRequests.CompleteAdding();
            waitingIcons.Clear();
        }
        if (disposing && icons != null) icons.Dispose();
        if (disposing && largeIcons != null) largeIcons.Dispose();
        if (disposing && jumpMenu != null) jumpMenu.Dispose();
        if (disposing)
        {
            foreach (var image in catalogImages) image.Dispose();
            catalogImages.Clear();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var font in panelFonts.Values) font.Dispose();
            panelFonts.Clear();
        }
    }
}
