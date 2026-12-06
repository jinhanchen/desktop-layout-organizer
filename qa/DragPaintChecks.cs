using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class DragPaintChecks
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private const int GroupCount = 9, Gestures = 24, SamplesPerGesture = 12;
    private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
    private static long paintTicks;
    private static readonly List<string> report = new List<string>();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(
        IntPtr h, int index, StringBuilder buffer, int bytes, out int needed);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int index);

    // Called only by the paint method in the instrumented QA copy.
    public static void RecordPaint(GroupWindow form, long started)
    {
        paintTicks += Stopwatch.GetTimestamp() - started;
        int n;
        counts.TryGetValue(form.Group.Id, out n);
        counts[form.Group.Id] = n + 1;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            int needed;
            var desktop = new StringBuilder(256);
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desktop, 512, out needed) &&
                desktop.ToString().StartsWith("GalleryQa", StringComparison.Ordinal), "Private QA desktop required.");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run(args[0], args[1] == "verify");
            return 0;
        }
        catch (Exception e) { report.Add("FAIL " + e); return 1; }
        finally { File.WriteAllLines(Path.Combine(args[0], "report.txt"), report, Encoding.UTF8); }
    }

    private static void Run(string output, bool verify)
    {
        var data = new OrganizerData();
        using (var app = new Organizer(null, data, null, true))
        {
            ((Timer)Field("timer").GetValue(app)).Stop();
            var topology = (Topology)Field("active").GetValue(app);
            var display = topology.Displays.First();
            var originalMaterial = (Glass)Field("material").GetValue(app);
            originalMaterial.Dispose();
            Field("material").SetValue(app, new Glass(topology.Displays, SyntheticWallpaper));
            var profile = new Profile { Key = topology.ProfileKey };
            data.Profiles.Add(profile);
            for (int i = 0; i < GroupCount; i++)
            {
                var group = new Group { Id = "g" + i, Name = "Fixture " + i };
                for (int n = 0; n < 9; n++) group.Paths.Add(@"\fixture\item-" + i + "-" + n + ".txt");
                data.Groups.Add(group);
                profile.Positions.Add(new Position { GroupId = group.Id, MonitorId = display.Id, X = 24 + 275 * (i % 3),
                    Y = 24 + 220 * (i / 3), Width = 228, Height = 183, Icon = 32 });
            }
            var file = new DataFile(Path.Combine(output, "fixture.xml"));
            file.Save(data);
            Field("file").SetValue(app, file);
            typeof(Organizer).GetMethod("Reflow", Private).Invoke(app, null);
            Application.DoEvents();
            var windows = (List<GroupWindow>)Field("windows").GetValue(app);
            Require(windows.Count == GroupCount && windows.All(w => w.Visible && w.HasPresentedLayer), "Expected nine layered windows.");
            var handles = windows.ToDictionary(w => w.Group.Id, w => w.Handle);
            var moving = windows[0];
            var setBounds = typeof(GroupWindow).GetMethod("SetDragBounds", Private);
            var release = typeof(GroupWindow).GetMethod("OnMouseUp", Private);
            Action<Rectangle> set = (Action<Rectangle>)Delegate.CreateDelegate(typeof(Action<Rectangle>), moving, setBounds);
            Action<MouseEventArgs> up = (Action<MouseEventArgs>)Delegate.CreateDelegate(typeof(Action<MouseEventArgs>), moving, release);
            var leftUp = new MouseEventArgs(MouseButtons.Left, 1, 24, 10, 0);
            var origin = moving.Bounds;
            var stepTimes = new List<double>();
            var commitTimes = new List<double>();
            var commitPaintTimes = new List<double>();
            int movingPaints = 0, otherDragPaints = 0, commitPaints = 0, otherCommitPaints = 0;
            var timer = new Stopwatch();
            for (int g = -2; g < Gestures; g++)
            {
                // Warm up in both directions before collecting samples. Mouse capture and the real cursor stay untouched.
                bool forward = g % 2 == 0;
                var start = moving.Bounds;
                var end = origin;
                if (forward) end.Offset(display.Pixels(27), display.Pixels(19));
                app.BeginDrag();
                typeof(GroupWindow).GetField("moving", Private).SetValue(moving, true);
                typeof(GroupWindow).GetField("original", Private).SetValue(moving, start);
                counts.Clear();
                for (int f = 1; f <= SamplesPerGesture; f++)
                {
                    var target = new Rectangle(start.X + (end.X - start.X) * f / SamplesPerGesture,
                        start.Y + (end.Y - start.Y) * f / SamplesPerGesture, start.Width, start.Height);
                    timer.Restart();
                    set(app.AlignGroupDrag(moving.Group, target, ResizeEdge.None, new Size(display.Pixels(144), display.Pixels(141))));
                    timer.Stop();
                    if (g >= 0) stepTimes.Add(timer.Elapsed.TotalMilliseconds);
                }
                if (g >= 0)
                {
                    movingPaints += Count(moving);
                    otherDragPaints += counts.Values.Sum() - Count(moving);
                }
                counts.Clear();
                paintTicks = 0;
                timer.Restart();
                up(leftUp);
                timer.Stop();
                if (g >= 0)
                {
                    commitTimes.Add(timer.Elapsed.TotalMilliseconds);
                    commitPaintTimes.Add(paintTicks * 1000.0 / Stopwatch.Frequency);
                    commitPaints += Count(moving);
                    otherCommitPaints += counts.Values.Sum() - Count(moving);
                }
                Require(moving.Bounds == end, "Drag committed unexpected coordinates.");
            }
            report.Add(string.Format(CultureInfo.InvariantCulture,
                "9 grids, {0} commits, {1} pointer samples. Drag paints: active {2}, peers {3}. Commit paints: active {4}, peers {5}.",
                Gestures, stepTimes.Count, movingPaints, otherDragPaints, commitPaints, otherCommitPaints));
            report.Add(Times("Drag sample", stepTimes));
            report.Add(Times("FinishDrag with fixture XML save", commitTimes));
            report.Add(Times("Time inside grid painting per commit", commitPaintTimes));
            if (verify) Require(otherDragPaints == 0 && otherCommitPaints == 0, "Unchanged peers were repainted.");
            Require(commitPaints == Gestures, "The moved group must present its final appearance.");

            var beforeResize = moving.Bounds;
            var resized = beforeResize;
            resized.Width += display.Pixels(12);
            app.BeginDrag();
            typeof(GroupWindow).GetField("resizeEdges", Private).SetValue(moving, ResizeEdge.Right);
            typeof(GroupWindow).GetField("original", Private).SetValue(moving, beforeResize);
            set(resized);
            counts.Clear();
            up(leftUp);
            Require(moving.Bounds == resized && Count(moving) > 0, "Resizing must commit and remove the live resize indicator.");
            if (verify) Require(counts.Values.Sum() == Count(moving), "Resizing repainted a stationary group.");

            app.BeginDrag();
            typeof(GroupWindow).GetField("moving", Private).SetValue(moving, true);
            typeof(GroupWindow).GetField("original", Private).SetValue(moving, resized);
            var displaced = resized;
            displaced.Offset(display.Pixels(8), display.Pixels(7));
            set(displaced);
            counts.Clear();
            data.LayoutLocked = true;
            try { up(leftUp); }
            finally { data.LayoutLocked = false; }
            Require(moving.Bounds == resized && Count(moving) > 0, "A rejected drag must restore the window and its wallpaper.");
            if (verify) Require(counts.Values.Sum() == Count(moving), "A rejected drag repainted stationary groups.");

            counts.Clear();
            typeof(Organizer).GetProperty("FrostRevision", Private).SetValue(app, app.FrostRevision + 1, null);
            typeof(Organizer).GetMethod("Reflow", Private).Invoke(app, null);
            Require(windows.All(w => Count(w) > 0), "A new wallpaper revision must repaint every visible group.");
            counts.Clear();
            Require(app.TryRenameGroup(windows[1].Group, "New caption", null) && Count(windows[1]) > 0 &&
                windows[1].Text.Contains("New caption"), "Renaming must repaint the visible caption.");
            counts.Clear();
            var placement = ((IList<PlacedGroup>)Field("layout").GetValue(app)).Single(p => p.Group == moving.Group);
            app.SetIcon(placement, 48);
            Require(Count(moving) > 0, "Changing icon size must repaint the affected group.");
            Require(windows.All(w => handles[w.Group.Id] == w.Handle && w.HasPresentedLayer &&
                (GetWindowLong(w.Handle, -20) & 0x08000008) == 0x08000000), "Drag changed HWND or no-activate/topmost status.");
            report.Add("PASS resize, rejected drag, refreshed wallpaper, caption, icon size, final bounds and layered HWNDs.");
        }
    }

    private static int Count(GroupWindow form) { int n; return counts.TryGetValue(form.Group.Id, out n) ? n : 0; }
    private static FieldInfo Field(string name) { return typeof(Organizer).GetField(name, Private); }
    private static void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }

    private static string Times(string title, List<double> samples)
    {
        samples.Sort();
        return string.Format(CultureInfo.InvariantCulture, "{0}: median {1:F2} ms, P95 {2:F2} ms.",
            title, samples[samples.Count / 2], samples[(int)Math.Ceiling(samples.Count * .95) - 1]);
    }

    private static Bitmap SyntheticWallpaper(Rectangle area, Rectangle span)
    {
        var image = new Bitmap(256, 160);
        using (var graphics = Graphics.FromImage(image))
        using (var brush = new LinearGradientBrush(new Rectangle(0, 0, 256, 160), Color.SteelBlue, Color.Bisque, 35f))
            graphics.FillRectangle(brush, 0, 0, 256, 160);
        return image;
    }
}
