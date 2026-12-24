using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class GroupStartupChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly List<string> Report = new List<string>();

    internal static void Mark(string label)
    {
        lock (Report) Report.Add(label + "=" + Clock.ElapsedMilliseconds);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string report = Path.Combine(args[0], args[1] + ".txt");
        try
        {
            Mark("start");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var file = new DataFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopLayoutOrganizer", "layout.xml"));
            Mark("serializer");
            var data = file.Load();
            Mark("config");
            // Read only. No data file is passed to the organizer, so no real desktop
            // attachment, startup registration or writes are performed.
            using (var app = new Organizer(null, data, null, true))
            {
                var windows = (List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app);
                if (windows.Count == 0 || !windows.All(w => w.Visible && w.HasPresentedLayer))
                    throw new InvalidOperationException("Not all groups presented initial frames.");
                Mark("groups");
                var cache = typeof(GroupWindow).GetField("icons", Private);
                Report.Add("initial=" + windows.Sum(w => ((Dictionary<string, Bitmap>)cache.GetValue(w)).Count));
                var pending = typeof(GroupIconLoader).GetField("outstanding", Private);
                while ((int)pending.GetValue(app.GroupIcons) > 0 && Clock.ElapsedMilliseconds < 20000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(2);
                }
                Mark("loaded");
                if ((int)pending.GetValue(app.GroupIcons) != 0) throw new TimeoutException("Icons did not finish.");
                int count = windows.Sum(w => ((Dictionary<string, Bitmap>)cache.GetValue(w)).Count);
                var requested = typeof(GroupWindow).GetField("iconRequests", Private);
                foreach (var window in windows)
                {
                    var requests = (Dictionary<string, GroupIconLoader.Request>)requested.GetValue(window);
                    var images = (Dictionary<string, Bitmap>)cache.GetValue(window);
                    foreach (var path in requests.Keys.Where(path => !images.ContainsKey(path)))
                        Report.Add("unavailable=" + windows.IndexOf(window) + "/" + window.Group.Paths.IndexOf(path));
                }
                Report.Add("windows=" + windows.Count + " icons=" + count);
                // Exclude pixel verification from the startup timer. Always walk the
                // same layout order regardless of when the background reads completed.
                using (var bytes = new MemoryStream())
                using (var hash = System.Security.Cryptography.SHA256.Create())
                {
                    foreach (var window in windows)
                    {
                        var images = (Dictionary<string, Bitmap>)cache.GetValue(window);
                        foreach (var path in window.Group.Paths)
                        {
                            Bitmap bitmap;
                            if (!images.TryGetValue(path, out bitmap)) continue;
                            using (var png = new MemoryStream())
                            {
                                bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                                png.Position = 0;
                                var digest = hash.ComputeHash(png);
                                bytes.Write(digest, 0, digest.Length);
                            }
                        }
                    }
                    bytes.Position = 0;
                    Report.Add("art=" + BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", ""));
                    File.WriteAllBytes(report + ".sha256", bytes.ToArray());
                }
            }
            File.WriteAllText(report, "PASS " + string.Join(" ", Report));
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(report, "FAIL " + error);
            return 1;
        }
    }
}
