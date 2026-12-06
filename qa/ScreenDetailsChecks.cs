using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class ScreenDetailsChecks
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr w, int m, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder b, int bytes, out int needed);
    private static readonly List<string> report = new List<string>();
    private static string output;
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class NoSystemAccess : IWindowsDisplays
    {
        internal int Calls;
        private Exception Unexpected() { Calls++; return new Exception("Snapshot details called the display system."); }
        public List<SavedScreen> Read() { throw Unexpected(); }
        public void Validate(List<SavedScreen> screens) { throw Unexpected(); }
        public void Apply(List<SavedScreen> screens) { throw Unexpected(); }
    }

    [STAThread] private static int Main(string[] args)
    {
        output = args[0];
        try
        {
            int size;
            var desktop = new StringBuilder(256);
            Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desktop, 512, out size) &&
                desktop.ToString().StartsWith("GalleryQa"), "private desktop with synthetic records");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run();
            return 0;
        }
        catch (Exception e) { report.Add(e.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(output, args[1] + ".txt"), report, Encoding.UTF8); }
    }

    private static SavedScreen ScreenRecord(string id, string name, int x, int y, int w, int h, int rotation, bool primary)
    {
        return new SavedScreen { Id = id, Name = name, X = x, Y = y, Width = w, Height = h, Rotation = rotation,
            Primary = primary, Dpi = primary ? 144 : 96, WorkX = x, WorkY = y, WorkWidth = w, WorkHeight = h - 40 };
    }

    private static void Run()
    {
        var group = new Group { Id = "g1", Name = "已改名格子" };
        var snapshot = new NamedLayout { Name = "设计工作台", ScreenVersion = 1, Screens = new List<SavedScreen> {
            ScreenRecord("A", "主工作屏", 0, 0, 1920, 1080, 0, true),
            ScreenRecord("B", "竖向素材屏", -1080, -360, 1080, 1920, 90, false),
            ScreenRecord("C", "演示屏", 1920, 270, 1280, 720, 180, false) }, Positions = {
                new Position { GroupId = group.Id, GroupName = "工作文件", MonitorId = "A", PixelX = 300, PixelY = 250,
                    PixelWidth = 540, PixelHeight = 400, Width = 360, Height = 267 },
                new Position { GroupId = "deleted", GroupName = "参考素材", MonitorId = "B", PixelX = 45, PixelY = 160,
                    PixelWidth = 250, PixelHeight = 380, Width = 250, Height = 380, Collapsed = true, Page = 1 } } };
        var legacy = new NamedLayout { Name = "旧版布局", Positions = { new Position { GroupId = group.Id, MonitorId = "old-monitor",
            X = -10.5, Y = 24, Width = 300, Height = 240 } } };
        var data = new OrganizerData { Groups = { group }, NamedLayouts = { snapshot, legacy } };
        using (var organizer = new Organizer(null, data, null, true))
        using (var panel = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
        {
            var system = new NoSystemAccess();
            typeof(Organizer).GetField("systemDisplays", Fields).SetValue(organizer, system);
            ((Timer)typeof(Organizer).GetField("timer", Fields).GetValue(organizer)).Stop();
            panel.Show();
            Children(panel).OfType<Button>().Single(b => b.AccessibleName == "布局").PerformClick();
            Application.DoEvents();
            var list = Children(panel).OfType<ListBox>().Single(b => b.AccessibleName == "已保存的布局");
            var choice = list.Items[0];
            Check((string)choice.GetType().GetField("Statistics", Fields).GetValue(choice) == "3 块屏幕   ·   2 个格子", "card counts include the empty display");
            Save(panel, "layout-cards");
            using (var map = new Bitmap(428, 192))
            using (var graphics = Graphics.FromImage(map))
            {
                graphics.Clear(Color.White);
                typeof(SettingsWindow).GetMethod("DrawSavedScreens", BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { graphics, new Rectangle(0, 0, 428, 192), choice, panel.Font, 96, false });
                Check(map.GetPixel(50, 80).ToArgb() == Color.FromArgb(235, 243, 242).ToArgb() &&
                    map.GetPixel(160, 76).ToArgb() == Color.FromArgb(111, 153, 171).ToArgb() &&
                    map.GetPixel(361, 90).ToArgb() == Color.FromArgb(235, 243, 242).ToArgb() &&
                    map.GetPixel(361, 20).ToArgb() == Color.White.ToArgb(),
                    "painted pixels match the negative portrait bounds, saved group offset, empty output and desktop gap");
            }
            var row = list.GetItemRectangle(0);
            int dpi = (int)GetDpiForWindow(panel.Handle);
            var point = new Point(row.Right - 34 * dpi / 96, row.Top + 19 * dpi / 96);
            var lp = new IntPtr(point.X | point.Y << 16);
            WithDetails("设计工作台", delegate {
                SendMessage(list.Handle, 0x201, new IntPtr(1), lp);
                SendMessage(list.Handle, 0x202, IntPtr.Zero, lp);
            }, delegate(Form details) {
                var tabs = Children(details).OfType<TabControl>().Single();
                var grid = Children(details).OfType<DataGridView>().Single(g => g.AccessibleName == "保存时的屏幕");
                Check(grid.Rows.Count == 3 && Cell(grid, 0, 0).Contains("主屏") && Cell(grid, 1, 1) == "竖向素材屏" &&
                    Cell(grid, 1, 2) == "1080 × 1920" && Cell(grid, 1, 3) == "纵向 · 90°" &&
                    Cell(grid, 1, 4) == "(-1080, -360)" && Cell(grid, 2, 1) == "演示屏" && Cell(grid, 0, 5) == "150%",
                    "screen table lists the saved names, orientation, primary output, resolution, negative origin and DPI");
                Save(details, "screen-details");
                tabs.SelectedIndex = 1;
                Application.DoEvents();
                var positions = Children(details).OfType<DataGridView>().Single(g => g.AccessibleName == "保存时的格子");
                Check(positions.Rows.Count == 2 && Cell(positions, 0, 0) == "工作文件" && Cell(positions, 1, 0) == "参考素材" &&
                    Cell(positions, 1, 1) == "2 · 竖向素材屏" && Cell(positions, 1, 2) == "(45, 160)" &&
                    Cell(positions, 1, 3) == "250 × 380" && Cell(positions, 1, 4) == "2" && Cell(positions, 1, 5) == "已折叠",
                    "saved group names survive rename/deletion and point to exact screen-relative pixels and expanded size");
                Save(details, "group-details");
                foreach (var screen in Screen.AllScreens)
                {
                    details.Location = new Point(screen.WorkingArea.Left + 40, screen.WorkingArea.Top + 45);
                    Application.DoEvents();
                    int actual = (int)GetDpiForWindow(details.Handle);
                    Check(Math.Abs(positions.Font.Size - 12 * actual / 96.0) < .1 && positions.Rows[0].Height == (int)Math.Round(32 * actual / 96.0)
                        && Cell(positions, 1, 2) == "(45, 160)", "dialog updates grid DPI and keeps saved pixel values at " + actual);
                }
                Check(Children(details).OfType<Button>().Any(b => b.Text == "Windows 显示设置"), "Windows display settings entry is available");
            });
            list.SelectedIndex = 1;
            WithDetails("旧版布局", delegate {
                SendMessage(list.Handle, 0x7b, list.Handle, new IntPtr(-1));
                var item = list.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(i => i.Text == "查看布局详情…");
                list.ContextMenuStrip.Close();
                item.PerformClick();
            }, delegate(Form details) {
                var grid = Children(details).OfType<DataGridView>().Single();
                Check(Children(details).OfType<Label>().Any(l => l.Text.Contains("没有记录显示器清单")) &&
                    Cell(grid, 0, 2) == "未记录" && Cell(grid, 0, 3) == "未记录" && Cell(grid, 0, 1) == "old-monitor" &&
                    Cell(grid, 0, 6) == "(-10.5, 24)" && Cell(grid, 0, 0) == "已改名格子（现名）",
                    "legacy view preserves monitor ID and logical coordinates without guessing display count, pixels or historical name");
            });
            Check(system.Calls == 0, "opening both details views never reads or applies live system display settings");
        }
    }

    private static string Cell(DataGridView grid, int row, int column) { return Convert.ToString(grid.Rows[row].Cells[column].Value); }
    private static void WithDetails(string name, Action open, Action<Form> inspect)
    {
        bool seen = false;
        Exception failure = null;
        using (var timer = new Timer { Interval = 35 })
        {
            timer.Tick += delegate {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "布局详情 · " + name);
                if (dialog == null) return;
                timer.Stop();
                seen = true;
                try { inspect(dialog); }
                catch (Exception error) { failure = error; }
                finally { dialog.DialogResult = DialogResult.Cancel; }
            };
            timer.Start();
            open();
        }
        if (failure != null) throw failure;
        Check(seen, "opened the expected details window for " + name);
    }

    private static IEnumerable<Control> Children(Control c)
    {
        foreach (Control child in c.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    private static void Save(Form form, string name)
    {
        form.Refresh();
        using (var image = new Bitmap(form.Width, form.Height))
        using (var graphics = Graphics.FromImage(image))
        {
            var dc = graphics.GetHdc();
            try { if (!PrintWindow(form.Handle, dc, 2)) throw new Exception("Could not capture private window."); }
            finally { graphics.ReleaseHdc(dc); }
            var p = form.PointToScreen(Point.Empty);
            var rect = Rectangle.Intersect(new Rectangle(p.X - form.Left, p.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height),
                new Rectangle(Point.Empty, image.Size));
            using (var client = image.Clone(rect, PixelFormat.Format24bppRgb)) client.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        report.Add("PASS " + message);
    }
}
