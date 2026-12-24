using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class SearchLaunchChecks
{
    private static readonly List<string> report = new List<string>();
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(
        IntPtr desktop, int index, StringBuilder text, int capacity, out uint needed);

    [STAThread]
    private static int Main(string[] args)
    {
        string path = Path.Combine(args[0], "result.txt");
        try
        {
            var name = new StringBuilder(256);
            uint needed;
            Check(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out needed) &&
                name.ToString().StartsWith("GalleryQa"), "private test desktop");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var initial = new OrganizerData { Groups = { new Group(), new Group() } };
            for (int i = 0; i < 18; i++)
            {
                string entry = Path.Combine(args[0], "icon-" + i + ".txt");
                File.WriteAllText(entry, "fixture");
                initial.Groups[i % 2].Paths.Add(entry);
            }
            var clock = Stopwatch.StartNew();
            using (var context = new Organizer(null, initial, null, true))
            {
                var groups = (List<GroupWindow>)typeof(Organizer).GetField("windows", Fields).GetValue(context);
                Check(groups.Count == 2 && groups.All(w => w.Visible && w.HasPresentedLayer), "first two desktop groups presented");
                report.Add("constructor to first visible group frames (ms): " + Ms(clock));
            }
            MeasureSearch(args[0]);
#if SEARCH_QA_CURRENT
            CheckGroupIconLoading();
            CheckLaunch();
            CheckRealLaunch(args[0]);
#endif
            File.WriteAllLines(path, report, Encoding.UTF8);
            return 0;
        }
        catch (Exception error)
        {
            report.Add(error.ToString()); File.WriteAllLines(path, report, Encoding.UTF8); return 1;
        }
    }

    private static string Ms(Stopwatch clock)
    {
        return clock.Elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture);
    }

    private static void MeasureSearch(string folder)
    {
        var groups = new List<Group>();
        for (int group = 0; group < 12; group++)
        {
            var bucket = new Group { Name = "分组" + group.ToString("00") };
            for (int i = 0; i < 250; i++)
                bucket.Paths.Add(Path.Combine(folder, "section-" + group, "项目-" + i.ToString("000") + ".lnk"));
            groups.Add(bucket);
        }
        var clock = Stopwatch.StartNew();
#if SEARCH_QA_CURRENT
        var launched = new List<string>();
        using (var search = new ItemSearch(groups, launched.Add))
#else
        using (var search = new ItemSearch(groups))
#endif
        {
            search.Show();
            Application.DoEvents();
            report.Add("search window shown with 3000 results (ms): " + Ms(clock));
            var list = (ListView)typeof(ItemSearch).GetField("results", Fields).GetValue(search);
            var query = (TextBox)typeof(ItemSearch).GetField("query", Fields).GetValue(search);
            Check(list.Items.Count == 3000, "all items visible");
            string[] terms = { "项", "项目", "项目-", "项目-1", "项目-12", "项目-123", "分组07", "SECTION-11", "no matches", "" };
            int[] counts = { 3000, 3000, 3000, 1200, 120, 12, 250, 250, 0, 3000 };
            var times = new List<double>();
            for (int run = 0; run < 3; run++)
                for (int i = 0; i < terms.Length; i++)
                {
                    clock.Restart();
                    query.Text = terms[i];
                    list.Update();
                    times.Add(clock.Elapsed.TotalMilliseconds);
                    if (list.Items.Count != counts[i]) throw new Exception("Incorrect search result count for " + terms[i]);
                }
            times.Sort();
            report.Add(string.Format(CultureInfo.InvariantCulture, "query changed to visible results (ms) p50={0:F2} p95={1:F2} max={2:F2}",
                times[times.Count / 2], times[(int)Math.Ceiling(times.Count * .95) - 1], times.Last()));
            query.Text = "项目-123";
            Check(list.Items[0].Text == "项目-123" && list.Items[0].SubItems[1].Text == "分组00" &&
                list.Items[0].ToolTipText == groups[0].Paths[123], "shortcut name, group and full path retained");
            groups[0].Paths[123] = Path.Combine(folder, "renamed.lnk");
            query.Text = "renamed";
            Check(list.Items.Count == 1 && list.Items[0].Text == "renamed", "live membership changes observed on next query");
#if SEARCH_QA_CURRENT
            var key = typeof(ItemSearch).GetMethod("OnKeyDown", Fields);
            key.Invoke(search, new object[] { new KeyEventArgs(Keys.Enter) });
            Check(launched.SequenceEqual(new[] { groups[0].Paths[123] }), "Enter opens first filtered item exactly once");
            query.Text = "no matches";
            key.Invoke(search, new object[] { new KeyEventArgs(Keys.Enter) });
            Check(launched.Count == 1, "empty results never launch stale selection");
#endif
        }
    }

#if SEARCH_QA_CURRENT
    private static void CheckGroupIconLoading()
    {
        var display = new Display { Bounds = new System.Drawing.Rectangle(0, 0, 1200, 700), Dpi = 96, Primary = true };
        var data = new OrganizerData();
        int reads = 0, thread = 0, incorrect = 0, ui = Thread.CurrentThread.ManagedThreadId;
        using (var gate = new ManualResetEvent(false))
        using (var entered = new ManualResetEvent(false))
        using (var highDpiGate = new ManualResetEvent(false))
        using (var context = new Organizer(null, data, null, true))
        using (var loader = new GroupIconLoader(delegate(string path, int pixels) {
            int here = Thread.CurrentThread.ManagedThreadId;
            if (here == ui || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA ||
                (thread != 0 && here != thread)) Interlocked.Increment(ref incorrect);
            thread = here;
            Interlocked.Increment(ref reads);
            entered.Set();
            gate.WaitOne(4000);
            if (pixels == 60) highDpiGate.WaitOne(4000);
            return new System.Drawing.Bitmap(pixels, pixels);
        }))
        {
            var field = typeof(Organizer).GetField("GroupIcons", Fields | BindingFlags.Public);
            ((GroupIconLoader)field.GetValue(context)).Dispose();
            field.SetValue(context, loader);
            var a = new Group { Name = "A" };
            var b = new Group { Name = "B" };
            for (int i = 0; i < 8; i++)
            {
                a.Paths.Add(Path.Combine(Path.GetTempPath(), "fixture-a-" + i));
                b.Paths.Add(Path.Combine(Path.GetTempPath(), "fixture-b-" + i));
            }
            using (var first = new GroupWindow(context, new PlacedGroup { Group = a, Display = display, Icon = 40,
                Bounds = new System.Drawing.Rectangle(20, 20, 450, 320) }))
            using (var second = new GroupWindow(context, new PlacedGroup { Group = b, Display = display, Icon = 40,
                Bounds = new System.Drawing.Rectangle(520, 20, 450, 320) }))
            {
                var clock = Stopwatch.StartNew();
                first.Show(); second.Show();
                Check(first.HasPresentedLayer && second.HasPresentedLayer && entered.WaitOne(1500) &&
                    reads == 1 && clock.ElapsedMilliseconds < 1500, "both first frames present while shell icon reader is held");
                report.Add("two group windows shown with a paused icon reader (ms): " + Ms(clock));
                for (int i = 0; i < 5; i++) second.RefreshPanel();
                var getIcon = typeof(GroupWindow).GetMethod("GetIcon", Fields);
                for (int i = 0; i < 160; i++)
                    getIcon.Invoke(first, new object[] { Path.Combine(Path.GetTempPath(), "overflow-" + i), 40 });
                Check((int)typeof(GroupIconLoader).GetField("outstanding", Fields).GetValue(loader) == 128 &&
                    !((System.Windows.Forms.Timer)typeof(GroupIconLoader).GetField("timer", Fields).GetValue(loader)).Enabled,
                    "slow shell bounds in-flight work and leaves the UI timer stopped");
                first.Dispose();
                gate.Set();
                var icons = (Dictionary<string,System.Drawing.Bitmap>)typeof(GroupWindow).GetField("icons", Fields).GetValue(second);
                clock.Restart();
                while (icons.Count < b.Paths.Count && clock.ElapsedMilliseconds < 3500)
                { Application.DoEvents(); Thread.Sleep(5); }
                Check(icons.Count == 8 && icons.Values.All(image => image != null) && reads == 9 &&
                    incorrect == 0 && !first.IsHandleCreated, "one shared STA worker, cached results, closed window receives no late image");
                var path = b.Paths[0];
                Check(icons[path].Width == 40, "96 DPI requests the 40-pixel gallery icon");
                var previous = icons[path];
                second.UpdatePlacement(new PlacedGroup { Group = b,
                    Display = new Display { Bounds = display.Bounds, Dpi = 144, Primary = true }, Icon = 40,
                    Bounds = new System.Drawing.Rectangle(520, 20, 450, 320) });
                Check(ReferenceEquals(icons[path], previous), "moving to 150% keeps the previous icon visible during loading");
                var late = new GroupIconLoader.Request { Path = path, Pixels = 40, Image = new System.Drawing.Bitmap(40, 40) };
                Check(!second.AcceptIcon(late) && ReferenceEquals(icons[path], previous),
                    "a late 96-DPI result cannot replace the pending 144-DPI icon");
                highDpiGate.Set();
                clock.Restart();
                while (icons[path].Width != 60 && clock.ElapsedMilliseconds < 3500)
                { Application.DoEvents(); Thread.Sleep(5); }
                Check(icons[path].Width == 60, "150% repaints the same shortcut from its new 60-pixel source");
                CheckLoaderExit(second);
            }
        }
    }

    private static void CheckLoaderExit(GroupWindow window)
    {
        using (var entered = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        {
            System.Drawing.Bitmap late = null;
            var loader = new GroupIconLoader(delegate {
                entered.Set(); release.WaitOne(4000);
                late = new System.Drawing.Bitmap(4, 4); return late;
            });
            loader.TryRequest(new WeakReference<GroupWindow>(window), "fixture-exit", 40);
            Check(entered.WaitOne(1500), "exit fixture entered its shell call");
            var worker = (Thread)typeof(GroupIconLoader).GetField("worker", Fields).GetValue(loader);
            var clock = Stopwatch.StartNew();
            loader.Dispose();
            bool fast = clock.ElapsedMilliseconds < 500;
            release.Set();
            Check(fast && worker.Join(2000), "organizer exit does not wait for the pending shell call");
            bool freed = false;
            try { late.GetPixel(0, 0); }
            catch (ArgumentException) { freed = true; }
            Check(freed, "late bitmap from a disposed loader is released");
        }
    }

    private static void CheckRealLaunch(string folder)
    {
        var marker = Path.Combine(folder, "LaunchMarker.exe");
        var record = Path.Combine(folder, "launch-events.txt");
        Check(File.Exists(marker), "temporary shell marker available");
        using (var search = new ItemSearch(new[] { new Group { Paths = new List<string> { marker } } }))
        {
            search.Show();
            Application.DoEvents();
            typeof(ItemSearch).GetMethod("OnKeyDown", Fields).Invoke(search, new object[] { new KeyEventArgs(Keys.Enter) });
            search.Close();
            var clock = Stopwatch.StartNew();
            while (!File.Exists(record) && clock.ElapsedMilliseconds < 4000) { Application.DoEvents(); Thread.Sleep(10); }
            Check(File.Exists(record) && File.ReadAllLines(record).Length == 1,
                "real Windows launch opens the disposable marker after closing search");
        }
    }

    private static void CheckLaunch()
    {
        int ui = Thread.CurrentThread.ManagedThreadId, calls = 0;
        int wrongThread = 0, errors = 0;
        string received = null;
        using (var gate = new ManualResetEvent(false))
        using (var finished = new CountdownEvent(2))
        {
            Action<string> slow = delegate(string item) {
                if (Thread.CurrentThread.ManagedThreadId == ui || item != "fixture") Interlocked.Increment(ref wrongThread);
                Interlocked.Increment(ref calls);
                gate.WaitOne(2500);
                finished.Signal();
            };
            var clock = Stopwatch.StartNew();
            ItemLauncher.Open("fixture", slow, delegate { errors++; });
            ItemLauncher.Open("fixture", slow, delegate { errors++; });
            report.Add("dispatch two paused shell requests (ms): " + Ms(clock));
            bool blocked = finished.CurrentCount == 0 || clock.ElapsedMilliseconds >= 1000;
            gate.Set();
            Check(finished.Wait(3000) && !blocked && calls == 2 && wrongThread == 0 && errors == 0,
                "UI returns while shell stalls and repeated open runs twice");
            ItemLauncher.Open("missing", delegate { throw new IOException("test failure"); }, delegate(string message) {
                if (Thread.CurrentThread.ManagedThreadId != ui) wrongThread++;
                received = message;
            });
            clock.Restart();
            while (received == null && clock.ElapsedMilliseconds < 3500) { Application.DoEvents(); Thread.Sleep(5); }
            Check(received == "test failure" && wrongThread == 0, "shell failure is reported on the UI thread");
        }
    }
#endif
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        report.Add("PASS " + description);
    }
}
