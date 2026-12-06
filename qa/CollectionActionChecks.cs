using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class CollectionActionChecks
{
    internal static void Run(string directory)
    {
        var a = new Group { Name = "待编辑" };
        var b = new Group { Name = "目标" };
        var data = new OrganizerData { Groups = { a, b } };
        for (int i = 0; i < 3; i++)
        {
            string path = Path.Combine(directory, "移动项目-" + i + ".txt");
            File.WriteAllText(path, "fixture " + i);
            a.Paths.Add(path);
        }
        using (var ctx = new Organizer(null, data, null, true))
        using (var form = FrameQa.Create(ctx, data, () => new DesktopView.DesktopItem[0]))
        {
            form.Show();
            FrameQa.Children(form).OfType<Button>().Single(x => x.AccessibleName == "格子管理").PerformClick();
            var gallery = FrameQa.Children(form).Single(x => x.AccessibleName == "全部格子和项目").AccessibilityObject;
            Enumerable.Range(0, gallery.GetChildCount()).Select(gallery.GetChild)
                .Single(x => x.Name == "编辑「待编辑」").DoDefaultAction();
            FrameQa.Pump(40);
            var title = FrameQa.Children(form).OfType<Label>().Single(x => x.Visible && x.Text == a.Name);
            InteractionChecks.RealClick(form, title.PointToScreen(new Point(15, title.Height / 2)));
            var input = FrameQa.Children(form).OfType<TextBox>().SingleOrDefault(x => x.Visible && x.AccessibleName == "格子名称");
            Require(input != null, "Clicking the detail title must open the inline text editor");
            input.Text = "测试名称";
            FrameQa.Children(form).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == "搜索项目").Focus();
            FrameQa.Pump(30);
            Require(a.Name == "测试名称" && title.Text == a.Name, "Click detail title and autosave on blur");
            string[] obsolete = { "移动到…", "移出格子", "重命名格子", "删除格子", "格子外观" };
            Require(!FrameQa.Children(form).OfType<Button>().Any(x => x.Visible && obsolete.Contains(x.Text)),
                "Detail footer actions removed");
            var list = FrameQa.Children(form).OfType<ListView>().Single(x => x.Visible);
            list.Focus();
            list.Items[0].Selected = list.Items[2].Selected = true;
            var icon = list.Items[2].GetBounds(ItemBoundsPortion.Icon);
            var menu = list.ContextMenuStrip;
            var point = new Point(icon.Left + icon.Width / 2, icon.Top + icon.Height / 2);
            var screen = list.PointToScreen(point);
            FrameQa.SendMessage(list.Handle, 0x007B, list.Handle, new IntPtr((screen.X & 65535) | (screen.Y << 16)));
            Require(menu.Visible && list.SelectedItems.Count == 2, "Right click preserves multiple selected entries (menu " +
                menu.Visible + ", selection " + list.SelectedItems.Count + ", hit " + list.GetItemAt(point.X, point.Y) + ")");
            var move = (ToolStripMenuItem)menu.Items[0];
            move.DropDownItems.Cast<ToolStripItem>().Single(choice => choice.Tag == b).PerformClick();
            menu.Close();
            Require(b.Paths.Count == 2 && a.Paths.Count == 1 && list.Items.Count == 1, "Moving applies to the selected paths");
            list.Items[0].Selected = true;
            FrameQa.SendMessage(list.Handle, 0x007B, list.Handle, new IntPtr(-1));
            Require(menu.Visible && menu.Items[1].Text == "移出格子", "Keyboard opens actions for selection");
            menu.Items[1].PerformClick();
            Require(a.Paths.Count == 0 && ctx.UnassignedItems(null).Length == 1, "Release restores external item to unclassified");
            menu.Close();
            InteractionChecks.RealClick(form, title.PointToScreen(new Point(15, title.Height / 2)));
            input = FrameQa.Children(form).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == "格子名称");
            input.Text = "关闭时保存";
            form.Close();
            Require(a.Name == "关闭时保存", "Closing the panel saves its focused name editor");
        }
        File.WriteAllText(Path.Combine(directory,"collection-actions.txt"),"PASS inline name, footer, multiple selection, pointer and keyboard menus, release");
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
