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

internal static class ManagerDpiChecks
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr w, int m, IntPtr wp, ref Rect lp);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int type, StringBuilder b, int bytes, out int needed);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int X, Y, R, B; }
    private static readonly List<string> report = new List<string>();
    private static bool failed;
    private static FieldInfo Field(object target, string field) { return target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance); }
    private static void Assert(bool ok, string detail) { report.Add((ok ? "PASS " : "FAIL ") + detail); failed |= !ok; }
    [STAThread] private static int Main(string[] args)
    {
        try
        {
            int needed;
            var desk = new StringBuilder(256);
            if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 512, out needed) || !desk.ToString().StartsWith("GalleryQa"))
                throw new Exception("Private desktop required.");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var group = new Group { Id = "fixture", Name = "测试格子" };
            var data = new OrganizerData { Groups = { group }, NamedLayouts = { new NamedLayout { Name = "测试布局", Positions = {
                new Position { GroupId = "fixture", MonitorId = "test", X = 25, Y = 40, Width = 220, Height = 140 } } } } };
            using (var context = new Organizer(null, data, null, true))
            using (var form = new SettingsWindow(context, data.Groups, () => new DesktopView.DesktopItem[0], null, true, false))
            {
                ((Timer)Field(context, "timer").GetValue(context)).Stop();
                form.Show();
                var nav = (FlowLayoutPanel)Field(form, "navigation").GetValue(form);
                nav.Controls.OfType<Button>().Single(b => b.AccessibleName == "布局").PerformClick();
                int start = (int)GetDpiForWindow(form.Handle);
                Assert((int)Field(form, "scaleDpi").GetValue(form) == start, "startup DPI agrees with the native window: " + start);
                var initial = Measure(form, start, args[0], "startup", false);
                Assert(Math.Abs(initial[0] - 30 * start / 96.0) <= 2, "first frame title height " + initial[0]);
                var baseline = Measure(form, 96, args[0], "96");
                var large = Measure(form, 144, args[0], "144");
                var back = Measure(form, 96, args[0], "96-return");
                foreach (int dpi in new[] { 96, 120, 144 })
                {
                    Switch(form, dpi);
                    CheckCaptionGeometry(form, dpi);
                }
                for (int i = 0; i < 4; ++i)
                {
                    var names = new[] { "page title glyph", "layout card title glyph", "layout card summary glyph", "card pitch" };
                    Assert(Math.Abs(large[i] - baseline[i] * 1.5) <= 2 && large[i] > baseline[i],
                        names[i] + " at 96/144 = " + baseline[i] + "/" + large[i]);
                    Assert(Math.Abs(baseline[i] - back[i]) <= 1, names[i] + " returned to " + back[i] + "px");
                }
                for (int i = 0; i < 3; ++i) { Switch(form, 120); Switch(form, 144); Switch(form, 96); }
                Assert(nav.Controls[0].Height == 44 && nav.Controls[0].Margin.Bottom == 5 && nav.Padding.Left == 0,
                    "navigation row height and margin survive repeated fractional DPI transitions: " + nav.Controls[0].Height + "/" + nav.Controls[0].Margin.Bottom);
                CheckPhysicalTransitions(form, context, data, args[0]);
                CheckOtherPages(form, nav, group);
            }
        }
        catch (Exception error) { report.Add(error.ToString()); failed = true; }
        File.WriteAllLines(Path.Combine(args[0], args[1] + ".txt"), report, Encoding.UTF8);
        return failed ? 1 : 0;
    }

    private static void CheckCaptionGeometry(Form form, int dpi)
    {
        var controls = Descendants(form).ToList();
        var logo = controls.Single(c => c.AccessibleName == "多屏桌面整理器");
        var buttons = new[] { "最小化", "最大化", "关闭" }.Select(name =>
            controls.OfType<Button>().Single(b => b.AccessibleName == name)).ToArray();
        var boxes = buttons.Select(b => b.RectangleToScreen(b.ClientRectangle)).ToArray();
        var client = form.RectangleToScreen(form.ClientRectangle);
        var brand = logo.RectangleToScreen(logo.ClientRectangle);
        Assert(boxes.All(r => r.Size == boxes[0].Size && Math.Abs((r.Top + r.Bottom) - (brand.Top + brand.Bottom)) <= 2)
            && boxes[0].Right == boxes[1].Left && boxes[1].Right == boxes[2].Left,
            dpi + " DPI caption targets are level with the brand and have equal spacing");
        Assert(boxes[0].Top - client.Top >= 10 * dpi / 96 && client.Right - boxes[2].Right >= 11 * dpi / 96,
            dpi + " DPI caption controls have top and right insets");
        if (!SystemInformation.HighContrast)
            Assert(Math.Abs(client.Top - form.Top) <= 1, dpi + " DPI restored window has no native strip above the material");
    }

    private static void Switch(Form form, int dpi)
    {
        var area = Screen.FromControl(form).WorkingArea;
        var rect = new Rect { X = area.X, Y = area.Y, R = area.X + Math.Min(area.Width, 760 * dpi / 96),
            B = area.Y + Math.Min(area.Height, 540 * dpi / 96) };
        SendMessage(form.Handle, 0x2e0, new IntPtr(dpi | dpi << 16), ref rect);
        form.SetBounds(rect.X, rect.Y, rect.R - rect.X, rect.B - rect.Y);
        Application.DoEvents();
        form.Refresh();
    }

    private static void CheckPhysicalTransitions(Form form, Organizer context, OrganizerData data, string output)
    {
        var displays = new Dictionary<int, Screen>();
        foreach (var display in Screen.AllScreens)
        {
            using (var probe = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(display.Bounds.Left + 40,
                display.Bounds.Top + 40, 120, 100) })
            {
                int actual = (int)GetDpiForWindow(probe.Handle);
                report.Add("Detected monitor " + display.DeviceName + " " + display.Bounds + " DPI " + actual);
                displays[actual] = display;
            }
        }
        if (!displays.ContainsKey(96) || !displays.ContainsKey(144))
        {
            report.Add("SKIP native 96/144 monitor pair unavailable on this machine.");
            return;
        }
        var launch = typeof(SettingsWindow).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .FirstOrDefault(c => c.GetParameters().Length == 8 && c.GetParameters()[2].ParameterType == typeof(Func<DesktopView.DesktopItem[]>) &&
                c.GetParameters()[7].ParameterType == typeof(Screen));
        if (launch != null)
        {
            using (var fresh = (Form)launch.Invoke(new object[] { context, data.Groups,
                (Func<DesktopView.DesktopItem[]>)(() => new DesktopView.DesktopItem[0]), null, true, false, null, displays[144] }))
            {
                fresh.Show();
                ((FlowLayoutPanel)Field(fresh, "navigation").GetValue(fresh)).Controls.OfType<Button>()
                    .Single(b => b.AccessibleName == "布局").PerformClick();
                var metrics = Measure(fresh, 144, output, "startup-144", false);
                Assert(GetDpiForWindow(fresh.Handle) == 144 && metrics[0] >= 44 && metrics[1] >= 28 && metrics[3] == 183 &&
                    ((FlowLayoutPanel)Field(fresh, "navigation").GetValue(fresh)).Controls[0].Height == 66,
                    "cold launch on real 144 DPI output uses matching typography and geometry: " + string.Join("/", metrics));
            }
        }
        foreach (var dpi in new[] { 96, 144, 96 })
        {
            var area = displays[dpi].WorkingArea;
            form.Location = new Point(area.Left + 25, area.Top + 25);
            Application.DoEvents();
            form.Size = new Size(Math.Min(area.Width - 50, 760 * dpi / 96), Math.Min(area.Height - 50, 540 * dpi / 96));
            Application.DoEvents();
            int actual = (int)GetDpiForWindow(form.Handle);
            Assert(actual == dpi && (int)Field(form, "scaleDpi").GetValue(form) == dpi,
                "Windows delivered monitor DPI " + dpi + " after moving the private test window (native " + actual + ")");
            var metrics = Measure(form, dpi, output, "physical-" + dpi, false);
            Assert(Math.Abs(metrics[0] - 30 * dpi / 96.0) <= 2 && Math.Abs(metrics[1] - 20 * dpi / 96.0) <= 2 &&
                Math.Abs(metrics[2] - 11 * dpi / 96.0) <= 2 && metrics[3] == 122 * dpi / 96,
                "physical screen " + dpi + " title/card/summary/pitch = " + string.Join("/", metrics));
        }
        CheckAppearanceDialog(form, data.Groups[0], displays);
    }

    private static void CheckAppearanceDialog(Form manager, Group group, Dictionary<int, Screen> displays)
    {
        string original = group.AccentColor;
        Exception failure = null;
        bool opened = false;
        using (var timer = new Timer { Interval = 30 })
        {
            timer.Tick += delegate {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text.StartsWith("格子外观 · "));
                if (dialog == null) return;
                timer.Stop();
                opened = true;
                try
                {
                    var buttons = Descendants(dialog).OfType<Button>().ToArray();
                    buttons.Single(b => b.AccessibleName == "松绿").PerformClick();
                    var apply = buttons.Single(b => b.Text == "应用");
                    var baseSize = dialog.ClientSize;
                    var title = Descendants(dialog).OfType<Label>().Single(l => l.Text == "格子主题色");
                    foreach (int dpi in new[] { 96, 144, 96 })
                    {
                        var area = displays[dpi].WorkingArea;
                        dialog.Location = new Point(area.Left + 100, area.Top + 80);
                        Application.DoEvents();
                        var rect = new Rectangle(dialog.PointToClient(apply.PointToScreen(Point.Empty)), apply.Size);
                        Assert(GetDpiForWindow(dialog.Handle) == dpi && GetDpiForWindow(manager.Handle) == 96 &&
                            apply.Width == 88 * dpi / 96 && Math.Abs(apply.Font.Size - 12 * dpi / 96.0) < .1 &&
                            Math.Abs(title.Font.Size - 10 * dpi / 72.0) < .1 && dialog.ClientRectangle.Contains(rect) &&
                            Math.Abs(dialog.ClientSize.Width - baseSize.Width * dpi / 96.0) <= 6 &&
                            Math.Abs(dialog.ClientSize.Height - baseSize.Height * dpi / 96.0) <= 6,
                            "independent appearance dialog " + dpi + " DPI: client " + dialog.ClientSize +
                            ", apply " + apply.Size + ", font " + apply.Font.Size);
                        Assert(Descendants(dialog).OfType<Label>().Any(l => l.Text.StartsWith("松绿") && l.Text.Contains("#597166")) && group.AccentColor == original,
                            "moving the appearance dialog preserves its unapplied draft at " + dpi);
                    }
                }
                catch (Exception error) { failure = error; }
                finally { dialog.DialogResult = DialogResult.Cancel; }
            };
            timer.Start();
            typeof(SettingsWindow).GetMethod("EditGroupAppearance", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(manager, new object[] { group });
        }
        if (failure != null) throw failure;
        Assert(opened && group.AccentColor == original, "cancel retains the original group appearance");
    }

    private static IEnumerable<Control> Descendants(Control c)
    {
        foreach (Control child in c.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void CheckOtherPages(SettingsWindow form, FlowLayoutPanel nav, Group group)
    {
        Switch(form, 144);
        form.Size = form.MinimumSize;
        foreach (string page in new[] { "首页", "格子管理", "外观", "设置" })
        {
            nav.Controls.OfType<Button>().Single(b => b.AccessibleName == page).PerformClick();
            Application.DoEvents();
            var title = (Control)Field(form, "title").GetValue(form);
            Assert(title.Font.Unit == GraphicsUnit.Pixel && Math.Abs(title.Font.Size - 48) < .1f && title.Height >= 48,
                page + " has a 48px heading font and room for it in the narrow high-DPI window");
        }
        var largeImages = (ImageList)Field(form, "largeIcons").GetValue(form);
        var smallImages = (ImageList)Field(form, "icons").GetValue(form);
        Assert(largeImages.ImageSize.Width == 66 && smallImages.ImageSize.Width == 36 &&
            largeImages.Images.Count == smallImages.Images.Count && largeImages.Images.Count > 0,
            "collection icon sizes scale with the font and retain the image indices");
        typeof(SettingsWindow).GetMethod("ShowCollection", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { group });
        typeof(SettingsWindow).GetMethod("BeginDetailRename", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, null);
        Application.DoEvents();
        var edit = Descendants(form).OfType<TextBox>().Single(e => e.AccessibleName == "格子名称");
        Assert(Math.Abs(edit.Font.Size - 48) < .1f, "new collection title editor adopts the current DPI");
        Switch(form, 96);
        var label = (Control)Field(form, "title").GetValue(form);
        Assert(!edit.IsDisposed && edit.Font == label.Font && Math.Abs(edit.Font.Size - 32) < .1f && edit.Width == label.Width,
            "a live editor remains aligned and usable on returning to the other display");
    }

    private static int[] Measure(Form form, int dpi, string output, string label, bool synthetic = true)
    {
        if (synthetic) Switch(form, dpi);
        else { Application.DoEvents(); form.Refresh(); }
        var heading = (Control)Field(form, "title").GetValue(form);
        var list = (ListBox)Field(form, "savedLayouts").GetValue(form);
        using (var map = new Bitmap(form.Width, form.Height))
        using (var g = Graphics.FromImage(map))
        {
            var dc = g.GetHdc();
            try { if (!PrintWindow(form.Handle, dc, 2)) throw new Exception("Cannot capture private window."); }
            finally { g.ReleaseHdc(dc); }
            map.Save(Path.Combine(output, label + ".png"), ImageFormat.Png);
            var titleBox = heading.RectangleToScreen(heading.ClientRectangle);
            titleBox.Offset(-form.Left, -form.Top);
            var row = list.RectangleToScreen(list.GetItemRectangle(0));
            row.Offset(-form.Left, -form.Top);
            var textBox = new Rectangle(row.Left + Math.Min(252 * dpi / 96, row.Width * 38 / 100) + 10 * dpi / 96,
                row.Y + 5 * dpi / 96, Math.Min(180 * dpi / 96, row.Width / 2), row.Height - 18 * dpi / 96);
            var title = Lines(map, titleBox);
            var card = Lines(map, textBox);
            report.Add("Measured ink runs " + label + " title=" + string.Join("/", title) + " card=" + string.Join("/", card));
            if (title.Length != 1 || card.Length < 2) throw new Exception("Missing title or card ink in screenshot.");
            return new[] { title[0], card[0], card[1], list.ItemHeight };
        }
    }

    private static int[] Lines(Bitmap map, Rectangle box)
    {
        var bands = new List<int>();
        int height = 0;
        for (int y = box.Top; y < box.Bottom; ++y)
        {
            int hits = 0;
            for (int x = box.Left; x < box.Right; ++x)
            {
                Color px = map.GetPixel(x, y);
                if (px.R < 118 && px.G < 127 && px.B < 144) hits++;
            }
            if (hits >= 2) height++;
            else if (height > 0) { bands.Add(height); height = 0; }
        }
        if (height > 0) bands.Add(height);
        return bands.ToArray();
    }
}
