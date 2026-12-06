using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private void ShowLayoutDetails(LayoutChoice choice)
    {
        if (choice == null) return;
        using (var dialog = new PanelDialog(this) { Text = "布局详情 · " + choice.Layout.Name,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable,
            ShowInTaskbar = false, MinimizeBox = false, AutoScaleMode = AutoScaleMode.None, Font = Font,
            BackColor = Paper, ForeColor = Ink, Padding = new Padding(ScalePixels(14)) })
        {
            var area = Screen.FromControl(this).WorkingArea;
            dialog.ClientSize = new Size(Math.Min(ScalePixels(842), Math.Max(1, area.Width - ScalePixels(40))),
                Math.Min(ScalePixels(518), Math.Max(1, area.Height - ScalePixels(66))));
            Action fitMinimum = delegate {
                var work = Screen.FromControl(dialog).WorkingArea;
                dialog.MinimumSize = new Size(Math.Min(work.Width, Metric(434, dialog.ScaleDpi, 96)),
                    Math.Min(work.Height, Metric(335, dialog.ScaleDpi, 96)));
            };
            dialog.FontChanged += delegate { fitMinimum(); };
            fitMinimum();
            var page = Table(1, 4);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(40)));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, choice.Screens.Length == 0 ? 0 : ScalePixels(110)));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(45)));
            dialog.Controls.Add(page);
            var heading = EditorialLabel(choice.Layout.Name, Ink, 15);
            heading.AutoEllipsis = true;
            page.Controls.Add(heading, 0, 0);

            if (choice.Screens.Length > 0)
            {
                var map = new MaterialPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, ScalePixels(8)),
                    BackColor = SelectedPaper, AccessibleName = choice.PreviewCaption, AccessibleRole = AccessibleRole.Graphic };
                map.Paint += delegate(object sender, PaintEventArgs e) {
                    int pad = Metric(8, dialog.ScaleDpi, 96);
                    DrawSavedScreens(e.Graphics, Rectangle.Inflate(map.ClientRectangle, -pad, -pad), choice,
                        FontAtDpi(dialog.ScaleDpi, 9, FontStyle.Bold, "Microsoft YaHei UI"), dialog.ScaleDpi, SystemInformation.HighContrast);
                };
                map.Resize += delegate { map.Invalidate(); };
                page.Controls.Add(map, 0, 1);
            }

            var tabs = new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "快照记录" };
            page.Controls.Add(tabs, 0, 2);
            var screens = new TabPage(choice.Screens.Length > 0 ? "屏幕（" + choice.Screens.Length + "）" : "屏幕") { BackColor = Paper };
            var positions = choice.Layout.Positions.Where(p => p != null).ToArray();
            var groupsTab = new TabPage("格子（" + positions.Length + "）") { BackColor = Paper };
            tabs.TabPages.Add(screens);
            tabs.TabPages.Add(groupsTab);
            if (choice.Screens.Length == 0)
            {
                screens.Controls.Add(DetailNotice("这份快照没有记录显示器清单。可在「格子」查看保存的位置。"));
                if (positions.Length > 0) tabs.SelectedTab = groupsTab;
            }
            else
            {
                var grid = DetailGrid(dialog, "保存时的屏幕", screens,
                    "编号与上图一致。桌面原点为该屏幕左上角在 Windows 桌面中的像素坐标。",
                    new[] { "屏幕", "名称 / 型号", "分辨率（px）", "方向 / 旋转", "桌面原点（px）", "缩放", "工作区原点（px）", "工作区尺寸（px）", "显示器标识" },
                    new[] { 76, 147, 106, 98, 115, 66, 130, 132, 275 });
                for (int i = 0; i < choice.Screens.Length; i++)
                {
                    var s = choice.Screens[i];
                    grid.Rows.Add((i + 1) + (s.Primary ? " · 主屏" : ""), Known(s.Name), Dimensions(s.Width, s.Height),
                        ScreenDirection(s), PixelPair(s.X, s.Y), s.Dpi > 0 ? Math.Round(100.0 * s.Dpi / 96) + "%" : "未记录",
                        s.WorkWidth > 0 && s.WorkHeight > 0 ? PixelPair(s.WorkX, s.WorkY) : "未记录",
                        Dimensions(s.WorkWidth, s.WorkHeight), Known(s.Id));
                }
            }
            if (positions.Length == 0) groupsTab.Controls.Add(DetailNotice("这份快照没有保存格子。"));
            else
            {
                bool legacy = positions.Any(p => !p.PixelX.HasValue || !p.PixelY.HasValue || !p.PixelWidth.HasValue || !p.PixelHeight.HasValue);
                string note = legacy ? "未记录的像素值以「未记录」标示。逻辑位置从各屏工作区左上角起算，单位为 DIP。" :
                    "像素位置从所属屏幕左上角起算。尺寸为格子展开时的宽和高。";
                string[] columns = { "格子", "所属屏幕", "位置（px）", "展开尺寸（px）", "页码", "状态", "工作区偏移（DIP）", "展开尺寸（DIP）", "格子标识" };
                int[] widths = { 135, 160, 110, 132, 60, 65, 142, 145, 220 };
                var grid = DetailGrid(dialog, "保存时的格子", groupsTab, note, columns, widths);
                grid.Columns[6].Visible = grid.Columns[7].Visible = legacy;
                foreach (var p in positions)
                {
                    int index = string.IsNullOrWhiteSpace(p.MonitorId) ? -1 : Array.FindIndex(choice.Screens,
                        s => string.Equals(s.Id, p.MonitorId, StringComparison.OrdinalIgnoreCase));
                    string screen = index < 0 ? Known(p.MonitorId) : (index + 1) + " · " + Known(choice.Screens[index].Name);
                    string name = choice.LabelFor(p);
                    if (string.IsNullOrWhiteSpace(name)) name = "名称未记录";
                    else if (string.IsNullOrWhiteSpace(p.GroupName)) name += "（现名）";
                    grid.Rows.Add(name, screen, PixelPair(p.PixelX, p.PixelY), Dimensions(p.PixelWidth, p.PixelHeight),
                        p.Page >= 0 ? ((long)p.Page + 1).ToString() : "未记录", p.Collapsed ? "已折叠" : "展开",
                        LogicalPair(p.X, p.Y, false), LogicalPair(p.Width, p.Height, true), Known(p.GroupId));
                }
            }
            var settings = MakeButton("Windows 显示设置", false, delegate {
                try { using (Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception error) { MessageBox.Show(dialog, error.Message, "无法打开显示设置"); }
            });
            var close = MakeButton("关闭", true, delegate { dialog.DialogResult = DialogResult.Cancel; });
            var footer = Table(3, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            settings.Anchor = AnchorStyles.Left;
            close.Anchor = AnchorStyles.Right;
            footer.Controls.Add(settings, 0, 0);
            footer.Controls.Add(close, 2, 0);
            page.Controls.Add(footer, 0, 3);
            dialog.CancelButton = close;
            dialog.CaptureMetrics();
            dialog.ShowDialog(this);
        }
    }

    private Label DetailNotice(string text)
    {
        var notice = Label(text, Muted, 10, false);
        notice.TextAlign = ContentAlignment.MiddleCenter;
        notice.Padding = new Padding(ScalePixels(10));
        return notice;
    }

    private DataGridView DetailGrid(PanelDialog dialog, string caption, TabPage parent, string note, string[] columns, int[] widths)
    {
        var content = Table(1, 2);
        content.Padding = new Padding(ScalePixels(8), 0, ScalePixels(8), ScalePixels(4));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var hint = Label(note, Muted, 9, false);
        hint.AutoSize = true;
        hint.Padding = new Padding(0, ScalePixels(7), 0, ScalePixels(7));
        content.Controls.Add(hint, 0, 0);
        parent.Controls.Add(content);
        var grid = new DataGridView { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = caption, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, AutoGenerateColumns = false, MultiSelect = false, BackgroundColor = Paper,
            BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Border, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            EnableHeadersVisualStyles = false, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing };
        grid.DefaultCellStyle.BackColor = Color.White;
        grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.SelectionBackColor = SelectedPaper;
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.ColumnHeadersDefaultCellStyle.BackColor = SelectedPaper;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        for (int i = 0; i < columns.Length; i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Column" + i, HeaderText = columns[i], SortMode = DataGridViewColumnSortMode.NotSortable });
        Action sizeGrid = delegate {
            int dpi = dialog.ScaleDpi;
            grid.ColumnHeadersHeight = Metric(33, dpi, 96);
            grid.RowTemplate.Height = Metric(32, dpi, 96);
            foreach (DataGridViewRow row in grid.Rows) row.Height = grid.RowTemplate.Height;
            for (int i = 0; i < widths.Length; i++) grid.Columns[i].Width = Metric(widths[i], dpi, 96);
        };
        grid.FontChanged += delegate { if (!grid.IsDisposed && !grid.Disposing) sizeGrid(); };
        content.Controls.Add(grid, 0, 1);
        sizeGrid();
        return grid;
    }

    private static string Known(string value) { return string.IsNullOrWhiteSpace(value) ? "未记录" : value; }
    private static string PixelPair(int? x, int? y)
    { return x.HasValue && y.HasValue ? "(" + x.Value + ", " + y.Value + ")" : "未记录"; }
    private static string Dimensions(int? width, int? height)
    { return width.GetValueOrDefault() > 0 && height.GetValueOrDefault() > 0 ? width + " × " + height : "未记录"; }
    private static string LogicalPair(double x, double y, bool size)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y) || (size && (x <= 0 || y <= 0))) return "未记录";
        return string.Format(CultureInfo.CurrentCulture, size ? "{0:0.##} × {1:0.##}" : "({0:0.##}, {1:0.##})", x, y);
    }
    private static string ScreenDirection(SavedScreen s)
    {
        string direction = s.Width <= 0 || s.Height <= 0 ? "未记录" : s.Width == s.Height ? "方形" : s.Width > s.Height ? "横向" : "纵向";
        return direction + (s.Rotation == 0 || s.Rotation == 90 || s.Rotation == 180 || s.Rotation == 270 ?
            " · " + s.Rotation + "°" : " · 旋转未记录");
    }
}
