using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Xml;

internal static class LayoutAutoSaveChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> results = new List<string>();
    private static Topology topology;
    private static Display display;
    private static DataFile file;
    private static string xml;
    private static string report;
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder name, int bytes, out int needed);
    private delegate bool Visit(IntPtr h, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint tid, Visit callback, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int n);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int command);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect rect);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            report = Path.Combine(args[0], "result.txt");
            int needed;
            var name = new StringBuilder(256);
            Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out needed) &&
                name.ToString().StartsWith("GalleryQa", StringComparison.Ordinal), "running on the private QA desktop");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            topology = Platform.ReadTopology();
            display = topology.Displays.First();
            xml = Path.Combine(args[0], "fixture.xml");
            file = new DataFile(xml);
            Run();
            CheckMigration(args[0], false);
            CheckMigration(args[0], true);
            return 0;
        }
        catch (Exception error) { results.Add("FAIL " + error); return 1; }
        finally { File.WriteAllLines(report, results, Encoding.UTF8); }
    }

    private static void Run()
    {
        var a = Box(35, 40, 220, 190);
        var b = Box(175, 75, 245, 215);
        var moved = Box(88, 100, 220, 190);
        var resized = Box(88, 100, 274, 231);
        var bMoved = Box(90, 70, 245, 215);
        var transient = Box(48, 61, 274, 231);
        var tempSize = Box(48, 61, 237, 201);
        var seed = new OrganizerData { Groups = { new Group { Id = "fixture-grid", Name = "Grid" } } };
        var physical = new PlacedGroup { Group = seed.Groups[0], Display = display, Bounds = a, Icon = 40 };
        seed.SaveProfile(topology.ProfileKey, new[] { physical });
        seed.SaveNamedLayout("A", 0, new[] { physical }, new FixtureDisplays().Read());
        physical.Bounds = b;
        seed.SaveNamedLayout("B", 0, new[] { physical });
        file.Save(seed);
        var oldXml = new XmlDocument { XmlResolver = null };
        oldXml.Load(xml);
        var setting = oldXml.SelectSingleNode("/OrganizerData/AutoSaveLayout");
        if (setting != null) setting.ParentNode.RemoveChild(setting);
        oldXml.Save(xml);

        var data = file.Load();
        using (var app = Start(data))
        {
            Restore(app, data, "A");
            Check(Bounds(app) == a, "restored a full pixel-based template from the legacy configuration");
            Drag(app, moved, ResizeEdge.None);
            Check(Bounds(app) == moved, "FinishDrag moves the real window");
            CheckSaved(file.Load(), "A", moved, 40, false, "legacy XML defaults to auto-saving the active named layout");
            Drag(app, resized, ResizeEdge.Right | ResizeEdge.Bottom);
            app.SetIcon(Placed(app), 52);
            Window(app).ToggleCollapsed();
            Check(Bounds(app).Location == resized.Location && Bounds(app).Height < resized.Height,
                "normal resize, icon and collapse entry points update the visible group");
            CheckSaved(file.Load(), "A", resized, 52, true, "full snapshot persists size, uncollapsed height, icon and collapse");
            CheckSaved(file.Load(), "B", b, 40, false, "editing A preserves B");
            var full = file.Load().FindNamedLayout("A");
            Check(full.HasScreenSnapshot && full.Positions.Single().PixelWidth == resized.Width &&
                full.Positions.Single().PixelHeight == resized.Height &&
                full.Positions.Single().PixelX == resized.X - display.Bounds.X &&
                full.Positions.Single().PixelY == resized.Y - display.Bounds.Y &&
                ScreenSnapshots.SameModes(full.Screens, new FixtureDisplays().Read(), true),
                "auto-save updates physical pixels and preserves the recorded display configuration");
            Restore(app, data, "B");
            Check(Bounds(app) == b && !Placed(app).Collapsed && Placed(app).Icon == 40, "template B restores its own state");
            Drag(app, bMoved, ResizeEdge.None);
            CheckSaved(file.Load(), "B", bMoved, 40, false, "legacy named template B now saves its own edit");
            CheckSaved(file.Load(), "A", resized, 52, true, "editing B does not overwrite A");
            Restore(app, data, "A");
            Check(Placed(app).Collapsed && Placed(app).Icon == 52, "switching back restores A's collapsed state and icon");
            Window(app).ToggleCollapsed();
            Check(Bounds(app) == resized, "expanding restores the full saved window size");
        }

        data = file.Load();
        using (var app = Start(data))
        {
            Check(Bounds(app) == resized && Placed(app).Icon == 52, "restart restores last committed edit");
            Drag(app, transient, ResizeEdge.None);
            CheckSaved(file.Load(), "A", transient, 52, false, "restart retains the identity of the active template for new edits");
            Drag(app, resized, ResizeEdge.None);
            ToggleSetting(app, data, false);
            string disk = File.ReadAllText(xml);
            DateTime stamp = new DateTime(2003, 4, 5, 6, 7, 8, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(xml, stamp);
            Drag(app, transient, ResizeEdge.None);
            Drag(app, tempSize, ResizeEdge.Right | ResizeEdge.Bottom);
            app.SetIcon(Placed(app), 32);
            Window(app).ToggleCollapsed();
            Check(Placed(app).Collapsed && Placed(app).Icon == 32 && Placed(app).Bounds == tempSize &&
                Bounds(app).Location == tempSize.Location, "auto-save off permits temporary move, resize, icon and collapse edits");
            Check(disk == File.ReadAllText(xml) && File.GetLastWriteTimeUtc(xml) == stamp,
                "temporary edits neither replace nor rewrite the configuration file");
            CheckSaved(data, "A", resized, 52, false, "temporary edits keep the in-memory restore point intact");
            app.SetListDisplay(data.Groups.Single(), true);
            Check(file.Load().Groups.Single().ListDisplay, "an independent durable setting still saves");
            CheckSaved(file.Load(), "A", resized, 52, false, "saving another setting does not leak temporary changes into A");
        }

        data = file.Load();
        using (var app = Start(data))
        {
            Check(Bounds(app) == resized && Placed(app).Icon == 52 && !Placed(app).Collapsed,
                "restart discards all temporary edits, even after an unrelated settings write");
            Drag(app, transient, ResizeEdge.None);
            Restore(app, data, "A");
            Check(Bounds(app) == resized, "restoring the already-active template discards its temporary edit");
            Drag(app, transient, ResizeEdge.None);
            Restore(app, data, "B");
            Check(Bounds(app) == bMoved, "restoring B discards temporary edits made to A");
            Restore(app, data, "A");
            Check(Bounds(app) == resized, "returning to A restores its saved baseline");
            Drag(app, transient, ResizeEdge.None);
            app.SetIcon(Placed(app), 36);
            NamedLayout manual = SaveAs(app, "C");
            Check(manual != null && manual.Name == "C", "explicit Save current layout works with auto-save off");
            CheckSaved(file.Load(), "C", transient, 36, false, "explicit save captures temporary geometry and icon");
            CheckSaved(file.Load(), "A", resized, 52, false, "saving as C preserves A's baseline");
            Restore(app, data, "A");
            Drag(app, transient, ResizeEdge.None);
            ToggleSetting(app, data, true);
            Check(Bounds(app) == resized, "re-enabling auto-save restores the durable baseline after a temporary edit");
            CheckSaved(file.Load(), "A", resized, 52, false, "re-enabling does not silently promote a temporary edit");
            string before = File.ReadAllText(xml);
            Directory.CreateDirectory(xml + ".pending");
            try { AcknowledgeSaveError(() => Drag(app, transient, ResizeEdge.None)); }
            finally { Directory.Delete(xml + ".pending"); }
            Check(File.ReadAllText(xml) == before && Bounds(app) == resized,
                "failed auto-save rolls back the dragged window and leaves the on-disk XML intact");
            CheckSaved(data, "A", resized, 52, false, "failed auto-save rolls back the active named layout in memory");
            Drag(app, transient, ResizeEdge.None);
            CheckSaved(file.Load(), "A", transient, 52, false, "the next successful drag saves after rollback");
            CheckSaved(file.Load(), "B", bMoved, 40, false, "retries never alter the other template");
        }
    }

    private static void CheckMigration(string folder, bool duplicate)
    {
        string path = Path.Combine(folder, duplicate ? "ambiguous.xml" : "unique.xml");
        file = new DataFile(path);
        var initial = Box(28, 36, 260, 192);
        var next = Box(81, 61, 260, 192);
        var last = Box(110, 73, 260, 192);
        var seed = new OrganizerData { Groups = { new Group { Id = "same-group", Name = "Grid" } } };
        var placed = new PlacedGroup { Group = seed.Groups[0], Display = display, Bounds = initial, Icon = 40 };
        seed.SaveProfile(topology.ProfileKey, new[] { placed });
        seed.SaveNamedLayout("Original", 0, new[] { placed });
        if (duplicate) seed.SaveNamedLayout("Copy", 0, new[] { placed });
        file.Save(seed);
        var legacy = new XmlDocument { XmlResolver = null };
        legacy.Load(path);
        foreach (XmlNode node in legacy.SelectNodes("//ActiveLayoutName|//ActiveLayoutTopology|/OrganizerData/AutoSaveLayout")
            .Cast<XmlNode>().ToArray()) node.ParentNode.RemoveChild(node);
        legacy.Save(path);
        var data = file.Load();
        using (var app = Start(data))
        {
            Drag(app, next, ResizeEdge.None);
            var saved = file.Load();
            Check(Bounds(app) == next, "legacy active profile can be edited without explicitly restoring a template");
            if (!duplicate)
            {
                CheckSaved(saved, "Original", next, 40, false, "legacy profile's unique geometry match is automatically updated");
                return;
            }
            CheckSaved(saved, "Original", initial, 40, false, "ambiguous legacy match preserves the original template");
            CheckSaved(saved, "Copy", initial, 40, false, "ambiguous legacy match preserves the duplicate template");
            Restore(app, data, "Copy");
            Check(Bounds(app) == initial, "explicitly choosing the duplicate restores its own geometry");
            Drag(app, last, ResizeEdge.None);
            saved = file.Load();
            CheckSaved(saved, "Copy", last, 40, false, "explicitly restored duplicate becomes the unique editing target");
            CheckSaved(saved, "Original", initial, 40, false, "editing the duplicate preserves the original after disambiguation");
        }
    }

    private sealed class FixtureDisplays : IWindowsDisplays
    {
        public List<SavedScreen> Read()
        {
            return topology.Displays.Select(d => new SavedScreen { Id = d.Id, Name = "QA monitor", Primary = d.Primary,
                X = d.Bounds.X, Y = d.Bounds.Y, Width = d.Bounds.Width, Height = d.Bounds.Height, Dpi = d.Dpi,
                WorkX = d.Work.X, WorkY = d.Work.Y, WorkWidth = d.Work.Width, WorkHeight = d.Work.Height }).ToList();
        }
        public void Validate(List<SavedScreen> desired) { }
        public void Apply(List<SavedScreen> desired) { throw new InvalidOperationException("Unexpected attempt to change displays."); }
    }

    private static Organizer Start(OrganizerData data)
    {
        var app = new Organizer(null, data, null, true, new FixtureDisplays());
        ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
        typeof(Organizer).GetField("file", Private).SetValue(app, file);
        return app;
    }

    private static void Restore(Organizer app, OrganizerData data, string name)
    {
        app.RestoreLayout(data.FindNamedLayout(name));
        Application.DoEvents();
    }

    private static Rectangle Box(int x, int y, int w, int h)
    {
        return new Rectangle(display.Work.X + display.Pixels(x), display.Work.Y + display.Pixels(y),
            display.Pixels(w), display.Pixels(h));
    }

    private static GroupWindow Window(Organizer app)
    {
        return ((List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app)).Single();
    }

    private static PlacedGroup Placed(Organizer app)
    {
        return ((IList<PlacedGroup>)typeof(Organizer).GetField("layout", Private).GetValue(app)).Single();
    }

    private static Rectangle Bounds(Organizer app)
    {
        Rect r;
        var form = Window(app);
        if (!form.Visible || !GetWindowRect(form.Handle, out r)) throw new InvalidOperationException("Missing grid HWND.");
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static void Drag(Organizer app, Rectangle destination, ResizeEdge edges)
    {
        var placed = Placed(app);
        app.BeginDrag();
        Window(app).Bounds = destination;
        app.FinishDrag(placed, destination, edges);
    }

    private static void CheckSaved(OrganizerData data, string name, Rectangle expected, int icon, bool collapsed, string description)
    {
        var layout = data.FindNamedLayout(name);
        var p = layout.Positions.Single();
        var actual = layout.HasScreenSnapshot ? new Rectangle(display.Bounds.X + p.PixelX.Value, display.Bounds.Y + p.PixelY.Value,
            p.PixelWidth.Value, p.PixelHeight.Value) : new Rectangle(display.Work.X + display.Pixels(p.X),
            display.Work.Y + display.Pixels(p.Y), display.Pixels(p.Width), display.Pixels(p.Height));
        Check(actual == expected && p.Icon == icon && p.Collapsed == collapsed, description +
            " (" + actual + ", icon " + p.Icon + ", collapsed " + p.Collapsed + ")");
    }

    private static void ToggleSetting(Organizer app, OrganizerData data, bool enabled)
    {
        using (var panel = new SettingsWindow(app, data.Groups, () => new DesktopView.DesktopItem[0], null,
            data.AdaptiveLayout, data.HideGroupedIcons))
        {
            panel.Show();
            Children(panel).OfType<Button>().Single(b => b.AccessibleName == "设置").PerformClick();
            var checkbox = Children(panel).OfType<CheckBox>().Single(c => c.Text == "自动保存当前布局");
            Check(checkbox.Checked != enabled, "settings panel loads the persisted auto-save value");
            checkbox.Checked = enabled;
            Children(panel).OfType<Button>().Single(b => b.Text == "保存设置").PerformClick();
            var reloaded = file.Load();
            var preference = typeof(OrganizerData).GetField("AutoSaveLayout");
            bool value = preference == null ? (bool)typeof(OrganizerData).GetProperty("AutoSaveLayout").GetValue(reloaded, null)
                : (bool)preference.GetValue(reloaded);
            Check(value == enabled, "settings panel commits auto-save " + enabled);
        }
    }

    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    private static NamedLayout SaveAs(Organizer app, string name)
    {
        using (var timer = new Timer { Interval = 20 })
        {
            timer.Tick += delegate {
                var prompt = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "保存布局");
                if (prompt == null) return;
                timer.Stop();
                prompt.Controls.OfType<TextBox>().Single().Text = name;
                ((Button)prompt.AcceptButton).PerformClick();
            };
            timer.Start();
            return app.SaveCurrent(null);
        }
    }

    private static void AcknowledgeSaveError(Action failedWrite)
    {
        uint ownerThread = GetCurrentThreadId();
        bool seen = false;
        using (var done = new System.Threading.ManualResetEvent(false))
        {
            var responder = new System.Threading.Thread(delegate() {
                while (!done.WaitOne(20) && !seen)
                    EnumThreadWindows(ownerThread, delegate(IntPtr h, IntPtr unused) {
                        var title = new StringBuilder(80);
                        GetWindowText(h, title, title.Capacity);
                        if (title.ToString() != "布局保存失败") return true;
                        var ok = GetDlgItem(h, 1);
                        seen = ok == IntPtr.Zero ? PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero) :
                            PostMessage(ok, 0x00f5, IntPtr.Zero, IntPtr.Zero);
                        return false;
                    }, IntPtr.Zero);
            });
            responder.IsBackground = true;
            responder.Start();
            try { failedWrite(); }
            finally { done.Set(); responder.Join(); }
        }
        Check(seen, "write failure is reported on the private desktop");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        results.Add("PASS " + description);
        File.AppendAllText(report, "PASS " + description + Environment.NewLine, Encoding.UTF8);
    }
}
