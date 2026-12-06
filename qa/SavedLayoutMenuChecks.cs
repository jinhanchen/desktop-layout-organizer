using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static partial class SavedLayoutMenuChecks
{
    private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int control);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr desktop, int type, StringBuilder text, int bytes, out int needed);
    private static readonly List<string> checks = new List<string>();
    private static string report;

    [STAThread]
    private static int Main(string[] args)
    {
        report = Path.Combine(args[0], args[1] + ".txt");
        try
        {
            int needed;
            var name = new StringBuilder(256);
            Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out needed)
                && name.ToString().StartsWith("GalleryQa"), "running on a private QA desktop");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run(Path.Combine(args[0], args[1] + ".xml"));
            VerifyLayoutCards(args[0]);
            checks.Add("PASS saved layout menu");
            return 0;
        }
        catch (Exception error) { checks.Add(error.ToString()); return 1; }
        finally { File.WriteAllLines(report, checks, Encoding.UTF8); }
    }

    private sealed class MenuDisplays : IWindowsDisplays
    {
        public List<SavedScreen> Read()
        {
            return Platform.ReadTopology().Displays.Select(d => new SavedScreen { Id = d.Id, Name = d.Id,
                X = d.Bounds.X, Y = d.Bounds.Y, Width = d.Bounds.Width, Height = d.Bounds.Height, Primary = d.Primary,
                Dpi = d.Dpi, WorkX = d.Work.X, WorkY = d.Work.Y, WorkWidth = d.Work.Width, WorkHeight = d.Work.Height }).ToList();
        }
        public void Validate(List<SavedScreen> screens) { ScreenSnapshots.CheckScreens(screens); }
        public void Apply(List<SavedScreen> screens) { throw new InvalidOperationException("Menu fixtures must not change display modes."); }
    }

    private static void Run(string xml)
    {
        var data = new OrganizerData { Groups = { new Group { Id = "fixture-desktop", Name = "测试格子" } } };
        for (int i = 1; i <= 5; i++)
            data.NamedLayouts.Insert(0, new NamedLayout { Name = "方案 " + i, Page = i,
                Positions = { new Position { GroupId = "fixture", Icon = 24 + i } } });
        var file = new DataFile(xml);
        file.Save(data);
        Check(File.Exists(xml), "saved the synthetic fixture");
        // Starting with no file keeps Explorer integration off. Subsequent writes go only to the fixture.
        using (var organizer = new Organizer(null, data, null, true, new MenuDisplays()))
        using (var form = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
        {
            Field("file").SetValue(organizer, file);
            ((Timer)Field("timer").GetValue(organizer)).Stop();
            Check(!form.IsDisposed, "created the settings form");
            form.Show();
            var nav = Children(form).OfType<Button>().Single(button => button.AccessibleName == "布局");
            nav.PerformClick();
            var list = Children(form).OfType<ListBox>().Single(item => item.AccessibleName == "已保存的布局");
            var menu = list.ContextMenuStrip;
            Application.DoEvents();
            Check(list.Items.Count == 5 && menu != null, "loaded the fixture in the layouts page");
            list.SelectedIndex = 3;
            RightClick(list, new Point(12, list.GetItemRectangle(1).Top + 5));
            Check(menu.Visible && list.SelectedIndex == 1, "right click targets the row under the pointer");
            Click(menu, "下移");
            Check(list.SelectedIndex == 2 && list.SelectedItem.ToString() == "方案 4" &&
                data.NamedLayouts.Take(4).Select(item => item.Name).SequenceEqual(new[] { "方案 5", "方案 4", "方案 3", "方案 2" }),
                "moving keeps selection and the four recent saves");
            typeof(Organizer).GetMethod("UpdateNamedLayoutMenu", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(organizer, null);
            var recent = (ToolStripMenuItem)Field("recentLayouts").GetValue(organizer);
            Check(recent.DropDownItems.Cast<ToolStripItem>().Take(4).Select(item => item.Text).SequenceEqual(
                new[] { "方案 5", "方案 4", "方案 3", "方案 2" }), "tray still shows the newest four in save order");
            list.Focus();
            PostMessage(list.Handle, 0x100, new IntPtr((int)Keys.Apps), IntPtr.Zero);
            PostMessage(list.Handle, 0x101, new IntPtr((int)Keys.Apps), new IntPtr(unchecked((int)0xc0000001)));
            Application.DoEvents();
            Check(menu.Visible, "keyboard Menu key opens actions for the selected row");
            Click(menu, "创建副本");
            var copy = data.FindNamedLayout("方案 4 副本");
            var source = data.FindNamedLayout("方案 4");
            Check(list.SelectedIndex == 3 && list.SelectedItem.ToString() == copy.Name &&
                copy.Positions[0] != source.Positions[0] && copy.Page == source.Page,
                "creating a copy selects the independent snapshot beside its source");
            RightClick(list, new Point(12, list.GetItemRectangle(list.Items.Count - 1).Bottom + 6));
            Check(!menu.Visible && list.SelectedIndex == 3, "right click below the last row leaves the menu closed");
            list.SelectedIndex = -1;
            SendMessage(list.Handle, 0x7b, list.Handle, new IntPtr(-1));
            Check(!menu.Visible, "keyboard menu requires a selected layout");
            list.SelectedIndex = 0;
            var originalKeys = new byte[256];
            if (!GetKeyboardState(originalKeys)) throw new Exception("Could not read QA keyboard state.");
            var shifted = (byte[])originalKeys.Clone();
            shifted[(int)Keys.ShiftKey] |= 128;
            try
            {
                if (!SetKeyboardState(shifted)) throw new Exception("Could not set QA keyboard state.");
                PostMessage(list.Handle, 0x100, new IntPtr((int)Keys.F10), IntPtr.Zero);
                PostMessage(list.Handle, 0x101, new IntPtr((int)Keys.F10), new IntPtr(unchecked((int)0xc0000001)));
                Application.DoEvents();
            }
            finally { SetKeyboardState(originalKeys); }
            Check(menu.Visible, "Shift+F10 opens the selected row menu");
            Check(!Item(menu, "上移").Enabled && Item(menu, "下移").Enabled, "first row disables moving up");
            menu.Close();
            OpenRow(list, list.Items.Count - 1);
            Check(Item(menu, "上移").Enabled && !Item(menu, "下移").Enabled, "last row disables moving down");
            menu.Close();
            OpenRow(list, 3);
            WithDialog("重命名布局", delegate(IntPtr dialog) {
                var prompt = Application.OpenForms.Cast<Form>().Single(window => window.Handle == dialog);
                prompt.Controls.OfType<TextBox>().Single().Text = "  我的副本  ";
                ((Button)prompt.AcceptButton).PerformClick();
            }, () => Click(menu, "重命名…"));
            copy = data.FindNamedLayout("我的副本");
            Check(copy != null && list.SelectedItem.ToString() == copy.Name && list.SelectedIndex == 3,
                "renaming trims whitespace and preserves selection and position");
            OpenRow(list, 3);
            WithDialog("更新已保存布局", dialog => Answer(dialog, 2), () => Click(menu, "用当前桌面更新此布局…"));
            Check(copy == data.FindNamedLayout(copy.Name) && copy.Page == 4, "cancel keeps the prior snapshot");
            OpenRow(list, 3);
            WithDialog("更新已保存布局", delegate(IntPtr dialog) {
                Field("displayEvent").SetValue(organizer, 1);
                Answer(dialog, 1);
            }, () => Click(menu, "用当前桌面更新此布局…"));
            Field("displayEvent").SetValue(organizer, 0);
            Check(copy == data.FindNamedLayout(copy.Name) && copy.Page == 4, "a display change during confirmation prevents capture");
            OpenRow(list, 3);
            WithDialog("更新已保存布局", dialog => Answer(dialog, 1), () => Click(menu, "用当前桌面更新此布局…"));
            Check(data.NamedLayouts[0].Name == copy.Name && data.NamedLayouts[0].Page == 0 &&
                data.NamedLayouts[0].Positions.Single().GroupId == "fixture-desktop" && list.SelectedIndex == 3 &&
                source.Page == 4 && source.Positions.Count == 1,
                "confirmed update captures the current page and positions for the selected snapshot only");
            var before = data.NamedLayouts;
            var beforeOrder = data.NamedLayoutOrder;
            string xmlBefore = File.ReadAllText(xml);
            Field("file").SetValue(organizer, new DataFile(Path.Combine(xml, "unwritable.xml")));
            var previousPositions = data.Profiles.Single().Positions;
            OpenRow(list, 3);
            Click(menu, "恢复此布局");
            Check(data.Profiles.Single().Positions == previousPositions && xmlBefore == File.ReadAllText(xml) &&
                Children(form).OfType<Label>().Any(label => label.Text.Contains("切换失败")),
                "a failed switch rolls back the active profile and shows the failure on the card page");
            OpenRow(list, 3);
            WithDialog("布局保存失败", dialog => Answer(dialog, 1), () =>
                WithDialog("更新已保存布局", dialog => Answer(dialog, 1), () => Click(menu, "用当前桌面更新此布局…")));
            Check(data.Profiles.Single().Positions == previousPositions && data.NamedLayouts == before &&
                data.NamedLayoutOrder == beforeOrder, "a failed snapshot update rolls back both the profile and saved layout");
            OpenRow(list, 3);
            WithDialog("布局保存失败", dialog => Answer(dialog, 1), () => Click(menu, "创建副本"));
            Field("file").SetValue(organizer, file);
            Check(data.NamedLayouts == before && data.NamedLayoutOrder == beforeOrder &&
                xmlBefore == File.ReadAllText(xml) && list.SelectedIndex == 3 && list.SelectedItem.ToString() == copy.Name,
                "a failed save restores the original in-memory records, selection, manual order and disk state");
            var reloaded = file.Load();
            Check(reloaded.OrderedNamedLayouts().Select(item => item.Name).SequenceEqual(
                list.Items.Cast<object>().Select(item => item.ToString())) &&
                reloaded.NamedLayouts.Select(item => item.Name).SequenceEqual(data.NamedLayouts.Select(item => item.Name)),
                "manual order and chronological order survive reloading the fixture");
        }
    }

    private static FieldInfo Field(string name)
    {
        return typeof(Organizer).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
    }

    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    private static void RightClick(ListBox list, Point point)
    {
        var packed = new IntPtr((point.X & 65535) | (point.Y << 16));
        PostMessage(list.Handle, 0x204, new IntPtr(2), packed);
        PostMessage(list.Handle, 0x205, IntPtr.Zero, packed);
        Application.DoEvents();
    }

    private static void OpenRow(ListBox list, int index)
    {
        list.SelectedIndex = index;
        SendMessage(list.Handle, 0x7b, list.Handle, new IntPtr(-1));
        if (!list.ContextMenuStrip.Visible) throw new Exception("Expected layout context menu.");
    }

    private static ToolStripItem Item(ContextMenuStrip menu, string name)
    {
        return menu.Items.Cast<ToolStripItem>().Single(item => item.Text == name);
    }

    private static void Click(ContextMenuStrip menu, string name)
    {
        menu.Close();
        Item(menu, name).PerformClick();
        Application.DoEvents();
    }

    private static void Answer(IntPtr dialog, int command)
    {
        IntPtr button = GetDlgItem(dialog, command);
        if (button != IntPtr.Zero) PostMessage(button, 0xf5, IntPtr.Zero, IntPtr.Zero);
        else PostMessage(dialog, 0x10, IntPtr.Zero, IntPtr.Zero);
    }

    private static void WithDialog(string title, Action<IntPtr> answer, Action open)
    {
        bool seen = false;
        using (var timer = new Timer { Interval = 20 })
        {
            timer.Tick += delegate {
                EnumThreadWindows(GetCurrentThreadId(), delegate(IntPtr handle, IntPtr ignored) {
                    var text = new StringBuilder(256);
                    GetWindowText(handle, text, text.Capacity);
                    if (text.ToString() != title) return true;
                    timer.Stop();
                    seen = true;
                    answer(handle);
                    return false;
                }, IntPtr.Zero);
            };
            timer.Start();
            open();
        }
        Check(seen, "displayed dialog " + title);
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
        checks.Add("PASS " + detail);
        File.WriteAllLines(report, checks, Encoding.UTF8);
    }
}
