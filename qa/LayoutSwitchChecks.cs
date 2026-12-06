using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class LayoutSwitchChecks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int left, top, right, bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int bytes, out int needed);
    private static readonly List<string> log = new List<string>();
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    [STAThread]
    private static int Main(string[] args)
    {
        string path = Path.Combine(args[0], args[1]);
        try
        {
            var name = new StringBuilder(256);
            int needed;
            if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out needed) ||
                !name.ToString().StartsWith("GalleryQa", StringComparison.Ordinal))
                throw new InvalidOperationException("Run on a private QA desktop.");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run(path + ".xml");
            CheckPagePersistence(path + ".pages.xml");
            string geometryFile = path + ".geometry.xml";
            if (File.Exists(geometryFile)) CheckRecordedGeometry(geometryFile);
            return log.Any(line => line.StartsWith("FAIL")) ? 1 : 0;
        }
        catch (Exception error) { log.Add("FAIL " + error); return 1; }
        finally { File.WriteAllLines(path + ".txt", log, Encoding.UTF8); }
    }

    private static void Run(string path)
    {
        var topology = Platform.ReadTopology();
        Display screen = topology.Displays.First();
        var a = new NamedLayout { Name = "Connected", Positions = {
            Tile("left", screen.Id, 28, 32), Tile("right", screen.Id, 212, 32) } };
        const string offlineId = "QA-unplugged-monitor";
        var b = new NamedLayout { Name = "Disconnected", Positions = {
            Tile("left", offlineId, 62, 188), Tile("right", offlineId, 246, 188) } };
        // The missing screen comes first. It must not displace a still-connected group's saved slot.
        var mixed = new NamedLayout { Name = "Mixed", Positions = {
            Tile("left", offlineId, 44, 82), Tile("right", screen.Id, 44, 82) } };
        var data = new OrganizerData { Groups = { new Group { Id = "left" }, new Group { Id = "right" } },
            NamedLayouts = { a, b, mixed } };
        data.Profiles.Add(new Profile { Key = topology.ProfileKey, Positions = a.Positions.Select(pos => pos.Copy()).ToList() });
        var file = new DataFile(path);
        file.Save(data);
        var original = file.Load().NamedLayouts[1].Positions;
        using (var organizer = new Organizer(null, data, null, true))
        using (var panel = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
        {
            // No Explorer services are created when Organizer is constructed with a null file.
            ((Timer)Field("timer").GetValue(organizer)).Stop();
            Field("file").SetValue(organizer, file);
            Field("manager").SetValue(organizer, panel);
            panel.Show();
            Children(panel).OfType<Button>().Single(button => button.AccessibleName == "布局").PerformClick();
            Application.DoEvents();
            var list = Children(panel).OfType<ListBox>().Single(control => control.AccessibleName == "已保存的布局");
            var restore = Children(panel).OfType<Button>().Single(button => button.Text.StartsWith("恢复选中布局"));
            ExpectGeometry(organizer, a, screen, "initial connected layout");

            ClickCard(list, 1, false);
            ExpectGeometry(organizer, b, screen, "single click on offline layout");
            ClickCard(list, 0, false);
            ExpectGeometry(organizer, a, screen, "single click back to connected layout");

            string before = File.ReadAllText(path);
            ClickCard(list, 1, true);
            ExpectGeometry(organizer, b, screen, "double click on offline layout");
            Check(before != File.ReadAllText(path) && File.Exists(path + ".bak") && before == File.ReadAllText(path + ".bak"),
                "the double click writes the changed layout exactly once");

            DateTime sentinel = new DateTime(2002, 2, 2, 2, 2, 2, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, sentinel);
            var arrangeBefore = Windows(organizer);
            Point target = CardPoint(list, 0);
            Point desktopTarget = list.PointToScreen(target);
            SendMessage(list.Handle, 0x7b, list.Handle, Packed(desktopTarget));
            Check(list.ContextMenuStrip.Visible && list.SelectedIndex == 0, "right click targets the connected card");
            list.ContextMenuStrip.Close();
            Point gap = new Point(15, list.GetItemRectangle(1).Bottom - 2);
            Mouse(list, gap, false);
            var afterGap = Windows(organizer);
            Check(list.SelectedIndex == 0 && File.GetLastWriteTimeUtc(path) == sentinel &&
                arrangeBefore.All(pair => afterGap[pair.Key] == pair.Value),
                "right click and clicking the gap leave saved data and HWND rectangles unchanged");

            restore.PerformClick();
            ExpectGeometry(organizer, a, screen, "restore button for connected layout");
            list.Focus();
            Key(list, Keys.Down);
            Check(list.SelectedIndex == 1, "keyboard Down selects the offline card");
            ExpectGeometry(organizer, a, screen, "keyboard selection alone");
            Key(list, Keys.Enter);
            ExpectGeometry(organizer, b, screen, "keyboard Enter on offline layout");

            var tray = (ContextMenuStrip)Field("trayMenu").GetValue(organizer);
            tray.Show(panel, new Point(2, 2));
            var recent = (ToolStripMenuItem)Field("recentLayouts").GetValue(organizer);
            var trayItems = recent.DropDownItems.Cast<ToolStripItem>().ToArray();
            tray.Close();
            trayItems.Single(item => item.Text == a.Name).PerformClick();
            ExpectGeometry(organizer, a, screen, "tray switches back to connected layout");
            trayItems.Single(item => item.Text == mixed.Name).PerformClick();
            var actual = Windows(organizer);
            Check(actual["right"] == Expected(mixed.Positions[1], screen) && !actual["right"].IntersectsWith(actual["left"]),
                "a connected screen keeps its exact slot when a remapped group competes for it");
            trayItems.Single(item => item.Text == b.Name).PerformClick();
            ExpectGeometry(organizer, b, screen, "tray restores offline layout again");
        }
        var reloaded = file.Load();
        var positions = reloaded.NamedLayouts[1].Positions;
        Check(positions.Count == original.Count && positions.Zip(original, (p, q) => p.GroupId == q.GroupId &&
            p.MonitorId == q.MonitorId && p.X == q.X && p.Y == q.Y && p.Width == q.Width &&
            p.Height == q.Height && p.Page == q.Page && p.Collapsed == q.Collapsed && p.Icon == q.Icon).All(same => same),
            "restoring on another screen leaves the original saved layout intact");
        using (var restarted = new Organizer(null, reloaded, null, true))
            ExpectGeometry(restarted, b, screen, "restart with the last restored layout");
    }

    private static FieldInfo Field(string name) { return typeof(Organizer).GetField(name, PrivateInstance); }

    private static void CheckPagePersistence(string path)
    {
        var topology = Platform.ReadTopology();
        string screen = topology.Displays.First().Id;
        var first = Tile("first-page", screen, 30, 40);
        var second = Tile("second-page", screen, 72, 84);
        second.Page = 1;
        var saved = new NamedLayout { Name = "Second page", Page = 1, Positions = { first, second } };
        var data = new OrganizerData { Groups = { new Group { Id = first.GroupId }, new Group { Id = second.GroupId } },
            NamedLayouts = { saved }, Profiles = { new Profile { Key = topology.ProfileKey, Positions = {
                first.Copy(), second.Copy() } } } };
        var file = new DataFile(path);
        file.Save(data);
        using (var organizer = new Organizer(null, data, null, true))
        {
            Field("file").SetValue(organizer, file);
            Check(Windows(organizer).Keys.SequenceEqual(new[] { first.GroupId }), "two-page fixture starts on page one");
            organizer.RestoreLayout(saved);
            Check(Windows(organizer).Keys.SequenceEqual(new[] { second.GroupId }), "saved layout switches to page two");
        }
        var fromDisk = file.Load();
        using (var restarted = new Organizer(null, fromDisk, null, true))
        {
            Field("file").SetValue(restarted, file);
            Check(Windows(restarted).Keys.SequenceEqual(new[] { second.GroupId }), "page two remains visible after restart");
            // Start from page two even if the startup assertion failed, so the tray case tests an actual switch.
            restarted.RestoreLayout(fromDisk.NamedLayouts.Single());
            var pages = (ToolStripMenuItem)Field("pages").GetValue(restarted);
            Check(pages.DropDownItems.Count == 2, "tray offers both layout pages");
            pages.DropDownItems[0].PerformClick();
            Check(Windows(restarted).Keys.SequenceEqual(new[] { first.GroupId }), "tray switches from page two to page one");
        }
        using (var restarted = new Organizer(null, file.Load(), null, true))
            Check(Windows(restarted).Keys.SequenceEqual(new[] { first.GroupId }), "tray-selected page one remains visible after restart");
    }

    private static void CheckRecordedGeometry(string path)
    {
        var data = new DataFile(path).Load();
        var topology = Platform.ReadTopology();
        var displays = topology.Displays.Select(display => display.Work.Width + "x" + display.Work.Height + "@" + display.Dpi);
        log.Add("Recorded geometry fixture, current work areas in pixels and DPI: " + string.Join(", ", displays));
        foreach (var snapshot in data.NamedLayouts)
        {
            int connected = snapshot.Positions.Count(pos => topology.Displays.Any(display => display.Id == pos.MonitorId));
            log.Add(snapshot.Name + ": " + snapshot.Positions.Count + " saved groups, " + connected +
                " with their saved monitor connected");
        }
        using (var organizer = new Organizer(null, data, null, true))
        using (var panel = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
        {
            ((Timer)Field("timer").GetValue(organizer)).Stop();
            Field("manager").SetValue(organizer, panel);
            panel.Show();
            Children(panel).OfType<Button>().Single(button => button.AccessibleName == "布局").PerformClick();
            Application.DoEvents();
            var list = Children(panel).OfType<ListBox>().Single(control => control.AccessibleName == "已保存的布局");
            ClickCard(list, 0, false);
            var first = Windows(organizer);
            ClickCard(list, 1, false);
            var second = Windows(organizer);
            ClickCard(list, 0, false);
            var again = Windows(organizer);
            int common = first.Keys.Intersect(second.Keys).Count();
            int moved = first.Keys.Intersect(second.Keys).Count(key => first[key] != second[key]);
            int identical = first.Keys.Intersect(again.Keys).Count(key => first[key] == again[key]);
            Check(moved > 0, "recorded layouts A to B: " + moved + "/" + common +
                " common HWND rectangles changed; visible groups A/B: " + first.Count + "/" + second.Count);
            Check(first.Count > 0 && identical == first.Count && identical == again.Count,
                "recorded layouts B to A: " + identical + "/" + first.Count + " original HWND rectangles restored");
        }
    }
    private static Position Tile(string id, string screen, int x, int y)
    {
        return new Position { GroupId = id, MonitorId = screen, X = x, Y = y, Width = 150, Height = 150 };
    }

    private static Dictionary<string, Rectangle> Windows(Organizer organizer)
    {
        var windows = (IEnumerable<GroupWindow>)Field("windows").GetValue(organizer);
        return windows.ToDictionary(form => form.Group.Id, form => {
            NativeRect rect;
            if (!form.IsHandleCreated || !IsWindowVisible(form.Handle) || !GetWindowRect(form.Handle, out rect))
                throw new InvalidOperationException("Expected a visible HWND for " + form.Group.Id);
            return Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
        });
    }

    private static Rectangle Expected(Position position, Display screen)
    {
        return new Rectangle(screen.Work.Left + screen.Pixels(position.X), screen.Work.Top + screen.Pixels(position.Y),
            screen.Pixels(position.Width), screen.Pixels(position.Height));
    }

    private static void ExpectGeometry(Organizer organizer, NamedLayout layout, Display screen, string operation)
    {
        var actual = Windows(organizer);
        foreach (var pos in layout.Positions)
        {
            var expected = Expected(pos, screen);
            Check(actual[pos.GroupId] == expected, operation + " / " + pos.GroupId +
                " expected " + expected + ", HWND " + actual[pos.GroupId]);
        }
    }

    private static Point CardPoint(ListBox list, int index)
    {
        var row = list.GetItemRectangle(index);
        return new Point(row.X + 20, row.Y + row.Height / 2);
    }

    private static void ClickCard(ListBox list, int index, bool twice) { Mouse(list, CardPoint(list, index), twice); }
    private static IntPtr Packed(Point point) { return new IntPtr((point.X & 65535) | point.Y << 16); }
    private static void Mouse(ListBox list, Point point, bool twice)
    {
        var packed = Packed(point);
        SendMessage(list.Handle, 0x0201, new IntPtr(1), packed);
        SendMessage(list.Handle, 0x0202, IntPtr.Zero, packed);
        if (twice)
        {
            SendMessage(list.Handle, 0x0203, new IntPtr(1), packed);
            SendMessage(list.Handle, 0x0202, IntPtr.Zero, packed);
        }
        Application.DoEvents();
    }

    private static void Key(ListBox list, Keys key)
    {
        PostMessage(list.Handle, 0x100, new IntPtr((int)key), new IntPtr(1));
        PostMessage(list.Handle, 0x101, new IntPtr((int)key), new IntPtr(unchecked((int)0xc0000001)));
        Application.DoEvents();
    }

    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            yield return control;
            foreach (var child in Children(control)) yield return child;
        }
    }

    private static void Check(bool condition, string detail) { log.Add((condition ? "PASS " : "FAIL ") + detail); }
}
