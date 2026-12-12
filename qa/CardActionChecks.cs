using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class CardActionChecks
{
    private const BindingFlags PrivateField = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(string output)
    {
        var report = new List<string>();
        Action<bool, string> check = delegate(bool passed, string message) {
            report.Add((passed ? "PASS " : "FAIL ") + message);
            if (!passed) throw new InvalidOperationException(message);
        };
        try
        {
            var data = new OrganizerData();
            for (int i = 0; i < 21; i++)
                data.Groups.Add(new Group { Id = "card-" + i, Name = "卡片测试 " + i,
                    AccentColor = i % 2 == 0 ? "#114455" : "" });
            var file = new DataFile(Path.Combine(output, "card-action-fixture.xml"));
            file.Save(data);
            // Construct in test mode before attaching the private fixture for persistence checks.
            using (var organizer = new Organizer(null, data, null, true))
            using (var form = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0],
                null, false, false, delegate { throw new InvalidOperationException("Unexpected item launch"); }))
            {
                typeof(Organizer).GetField("file", PrivateField).SetValue(organizer, file);
                typeof(Organizer).GetField("manager", PrivateField).SetValue(organizer, form);
                ((Timer)typeof(Organizer).GetField("timer", PrivateField).GetValue(organizer)).Stop();
                form.Show();
                FrameQa.Children(form).OfType<Button>().Single(c => c.AccessibleName == "格子管理").PerformClick();
                Application.DoEvents();
                var view = FrameQa.Children(form).OfType<ScrollableControl>().Single(c => c.AccessibleName == "全部格子和项目");
                view.AutoScrollPosition = new Point(0, view.AutoScrollMinSize.Height);
                Application.DoEvents();

                var last = data.Groups.Last();
                var editor = EditName(view, last);
                var title = Find(view, last, "重命名").Bounds;
                var input = editor.RectangleToScreen(editor.ClientRectangle);
                check(view.AutoScrollPosition.Y < 0 && input.Top >= title.Top - 4 && input.Top <= title.Bottom &&
                    Math.Abs(input.Left - title.Left) < 5 && editor.Width > title.Width, "scrolled card has an editor over its name");
                check(view.AccessibilityObject.GetFocused().Name == "格子名称", "the focused text box is accessible");
                editor.Text = "失焦已保存";
                view.Focus();
                Application.DoEvents();
                check(last.Name == "失焦已保存" && file.Load().Groups.Last().Name == last.Name, "blur persists the new name");
                editor = EditName(view, last);
                editor.Text = "放弃";
                SendKey(editor, Keys.Escape);
                check(last.Name == "失焦已保存" && !FrameQa.Children(view).OfType<TextBox>().Any(), "Escape cancels the edit");
                editor = EditName(view, last);
                editor.Text = "回车已保存";
                SendKey(editor, Keys.Enter);
                check(last.Name == "回车已保存" && file.Load().Groups.Last().Name == last.Name, "Enter persists the new name");

                foreach (int index in new[] { 20, 19 })
                {
                    var group = data.Groups[index];
                    string originalColor = group.AccentColor;
                    Find(view, group, "更换图标").DoDefaultAction();
                    Application.DoEvents();
                    var menu = (ContextMenuStrip)view.GetType().GetField("symbolMenu", PrivateField).GetValue(view);
                    check(menu.Visible && menu.Items.Count == 15 && menu.Items[0].Text == "自动" &&
                        menu.Items.Cast<ToolStripMenuItem>().All(m => m.Image != null),
                        "automatic and fourteen manual icons are available on card " + index);
                    menu.Items.Cast<ToolStripMenuItem>().Single(m => m.Text == "星标").PerformClick();
                    menu.Close();
                    Application.DoEvents();
                    var saved = file.Load().Groups[index];
                    check(group.Symbol == "star" && saved.Symbol == "star" && group.AccentColor == originalColor &&
                        saved.AccentColor == originalColor, "saving a symbol keeps the original color on card " + index);
                }
                foreach (var size in new[] { form.MinimumSize, new Size(1000, 700) })
                {
                    form.Size = size;
                    Application.DoEvents();
                    var appearance = Find(view, last, "格子外观").Bounds;
                    var edit = Find(view, last, "编辑").Bounds;
                    var delete = Find(view, last, "删除格子").Bounds;
                    var viewport = view.RectangleToScreen(view.ClientRectangle);
                    check(appearance.Left >= viewport.Left && appearance.Right <= edit.Left && edit.Right <= delete.Left &&
                        delete.Right <= viewport.Right && appearance.Top == edit.Top && edit.Top == delete.Top &&
                        !view.HorizontalScroll.Visible, "appearance, edit and delete fit in order at width " + size.Width);
                }
                Find(view, data.Groups[0], "编辑").DoDefaultAction();
                Application.DoEvents();
                check(FrameQa.Children(form).Any(c => c.Visible && c.AccessibleName == "搜索项目"), "Edit opens the group detail page");
            }
        }
        finally { File.WriteAllLines(Path.Combine(output, "card-action-checks.txt"), report); }
    }

    private static AccessibleObject Find(Control view, Group group, string action)
    {
        var accessible = view.AccessibilityObject;
        return Enumerable.Range(0, accessible.GetChildCount()).Select(accessible.GetChild)
            .Single(child => child.Name == action + "「" + group.Name + "」");
    }

    private static TextBox EditName(Control view, Group group)
    {
        var title = Find(view, group, "重命名").Bounds;
        var point = view.PointToClient(new Point(title.X + title.Width / 2, title.Y + title.Height / 2));
        var packed = new IntPtr((point.X & 0xffff) | (point.Y << 16));
        FrameQa.SendMessage(view.Handle, 0x201, new IntPtr(1), packed);
        FrameQa.SendMessage(view.Handle, 0x202, IntPtr.Zero, packed);
        Application.DoEvents();
        return FrameQa.Children(view).OfType<TextBox>().Single();
    }

    private static void SendKey(TextBox editor, Keys key)
    {
        FrameQa.SendMessage(editor.Handle, 0x100, new IntPtr((int)key), IntPtr.Zero);
        Application.DoEvents();
    }
}
