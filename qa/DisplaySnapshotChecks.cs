using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Xml;

internal static class DisplaySnapshotChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> results = new List<string>();

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int capacity, out int needed);
    private delegate bool WindowCallback(IntPtr handle, IntPtr unused);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowCallback visit, IntPtr unused);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder value, int capacity);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr handle, int msg, IntPtr wp, IntPtr lp);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        try
        {
            int needed;
            var name = new StringBuilder(256);
            Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out needed) &&
                name.ToString().StartsWith("GalleryQa", StringComparison.Ordinal), "Private desktop");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var topology = Platform.ReadTopology();
            Check(topology.Displays.Length != 0, "Read-only GDI topology is available");
            CheckEmptyDesktop(args[0], topology);
            CheckLayouts(args[0], topology);
            CheckResolutionRestore(args[0], topology);
            return 0;
        }
        catch (Exception e) { results.Add("FAIL " + e); return 1; }
        finally { File.WriteAllLines(Path.Combine(args[0], "result.txt"), results, Encoding.UTF8); }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        results.Add("PASS " + description);
    }

    private static List<SavedScreen> Screens(Topology topology)
    {
        return topology.Displays.Select(d => new SavedScreen {
            Id = d.Id, Name = "QA " + d.Bounds.Width, X = d.Bounds.X, Y = d.Bounds.Y,
            Width = d.Bounds.Width, Height = d.Bounds.Height, Dpi = d.Dpi, Primary = d.Primary,
            WorkX = d.Work.X, WorkY = d.Work.Y, WorkWidth = d.Work.Width, WorkHeight = d.Work.Height
        }).ToList();
    }

    private static List<SavedScreen> Copy(IEnumerable<SavedScreen> screens)
    {
        return screens.Select(s => new SavedScreen { Id = s.Id, Name = s.Name, X = s.X, Y = s.Y,
            Width = s.Width, Height = s.Height, Rotation = s.Rotation, Dpi = s.Dpi, Primary = s.Primary,
            WorkX = s.WorkX, WorkY = s.WorkY, WorkWidth = s.WorkWidth, WorkHeight = s.WorkHeight }).ToList();
    }

    private static bool Same(IEnumerable<SavedScreen> left, IEnumerable<SavedScreen> right)
    {
        var a = left.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();
        var b = right.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();
        return a.Length == b.Length && a.Zip(b, (x, y) => x.Id == y.Id && x.Name == y.Name &&
            x.X == y.X && x.Y == y.Y && x.Width == y.Width && x.Height == y.Height &&
            x.Rotation == y.Rotation && x.Dpi == y.Dpi && x.Primary == y.Primary &&
            x.WorkX == y.WorkX && x.WorkY == y.WorkY && x.WorkWidth == y.WorkWidth && x.WorkHeight == y.WorkHeight).All(equal => equal);
    }

    private sealed class FakeDisplays : IWindowsDisplays
    {
        internal List<SavedScreen> Current;
        internal readonly List<List<SavedScreen>> Applied = new List<List<SavedScreen>>();
        internal bool RejectValidation, FailNextApply;
        internal int ValidationCalls;

        public List<SavedScreen> Read() { return Copy(Current); }
        public void Validate(List<SavedScreen> desired)
        {
            ValidationCalls++;
            if (RejectValidation) throw new InvalidOperationException("QA: unsupported resolution");
        }
        public void Apply(List<SavedScreen> desired)
        {
            Applied.Add(Copy(desired));
            Current = Copy(desired);
            if (FailNextApply)
            {
                FailNextApply = false;
                Current[0].Rotation = (Current[0].Rotation + 90) % 360;
                throw new InvalidOperationException("QA: apply failed after changing one or more modes");
            }
        }
    }

    private static Organizer Start(OrganizerData data, DataFile file, FakeDisplays fake)
    {
        // Supply the fake before startup acquires a display backend; null storage keeps
        // the isolated fixture out of Explorer and the user's startup configuration.
        var app = new Organizer(null, data, null, true, fake);
        ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
        typeof(Organizer).GetField("file", Private).SetValue(app, file);
        return app;
    }

    private static NamedLayout Capture(Organizer app, Topology topology, string name)
    {
        return (NamedLayout)typeof(Organizer).GetMethod("SaveSnapshot", Private).Invoke(app,
            new object[] { name, null, topology.GeometryKey, topology.ProfileKey, null });
    }

    private static List<GroupWindow> Windows(Organizer app)
    {
        return (List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app);
    }

    private static void WithDialogs(Action operation, bool confirm = false)
    {
        using (var timer = new Timer { Interval = 25 })
        {
            timer.Tick += delegate {
                EnumThreadWindows(GetCurrentThreadId(), delegate(IntPtr h, IntPtr unused) {
                    var type = new StringBuilder(80);
                    GetClassName(h, type, type.Capacity);
                    if (type.ToString() == "#32770")
                    {
                        // Only native dialogs on this private test thread are touched.
                        if (confirm) PostMessage(h, 0x111, new IntPtr(1), IntPtr.Zero);
                        else PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
                    }
                    return true;
                }, IntPtr.Zero);
            };
            timer.Start();
            operation();
        }
    }

    private static void Settle(Organizer app)
    {
        var watch = Stopwatch.StartNew();
        var tick = typeof(Organizer).GetMethod("Tick", Private);
        while (watch.ElapsedMilliseconds < 2600)
        {
            tick.Invoke(app, null);
            Application.DoEvents();
            System.Threading.Thread.Sleep(90);
        }
    }

    private static void CheckEmptyDesktop(string directory, Topology topology)
    {
        var fake = new FakeDisplays { Current = Screens(topology) };
        var file = new DataFile(Path.Combine(directory, "empty.xml"));
        var data = new OrganizerData();
        using (var app = Start(data, file, fake))
        {
            var layout = Capture(app, topology, "Screens only");
            Check(layout != null && layout.Positions.Count == 0 && Same(layout.Screens, fake.Current) &&
                Same(file.Load().NamedLayouts.Single().Screens, fake.Current) && fake.Applied.Count == 0,
                "Saving includes every attached screen even when none contains a group");
        }
    }

    private static void CheckLayouts(string directory, Topology topology)
    {
        string path = Path.Combine(directory, "test.xml");
        var file = new DataFile(path);
        var primary = topology.Displays[0];
        var legacy = new NamedLayout { Name = "Old layout", Positions = {
            new Position { GroupId = "folder", MonitorId = primary.Id, X = 32, Y = 38, Width = 250, Height = 210 } } };
        file.Save(new OrganizerData { Groups = { new Group { Id = "folder" } }, NamedLayouts = { legacy } });
        var xml = new XmlDocument { XmlResolver = null };
        xml.Load(path);
        foreach (XmlNode node in xml.SelectNodes("//Screens|//PixelX|//PixelY|//PixelWidth|//PixelHeight").Cast<XmlNode>().ToArray())
            node.ParentNode.RemoveChild(node);
        xml.Save(path);
        var data = file.Load();
        legacy = data.NamedLayouts.Single();
        var current = Screens(topology);
        var fake = new FakeDisplays { Current = Copy(current) };
        using (var app = Start(data, file, fake))
        {
            Check(fake.Applied.Count == 0 && !legacy.HasScreenSnapshot,
                "Pre-upgrade XML loads without applying a screen mode");
            app.RestoreLayout(legacy);
            var initial = Windows(app).Single().Bounds;
            Check(initial.X == primary.Work.X + primary.Pixels(32) && initial.Y == primary.Work.Y + primary.Pixels(38) &&
                fake.Applied.Count == 0, "Legacy restore places groups using logical offsets and performs no screen apply");

            var saved = Capture(app, topology, "Full snapshot");
            var pos = saved.Positions.Single();
            Check(Same(saved.Screens, current) && pos.PixelX == initial.X - primary.Bounds.X &&
                pos.PixelY == initial.Y - primary.Bounds.Y && pos.PixelWidth == initial.Width && pos.PixelHeight == initial.Height,
                "Capture records physical group bounds relative to its screen origin");
            var copy = app.DuplicateLayout(saved, null);
            var onDisk = copy == null ? null : file.Load().FindNamedLayout(copy.Name);
            Check(onDisk != null && Same(copy.Screens, current) && Same(onDisk.Screens, current) &&
                onDisk.Positions.Single().PixelX == pos.PixelX && !ReferenceEquals(saved.Screens[0], copy.Screens[0]) &&
                !ReferenceEquals(saved.Positions[0], copy.Positions[0]), "Duplicate and XML round-trip preserve independent screen and pixel records");

            NamedLayout updated = null;
            WithDialogs(() => updated = app.UpdateLayout(legacy, null), true);
            Check(updated != null && Same(updated.Screens, current) && updated.Positions.Single().PixelWidth == initial.Width,
                "Updating an old layout captures its current screens and physical group bounds");

            pos.X = 40; pos.Y = 40;
            pos.PixelX = initial.X - primary.Bounds.X + primary.Pixels(52);
            pos.PixelY = initial.Y - primary.Bounds.Y + primary.Pixels(62);
            var expected = new Rectangle(primary.Bounds.X + pos.PixelX.Value, primary.Bounds.Y + pos.PixelY.Value,
                pos.PixelWidth.Value, pos.PixelHeight.Value);
            var source = Copy(current);
            // A 180-degree rotation changes a real display setting while retaining the read-only
            // GDI rectangles available to both the organizer and our isolated desktop.
            source[0].Rotation = 180;
            CheckRejections(app, saved, file, path, fake, source, current, initial);
            fake.Current = Copy(source);
            fake.Applied.Clear();
            WithDialogs(delegate { app.RestoreLayout(saved); Settle(app); });
            Check(fake.Applied.Count == 1 && Same(fake.Applied[0], current) && Same(fake.Current, current) &&
                Windows(app).Single().Bounds == expected, "Restore applies the full desired configuration before placing the HWND at its saved pixels");
            Check(Same(file.Load().FindNamedLayout(saved.Name).Screens, current), "Successful restore preserves the source snapshot");

            app.RestoreLayout(updated);
            CheckPresentationFailure(app, saved, initial, path);
            var before = File.ReadAllBytes(path);
            string pending = path + ".pending";
            Directory.CreateDirectory(pending);
            try
            {
                fake.Current = Copy(source);
                fake.Applied.Clear();
                WithDialogs(delegate { app.RestoreLayout(saved); Settle(app); });
                Check(fake.Applied.Count == 2 && Same(fake.Applied[0], current) && Same(fake.Applied[1], source) &&
                    Same(fake.Current, source) && before.SequenceEqual(File.ReadAllBytes(path)) && Windows(app).Single().Bounds == initial,
                    "A failed configuration write rolls back the fake OS mode, original HWND bounds and stored XML");
            }
            finally { Directory.Delete(pending); }
        }
        var restart = new FakeDisplays { Current = Copy(current) };
        restart.Current[0].Rotation = 180;
        byte[] prior = File.ReadAllBytes(path);
        using (var app = Start(file.Load(), file, restart))
        {
            Settle(app);
            Check(restart.Applied.Count == 0 && prior.SequenceEqual(File.ReadAllBytes(path)),
                "Restarting with full snapshots saved and a different active mode keeps the current Windows configuration");
        }
    }

    private static void CheckPresentationFailure(Organizer app, NamedLayout saved, Rectangle initial, string path)
    {
        var existing = Windows(app).Single();
        existing.Text = "QA temporarily changed caption";
        int failures = 0;
        EventHandler injection = null;
        injection = delegate {
            existing.TextChanged -= injection;
            failures++;
            throw new InvalidOperationException("QA: window update failed");
        };
        existing.TextChanged += injection;
        byte[] before = File.ReadAllBytes(path);
        string result = app.RestoreLayout(saved);
        existing.TextChanged -= injection;
        var visible = Windows(app).Single();
        Check(failures == 1 && result.Contains("QA: window update failed") && before.SequenceEqual(File.ReadAllBytes(path)) &&
            visible.Bounds == initial && (existing == visible || existing.IsDisposed) &&
            Application.OpenForms.OfType<GroupWindow>().Count() == 1,
            "A failed window update restores the previous group and XML without leaving an untracked window");
    }

    private static void CheckRejections(Organizer app, NamedLayout saved, DataFile file, string path, FakeDisplays fake,
        List<SavedScreen> source, List<SavedScreen> target, Rectangle initial)
    {
        var before = File.ReadAllBytes(path);
        fake.Current = Copy(source);
        int validationCount = fake.ValidationCalls;
        var savedScreen = saved.Screens[0];
        int savedWidth = savedScreen.Width;
        savedScreen.Width += 80;
        fake.RejectValidation = true;
        WithDialogs(() => app.RestoreLayout(saved));
        fake.RejectValidation = false;
        savedScreen.Width = savedWidth;
        Check(fake.ValidationCalls == validationCount + 1 && fake.Applied.Count == 0 && Same(fake.Current, source) &&
            File.ReadAllBytes(path).SequenceEqual(before), "Unsupported mode validation cannot apply or overwrite the configuration");

        string savedId = savedScreen.Id;
        savedScreen.Id = "different-physical-monitor";
        saved.Positions[0].MonitorId = savedScreen.Id;
        WithDialogs(() => app.RestoreLayout(saved));
        savedScreen.Id = savedId;
        saved.Positions[0].MonitorId = savedId;
        Check(fake.Applied.Count == 0 && before.SequenceEqual(File.ReadAllBytes(path)) &&
            Windows(app).Single().Bounds == initial, "A different physical monitor blocks full restore before writing");

        fake.Current = Copy(source);
        var stored = file.Load().FindNamedLayout(saved.Name);
        NamedLayout replaced = null;
        WithDialogs(() => replaced = app.UpdateLayout(saved, null), true);
        Check(replaced == null && Same(stored.Screens, file.Load().FindNamedLayout(saved.Name).Screens) &&
            before.SequenceEqual(File.ReadAllBytes(path)), "Updating at a different rotation keeps the original snapshot intact");

        fake.Current = Copy(source);
        fake.FailNextApply = true;
        WithDialogs(delegate { app.RestoreLayout(saved); Settle(app); });
        Check(fake.Applied.Count == 2 && Same(fake.Applied.First(), target) && Same(fake.Applied.Last(), source) &&
            Same(fake.Current, source) && before.SequenceEqual(File.ReadAllBytes(path)),
            "A partial apply failure restores the previous live configuration");

        fake.Applied.Clear();
        app.RestoreLayout(saved);
        var external = Copy(target);
        external[0].Rotation = 90;
        fake.Current = Copy(external);
        var finish = typeof(Organizer).GetMethod("FinishPendingScreenRestore", Private);
        var elapsed = (Stopwatch)typeof(Organizer).GetField("clock", Private).GetValue(app);
        finish.Invoke(app, new object[] { elapsed.ElapsedMilliseconds + 11000 });
        Check(fake.Applied.Count == 1 && Same(fake.Current, external) && before.SequenceEqual(File.ReadAllBytes(path)),
            "Timeout after a manual Windows display change preserves that configuration");
        Settle(app);
    }

    private static Topology DesktopFor(IEnumerable<SavedScreen> screens)
    {
        return new Topology(screens.Select(s => new Display { Id = s.Id, Dpi = s.Dpi, Primary = s.Primary,
            Bounds = new Rectangle(s.X, s.Y, s.Width, s.Height),
            Work = new Rectangle(s.WorkX, s.WorkY, s.WorkWidth, s.WorkHeight) }));
    }

    private static Rectangle DragTo(Organizer app, Display display, int logicalX)
    {
        var placed = ((IList<PlacedGroup>)typeof(Organizer).GetField("layout", Private).GetValue(app)).Single();
        var window = Windows(app).Single();
        var bounds = window.Bounds;
        bounds.X = display.Work.Left + display.Pixels(logicalX);
        app.BeginDrag();
        window.Bounds = bounds;
        app.FinishDrag(placed, bounds, ResizeEdge.None);
        if (window.Bounds != bounds) throw new InvalidOperationException("The test drag did not reach its target.");
        return bounds;
    }

    // Substitute monitor observations from the fake in the same stabilization sequence used by Tick.
    private static long ObserveDesktop(Organizer app, Topology previous, Topology next)
    {
        var transition = (DisplayTransition)typeof(Organizer).GetField("transition", Private).GetValue(app);
        var elapsed = (Stopwatch)typeof(Organizer).GetField("clock", Private).GetValue(app);
        long now = elapsed.ElapsedMilliseconds + 1300;
        transition.Observe(next, previous, now, false);
        if (!transition.Observe(next, previous, now + 1000, false))
            throw new InvalidOperationException("The simulated resolution did not stabilize.");
        typeof(Organizer).GetMethod("SetTopology", Private).Invoke(app, new object[] { next });
        return now + 1000;
    }

    private static void CheckWorkAreaAndPage(Organizer app, OrganizerData data, DataFile file, Topology desktop, Display primary)
    {
        var original = Capture(app, desktop, "Original resolution");
        data.Find(desktop.ProfileKey).Page = 9; // The visible page is zero after its former last page disappeared.
        DragTo(app, primary, 40);
        Check(file.Load().Find(desktop.ProfileKey).Page == 0 && file.Load().FindNamedLayout(original.Name).Page == 0,
            "Auto-save commits the visible page after the previously stored page disappears");

        var screen = original.Screens.Single(s => s.Primary);
        int? originalX = original.Positions.Single().PixelX;
        screen.WorkX += 8;
        screen.WorkWidth -= 8;
        DragTo(app, primary, 56);
        var changed = file.Load();
        Check(changed.FindNamedLayout(original.Name).Positions.Single().PixelX == originalX &&
            changed.Find(desktop.ProfileKey).ActiveLayoutName == original.Name,
            "Editing on a different work area protects the named snapshot and its binding");
        screen.WorkX -= 8;
        screen.WorkWidth += 8;
        var latest = DragTo(app, primary, 68);
        Check(file.Load().FindNamedLayout(original.Name).Positions.Single().PixelX == latest.X - primary.Bounds.X,
            "Returning to the original work area resumes auto-saving the same named snapshot");
    }

    private static void CheckResolutionRestore(string directory, Topology desktop)
    {
        var fake = new FakeDisplays { Current = Screens(desktop) };
        var data = new OrganizerData { Groups = { new Group { Id = "one group" } } };
        string path = Path.Combine(directory, "new-resolution.xml");
        var file = new DataFile(path);
        using (var app = Start(data, file, fake))
        {
            var primary = desktop.Displays.Single(s => s.Primary);
            CheckWorkAreaAndPage(app, data, file, desktop, primary);
            var target = Capture(app, desktop, "Changed resolution");
            var screen = target.Screens.Single(s => s.Primary);
            screen.Width -= 64;
            screen.WorkWidth -= 64;
            var position = target.Positions.Single();
            position.PixelX = primary.Work.X - screen.X + primary.Pixels(14);
            var expectedDesktop = DesktopFor(target.Screens);
            var expected = new Rectangle(screen.X + position.PixelX.Value, screen.Y + position.PixelY.Value,
                position.PixelWidth.Value, position.PixelHeight.Value);
            data.AutoSaveLayout = false;
            file.Save(data);
            var draft = DragTo(app, primary, 82);
            byte[] before = File.ReadAllBytes(path);
            var finish = typeof(Organizer).GetMethod("FinishPendingScreenRestore", Private);
            app.RestoreLayout(target);
            long settled = ObserveDesktop(app, desktop, expectedDesktop);
            Check(Windows(app).Single().Bounds != draft, "Temporary changes on the original screen stay hidden on the target screen");
            Directory.CreateDirectory(path + ".pending");
            try { finish.Invoke(app, new object[] { settled }); }
            finally { Directory.Delete(path + ".pending"); }
            ObserveDesktop(app, expectedDesktop, desktop);
            Check(fake.Applied.Count == 2 && Same(fake.Current, Screens(desktop)) && Windows(app).Single().Bounds == draft &&
                File.ReadAllBytes(path).SequenceEqual(before),
                "A failed resolution switch restores the unsaved group window and leaves the XML unchanged");
            fake.Applied.Clear();
            app.RestoreLayout(target);
            Check(fake.Applied.Count == 1 && Same(fake.Applied.Single(), target.Screens),
                "A complete snapshot passes its saved resolution and screen configuration to the display backend");

            settled = ObserveDesktop(app, desktop, expectedDesktop);
            finish.Invoke(app, new object[] { settled });
            var profile = file.Load().Find(expectedDesktop.ProfileKey);
            Check(profile != null && profile.Positions.Single().GroupId == position.GroupId &&
                Windows(app).Single().Bounds == expected && fake.Applied.Count == 1,
                "After a simulated resolution change the organizer commits the correct profile and real window bounds");
        }
    }
}
