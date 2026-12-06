using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private enum ManagementPage { Home, Gallery, Collection, Layouts, Appearance, Settings }

    private ManagementPage activePage;
    private Panel overview, design, layoutPage;
    private Label groupTotal, itemTotal, usageTotal, unassignedSummary, latestLayout, layoutEmpty;
    private Button unassignedEntry, restoreLayout;
    private GalleryView galleryCards;
    private LayoutListBox savedLayouts;
    private Button galleryJump;
    private ContextMenuStrip jumpMenu;
    private Label progressValue;
    private int classifiedPercent;
    private Panel progressBar;
    private string galleryKey;

    private Panel BuildOverview()
    {
        var result = new VerticalPage { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.Transparent };
        var content = Table(1, 3);
        content.Dock = DockStyle.Top;
        content.Height = 339;
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 89));
        result.Controls.Add(content);

        var metrics = Table(5, 1);
        metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int index = 0; index < 5; index++)
            metrics.ColumnStyles.Add(index % 2 == 0 ? new ColumnStyle(SizeType.Percent, 100f / 3) :
                new ColumnStyle(SizeType.Absolute, 1));
        metrics.Controls.Add(BuildMetric("桌面格子", out groupTotal), 0, 0);
        metrics.Controls.Add(new MaterialPanel { Dock = DockStyle.Fill, BackColor = Border, Margin = Padding.Empty }, 1, 0);
        metrics.Controls.Add(BuildMetric("已收纳项目", out itemTotal), 2, 0);
        metrics.Controls.Add(new MaterialPanel { Dock = DockStyle.Fill, BackColor = Border, Margin = Padding.Empty }, 3, 0);
        metrics.Controls.Add(BuildMetric("使用天数", out usageTotal), 4, 0);
        var ruled = new SurfaceCard(Paper, Border) { Dock = DockStyle.Fill, Padding = new Padding(8, 5, 8, 5),
            Margin = new Padding(0, 0, 0, 17) };
        ruled.Controls.Add(metrics);
        content.Controls.Add(ruled, 0, 0);

        var utility = Table(2, 1);
        utility.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        utility.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var unclassified = BuildOverviewAction("未分类项目", "整理未分类", true,
            delegate { ShowCollection(null); }, out unassignedSummary);
        unclassified.Margin = new Padding(0, 0, 8, 16);
        utility.Controls.Add(unclassified, 0, 0);
        var layouts = BuildOverviewAction("已保存布局", "查看布局", false,
            delegate { ShowPage(ManagementPage.Layouts); }, out latestLayout);
        layouts.Margin = new Padding(8, 0, 0, 16);
        utility.Controls.Add(layouts, 1, 0);
        content.Controls.Add(utility, 0, 1);

        var progress = new SurfaceCard(Paper, Border) { Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = new Padding(16, 8, 16, 14) };
        var progressContent = Table(2, 2);
        progressContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        progressContent.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        progressContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        progressContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        progressContent.Controls.Add(EditorialLabel("收纳进度", Ink, 15), 0, 0);
        progressValue = EditorialLabel("", Accent, 17);
        progressValue.TextAlign = ContentAlignment.MiddleRight;
        progressContent.Controls.Add(progressValue, 1, 0);
        progressBar = new MaterialPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 1) };
        progressBar.Paint += delegate(object sender, PaintEventArgs e) {
            var track = progressBar.ClientRectangle;
            using (var trackBrush = new SolidBrush(SelectedPaper)) e.Graphics.FillRectangle(trackBrush, track);
            track.Width = track.Width * classifiedPercent / 100;
            using (var valueBrush = new SolidBrush(Accent)) e.Graphics.FillRectangle(valueBrush, track);
        };
        progressContent.Controls.Add(progressBar, 0, 1);
        progressContent.SetColumnSpan(progressBar, 2);
        progress.Controls.Add(progressContent);
        content.Controls.Add(progress, 0, 2);
        return result;
    }

    // A Dock.Top child of an auto-scrolling panel can keep the previous virtual width
    // after a DPI change. The overview scrolls vertically and always fits the viewport.
    private sealed class VerticalPage : MaterialPanel
    {
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (Controls.Count == 1)
            {
                Control page = Controls[0];
                page.Dock = DockStyle.None;
                int available = Width - (page.Height > Height ? SystemInformation.VerticalScrollBarWidth : 0);
                page.Width = Math.Max(1, available);
            }
            base.OnLayout(e);
        }
    }

    private Control BuildMetric(string caption, out Label value)
    {
        var inner = Table(2, 1);
        inner.Padding = new Padding(14, 0, 7, 0);
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        value = EditorialLabel("", Accent, 27);
        value.Font = PanelFont(27, FontStyle.Regular, "Georgia");
        value.TextAlign = ContentAlignment.MiddleLeft;
        value.AutoSize = true;
        value.Margin = new Padding(0, 0, 9, 0);
        value.MinimumSize = new Size(36, 0);
        inner.Controls.Add(value, 0, 0);
        inner.Controls.Add(Label(caption, Ink, 9, true), 1, 0);
        return inner;
    }

    private Control BuildOverviewAction(string caption, string action, bool primary, Action click, out Label detail)
    {
        var frame = new SurfaceCard(Paper, Border) { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 12) };
        var content = Table(1, 3);
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
        content.Controls.Add(EditorialLabel(caption, Ink, 15), 0, 0);
        detail = Label("", Muted, 10, false);
        detail.AutoEllipsis = true;
        content.Controls.Add(detail, 0, 1);
        var button = MakeButton(action, primary, click);
        button.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        button.Margin = Padding.Empty;
        content.Controls.Add(button, 0, 2);
        frame.Controls.Add(content);
        return frame;
    }

    private void FillOverview()
    {
        var assigned = GroupItems.AssignedPaths(groups);
        int done = assigned.Count;
        int remaining = unassigned.Count(item => item.Path != null);
        int desktopDone = inventory == null ? 0 : inventory.Count(item => item.Path != null && assigned.Contains(item.Path));
        groupTotal.Text = groups.Count.ToString();
        itemTotal.Text = done.ToString();
        usageTotal.Text = organizer.UsageDays.ToString();
        int desktopTotal = inventory == null ? 0 : inventory.Count(item => item.Path != null);
        classifiedPercent = desktopTotal == 0 ? 0 : (int)Math.Round(100.0 * desktopDone / desktopTotal);
        progressValue.Text = inventory == null ? "—" : classifiedPercent + "%";
        progressBar.Visible = inventory != null;
        progressBar.Invalidate();
        unassignedSummary.Text = inventory == null && remaining == 0 ?
            (readingInventory || lastInventoryRead == default(DateTime) ? "正在读取桌面项目…" : "暂时无法读取桌面项目") : remaining + " 个项目待收纳";
        UpdateLatestLayoutSummary();
    }

    private void UpdateLatestLayoutSummary()
    {
        var latest = organizer.MostRecentSavedLayout;
        latestLayout.Text = latest == null ? "尚未保存布局" :
            latest.Name + "  ·  " + latest.Positions.Count + " 个格子";
    }

    private Panel BuildGallery()
    {
        var result = new MaterialPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        var content = Table(1, 2);
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(55)));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var toolbar = new MaterialFlow { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true,
            Margin = new Padding(0, 0, 0, 3) };
        toolbar.Controls.Add(GalleryButton("新建格子", Mark.Plus, true, 118, delegate {
            var group = organizer.CreateGroup(this);
            if (group != null) ShowCollection(group);
        }));
        unassignedEntry = GalleryButton("未分类", Mark.Layers, false, 143, delegate { ShowCollection(null); });
        toolbar.Controls.Add(unassignedEntry);
        galleryJump = GalleryButton("定位格子", Mark.Locate, false, 117, ShowJumpMenu);
        toolbar.Controls.Add(galleryJump);
        content.Controls.Add(toolbar, 0, 0);
        galleryCards = new GalleryView(this);
        content.Controls.Add(galleryCards, 0, 1);
        result.Controls.Add(content);
        return result;
    }

    private GlassButton GalleryButton(string text, Mark glyph, bool primary, int width, Action click)
    {
        var button = (GlassButton)MakeButton(text, primary, click);
        button.Glyph = glyph;
        button.AutoSize = false;
        button.AccessibleName = text;
        button.Size = new Size(ScalePixels(width), ScalePixels(35));
        button.Margin = new Padding(0, 0, ScalePixels(10), 0);
        button.Font = PanelFont(10);
        return button;
    }

    private void ShowJumpMenu()
    {
        if (jumpMenu != null) jumpMenu.Dispose();
        jumpMenu = new ContextMenuStrip { Font = Font };
        foreach (var section in galleryCards.Sections)
        {
            var target = section;
            jumpMenu.Items.Add(target.MenuLabel, null, delegate { galleryCards.Jump(target); });
        }
        jumpMenu.Show(galleryJump, new Point(0, galleryJump.Height));
    }

    private void SizeGallery()
    {
        galleryCards.Measure();
    }

    private void FillGallery()
    {
        unassignedEntry.Text = inventory == null && unassigned.Length == 0 ? "未分类" : "未分类  ·  " + unassigned.Count(item => item.Path != null);
        subtitle.Text = groups.Count + " 个格子 · " + groups.Sum(group => group.Paths.Count) + " 个项目";
        string key = string.Join("\n", groups.Select(group => group.Id + "|" + group.Name + "|" +
            string.Join("|", group.Paths)));
        if (galleryKey == key) return;
        galleryKey = key;

        galleryCards.Reload(groups);
        galleryJump.Enabled = groups.Count > 0;
    }

    private const int CardCornerRadius = 16;

    private static float SurfaceScale(Control control, Graphics graphics)
    {
        var form = control.FindForm();
        var manager = form as SettingsWindow;
        if (manager != null) return manager.scaleDpi / 96f;
        var editor = form as PanelDialog;
        if (editor != null) return editor.ScaleDpi / 96f;
        return Platform.WindowDpi(form == null ? control.Handle : form.Handle, graphics.DpiX) / 96f;
    }

    private class SurfaceCard : Panel
    {
        private readonly Color fill, outline;
        public Color FillColor { get { return fill; } }
        public SurfaceCard(Color fill, Color outline)
        {
            this.fill = fill;
            this.outline = outline;
            BackColor = Color.Transparent;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintUnder(this, e.Graphics, e.ClipRectangle);
            int width = ClientSize.Width - 1, height = ClientSize.Height - 1;
            if (width < 2 || height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = CardCornerRadius * SurfaceScale(this, e.Graphics);
            using (var shape = RoundRect(new RectangleF(.5f, .5f, width, height), radius))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(outline))
            {
                e.Graphics.FillPath(brush, shape);
                e.Graphics.DrawPath(border, shape);
            }
        }
    }

    private static void DrawBrandMark(Control target, Graphics graphics)
    {
        float scale = SurfaceScale(target, graphics);
        int size = Math.Min((int)(27 * scale), target.Width - 2);
        if (size < 12) return;
        int y = (target.Height - size) / 2;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float gap = Math.Max(2, 2 * scale), square = (size - gap) / 2;
        for (int i = 0; i < 4; i++)
        {
            var rect = new RectangleF(i % 2 * (square + gap), y + i / 2 * (square + gap), square, square);
            using (var tile = RoundRect(rect, 3 * scale))
            using (var brush = new LinearGradientBrush(rect, Color.FromArgb(122,153,180), Accent, 55f))
                graphics.FillPath(brush, tile);
        }
    }

    private Panel BuildLayoutPage()
    {
        var result = new MaterialPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        var content = Table(1, 2);
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var toolbar = new MaterialFlow { Dock = DockStyle.Fill, WrapContents = false,
            Margin = new Padding(0, 1, 0, 0) };
        toolbar.Controls.Add(MakeButton("保存当前布局…", true, delegate {
            SavedLayoutChanged(organizer.SaveCurrent(this));
        }));
        restoreLayout = MakeButton("恢复选中布局", false, delegate { RestoreSelectedLayout(); });
        restoreLayout.Enabled = false;
        toolbar.Controls.Add(restoreLayout);
        content.Controls.Add(toolbar, 0, 0);

        var list = new LayoutListBox(this) { Dock = DockStyle.Top, IntegralHeight = false, HorizontalScrollbar = false,
            DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None, BackColor = Canvas,
            ForeColor = Ink, Visible = false, AccessibleName = "已保存的布局", Margin = Padding.Empty };
        savedLayouts = list;
        AttachLayoutMenu(list);
        savedLayouts.SelectedIndexChanged += delegate {
            restoreLayout.Enabled = list.SelectedIndex >= 0;
            list.UpdateDescription();
        };
        layoutEmpty = Label("尚未保存布局", Muted, 12, false);
        layoutEmpty.TextAlign = ContentAlignment.MiddleCenter;
        var emptyFrame = new SurfaceCard(Paper, Border) { Dock = DockStyle.Top, Height = 96, Padding = new Padding(12) };
        emptyFrame.Controls.Add(layoutEmpty);
        var frame = new MaterialPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty };
        frame.SizeChanged += delegate { list.FitHeight(); };
        frame.Controls.Add(savedLayouts);
        frame.Controls.Add(emptyFrame);
        content.Controls.Add(frame, 0, 1);
        result.Controls.Add(content);
        return result;
    }

    internal void SavedLayoutChanged(NamedLayout selected)
    {
        if (selected == null) return;
        if (activePage == ManagementPage.Layouts) FillLayouts(selected);
        else SyncGroups();
    }

    internal void RefreshLayoutPreviews()
    {
        if (activePage == ManagementPage.Layouts) FillLayouts();
        else if (activePage == ManagementPage.Home) UpdateLatestLayoutSummary();
    }

    private void FillLayouts(NamedLayout preferred = null)
    {
        var layouts = organizer.SavedLayouts.ToArray();
        bool changed = savedLayouts.Items.Count != layouts.Length;
        for (int i = 0; !changed && i < layouts.Length; i++)
        {
            changed = !((LayoutChoice)savedLayouts.Items[i]).Matches(layouts[i]);
        }
        savedLayouts.Visible = layouts.Length > 0;
        layoutEmpty.Parent.Visible = layouts.Length == 0;
        subtitle.Text = layouts.Length == 0 ? "保存当前的格子位置，方便下次恢复。" :
            "已保存 " + layouts.Length + " 个布局 · 单击卡片切换，右键管理";
        var names = groups.Where(group => !string.IsNullOrEmpty(group.Id))
            .ToLookup(group => group.Id, group => group.Name);
        if (!changed)
        {
            foreach (LayoutChoice choice in savedLayouts.Items) choice.UpdateNames(names);
            if (preferred != null) savedLayouts.SelectedIndex = Array.IndexOf(layouts, preferred);
            savedLayouts.UpdateDescription();
            savedLayouts.FitHeight();
            savedLayouts.Invalidate();
            return;
        }
        string selected = preferred != null ? preferred.Name :
            savedLayouts.SelectedIndex >= 0 ? savedLayouts.SelectedItem.ToString() : null;
        savedLayouts.BeginUpdate();
        try
        {
            savedLayouts.Items.Clear();
            foreach (var entry in layouts)
            {
                var choice = new LayoutChoice(entry);
                choice.UpdateNames(names);
                int index = savedLayouts.Items.Add(choice);
                if (string.Equals(entry.Name, selected, StringComparison.OrdinalIgnoreCase)) savedLayouts.SelectedIndex = index;
            }
        }
        finally { savedLayouts.EndUpdate(); }
        restoreLayout.Enabled = savedLayouts.SelectedIndex >= 0;
        savedLayouts.FitHeight();
    }

    private void RestoreSelectedLayout()
    {
        var selected = savedLayouts.SelectedItem as LayoutChoice;
        if (selected != null) RestoreOnPanel(selected.Layout);
    }

    internal bool ShowLayoutNotice(string text)
    {
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized || activePage != ManagementPage.Layouts) return false;
        subtitle.Text = text;
        return true;
    }

    private void RestoreOnPanel(NamedLayout layout)
    {
        subtitle.Text = organizer.RestoreLayout(layout);
    }
}

