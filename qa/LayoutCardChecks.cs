using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static partial class SavedLayoutMenuChecks
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    private static Position Tile(string id, string screen, int x, int y, int w, int h)
    {
        return new Position { GroupId = id, MonitorId = screen, X = x, Y = y, Width = w, Height = h };
    }

    private static object CardField(object target, string name)
    {
        return target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
    }

    private static void VerifyLayoutCards(string output)
    {
        var data = new OrganizerData();
        data.Groups.AddRange(new[] { new Group { Id = "files", Name = "工作文件" }, new Group { Id = "links", Name = "常用工具" },
            new Group { Id = "design", Name = "设计素材" }, new Group { Id = "inbox", Name = "待整理" } });
        var office = new NamedLayout { Name = "日常办公", Positions = { Tile("files", "A", 30, 40, 360, 310),
            Tile("links", "A", 420, 40, 245, 150), Tile("inbox", "A", 420, 215, 245, 135) } };
        var design = new NamedLayout { Name = "双屏设计", Positions = { Tile("files", "A", 20, 20, 320, 235),
            Tile("design", "B", 40, 30, 460, 320), Tile("links", "B", 550, 30, 200, 320) } };
        var reading = new NamedLayout { Name = "专注阅读", Positions = { Tile("files", "A", 20, 20, 470, 280),
            Tile("inbox", "A", 520, 20, 275, 280) } };
        reading.Positions[1].Collapsed = true;
        data.NamedLayouts.AddRange(new[] { office, design, reading });
        using (var organizer = new Organizer(null, data, null, true))
        using (var form = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
        {
            ((Timer)Field("timer").GetValue(organizer)).Stop();
            form.Show();
            Children(form).OfType<Button>().Single(b => b.AccessibleName == "布局").PerformClick();
            var list = Children(form).OfType<ListBox>().Single(c => c.AccessibleName == "已保存的布局");
            var restore = Children(form).OfType<Button>().Single(b => b.Text == "恢复选中布局");
            Application.DoEvents();
            int dpi = (int)typeof(SettingsWindow).GetField("scaleDpi", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
            form.Size = new Size(940 * dpi / 96, 630 * dpi / 96);
            Application.DoEvents();
            Check(list.Height == 3 * list.ItemHeight && list.Height < list.Parent.Height, "short list ends after the last card");
            Check(((Array)CardField(list.Items[0], "Panes")).Length == 1 &&
                ((Array)CardField(list.Items[1], "Panes")).Length == 2, "recorded monitor IDs form independent preview panes");
            Point hit = new Point(15, list.GetItemRectangle(0).Top + list.ItemHeight / 2);
            var pointer = new IntPtr(hit.X | hit.Y << 16);
            SendMessage(list.Handle, 0x201, new IntPtr(1), pointer);
            SendMessage(list.Handle, 0x202, IntPtr.Zero, pointer);
            Check(list.SelectedIndex == 0 && restore.Enabled && list.AccessibleDescription.Contains("工作文件"),
                "a single click selects the card and exposes its group summary");
            Check(data.Profiles.Any(profile => profile.Positions.Any(p => p.GroupId == "files")),
                "a single click also applies the layout to the desktop");
            SaveCardScreen(form, Path.Combine(output, "layout-cards-wide.png"));
            var gap = new Point(12, list.GetItemRectangle(1).Bottom - 2);
            RightClick(list, gap);
            Check(!list.ContextMenuStrip.Visible && list.SelectedIndex == 0, "right click in the space between cards leaves selection alone");
            var gapPointer = new IntPtr(gap.X | gap.Y << 16);
            SendMessage(list.Handle, 0x201, new IntPtr(1), gapPointer);
            SendMessage(list.Handle, 0x202, IntPtr.Zero, gapPointer);
            Check(list.SelectedIndex == 0, "left click in a card gutter leaves selection alone");
            list.SelectedIndex = 1;
            list.Focus();
            PostMessage(list.Handle, 0x100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
            PostMessage(list.Handle, 0x101, new IntPtr((int)Keys.Enter), new IntPtr(unchecked((int)0xc0000001)));
            Application.DoEvents();
            Check(data.Profiles.Any(profile => profile.Positions.Any(p => p.GroupId == "design" && p.Width == 460 && Platform.ReadTopology().Displays.Any(d => d.Id == p.MonitorId))),
                "Enter restores the selected saved positions");
            SendMessage(list.Handle, 0x201, new IntPtr(1), pointer);
            SendMessage(list.Handle, 0x202, IntPtr.Zero, pointer);
            SendMessage(list.Handle, 0x203, new IntPtr(1), pointer);
            SendMessage(list.Handle, 0x202, IntPtr.Zero, pointer);
            Application.DoEvents();
            Check(data.Profiles.Any(profile => profile.Positions.Any(p => p.GroupId == "inbox" && p.X == 420)),
                "double click restores the clicked layout");

            var expanded = new NamedLayout { Name = "展开测试", Positions = { Tile("files", "A", 5, 0, 280, 320) } };
            var folded = new NamedLayout { Name = "折叠测试", Positions = { expanded.Positions[0].Copy() } };
            folded.Positions[0].Collapsed = true;
            var legacy = new NamedLayout { Name = "旧版记录", Positions = { new Position { GroupId = "removed" } } };
            var pages = new NamedLayout { Name = "分页测试", Page = 2, Positions = {
                Tile("files", "C", 0, 0, 280, 320), Tile("design", "B", -65, -10, 230, 120),
                Tile("links", "A", 0, 0, 120, 100), Tile("inbox", "C", 0, 40, 210, 150) } };
            foreach (var p in pages.Positions.Skip(1)) p.Page = pages.Page;
            data.NamedLayouts.AddRange(new[] { expanded, folded, legacy, new NamedLayout { Name = "空快照" }, pages });
            form.SyncGroups();
            object expandedPane = ((Array)CardField(list.Items[3], "Panes")).GetValue(0);
            object foldedPane = ((Array)CardField(list.Items[4], "Panes")).GetValue(0);
            Check((double)CardField(foldedPane, "Height") <= 39 && (double)CardField(expandedPane, "Height") == 320,
                "collapsed and expanded groups have distinct preview extents");
            Check((string)CardField(list.Items[5], "EmptyPreview") == "缺少位置数据" &&
                (string)CardField(list.Items[6], "EmptyPreview") == "没有格子", "legacy records and empty snapshots have distinct fallbacks");
            var panes = (Array)CardField(list.Items[7], "Panes");
            var first = panes.GetValue(0);
            Check((string)CardField(list.Items[7], "PreviewCaption") == "第 3 页位置示意 · 2/3 屏" && panes.Length == 2 &&
                (double)CardField(first, "Left") == -65 && ((Position[])CardField(first, "Positions")).All(p => p.Page == 2),
                "preview uses the saved page, preserves negative offsets and labels partial screen coverage");
            form.Size = form.MinimumSize;
            Application.DoEvents();
            Check(list.Height == list.Parent.Height && list.Height < list.ItemHeight * list.Items.Count && list.ClientSize.Width > 0,
                "compact window uses a scrollable card viewport");
            SaveCardScreen(form, Path.Combine(output, "layout-cards-compact.png"));
            list.Focus();
            PostMessage(list.Handle, 0x100, new IntPtr((int)Keys.End), IntPtr.Zero);
            PostMessage(list.Handle, 0x101, new IntPtr((int)Keys.End), new IntPtr(unchecked((int)0xc0000001)));
            Application.DoEvents();
            Check(list.SelectedIndex == list.Items.Count - 1 && list.TopIndex > 0,
                "keyboard navigation scrolls to the final card");
            int changedDpi = dpi == 144 ? 96 : 144;
            SendMessage(form.Handle, 0x02E0, new IntPtr(changedDpi | changedDpi << 16), IntPtr.Zero);
            Application.DoEvents();
            Check(list.ItemHeight == Math.Min(255, (int)Math.Round(122 * changedDpi / 96.0)) &&
                list.SelectedIndex == list.Items.Count - 1, "a DPI transition resizes cards and keeps the selection");
            data.NamedLayouts.Clear();
            form.SyncGroups();
            Check(!list.Visible && !restore.Enabled && Children(form).OfType<Label>().Any(label =>
                label.Visible && label.Text == "尚未保存布局" && label.Parent.Padding.Left > 0 && label.Parent.Height < list.Parent.Height),
                "empty collection displays a compact, inset empty state");
        }
    }

    private static void SaveCardScreen(Form form, string path)
    {
        using (var bitmap = new Bitmap(form.Width, form.Height))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var dc = graphics.GetHdc();
            try { if (!PrintWindow(form.Handle, dc, 2)) throw new InvalidOperationException("Could not capture isolated window."); }
            finally { graphics.ReleaseHdc(dc); }
            var origin = form.PointToScreen(Point.Empty);
            var client = Rectangle.Intersect(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                new Rectangle(origin.X - form.Left, origin.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height));
            using (var cropped = bitmap.Clone(client, PixelFormat.Format24bppRgb)) cropped.Save(path, ImageFormat.Png);
        }
    }
}
