using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class GroupDisbandChecks
{
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int bytes, out int size);
    private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int control);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    private static string report;

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private static FieldInfo Field(string name)
    {
        return typeof(Organizer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
    }

    private static void Answer(string title, int button, Action action)
    {
        bool seen = false;
        using (var timer = new Timer { Interval = 20 })
        {
            timer.Tick += delegate {
                EnumThreadWindows(GetCurrentThreadId(), delegate(IntPtr window, IntPtr unused) {
                    var name = new StringBuilder(256);
                    GetWindowText(window, name, name.Capacity);
                    if (name.ToString() != title) return true;
                    timer.Stop();
                    var control = GetDlgItem(window, button);
                    seen = control == IntPtr.Zero ? PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero) :
                        PostMessage(control, 0xf5, IntPtr.Zero, IntPtr.Zero);
                    File.AppendAllText(report, title + " -> " + button + " / " + control + Environment.NewLine);
                    return false;
                }, IntPtr.Zero);
            };
            timer.Start();
            action();
        }
        Require(seen, "Dialog missing: " + title);
    }

    private static void MakeShortcut(string path, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(path);
        try
        {
            link.TargetPath = target;
            link.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static DesktopView.DesktopItem Icon(string path, string name)
    {
        return new DesktopView.DesktopItem { Name = name, Path = path };
    }

    private static void CheckUnassigned(Organizer app, DesktopView.DesktopItem[] inventory, params string[] expected)
    {
        var items = app.UnassignedItems(inventory);
        var paths = items.Where(item => item.Path != null).Select(item => item.Path).ToArray();
        Require(paths.Length == expected.Length && new HashSet<string>(paths, GroupItems.PathComparer).SetEquals(expected),
            "Wrong unassigned membership: " + string.Join(", ", paths));
        if (inventory != null)
            Require(items.Count(item => item.Path == null) == inventory.Count(item => item.Path == null),
                "Native system icons disappeared.");
    }

    private static Organizer Start(OrganizerData data, DataFile file, params string[] desktopFolders)
    {
        // A null file at construction keeps Explorer filtering, the desktop hook and startup registration disabled.
        var app = new Organizer(null, data, null, true);
        ((Timer)Field("timer").GetValue(app)).Stop();
        Field("file").SetValue(app, file);
        ((HashSet<string>)Field("desktopFolders").GetValue(app)).UnionWith(desktopFolders);
        return app;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 2) return 2;
        report = Path.Combine(args[0], args[1] + ".txt");
        string root = Path.Combine(args[0], args[1] + "-fixture");
        try
        {
            int size;
            var desktop = new StringBuilder(256);
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desktop, 512, out size) &&
                desktop.ToString().StartsWith("GalleryQa", StringComparison.Ordinal), "Requires a private QA desktop.");
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Directory.CreateDirectory(root);
            Run(root);
            File.WriteAllText(report, "PASS disband/cancel/write rollback; desktop, public and external references; " +
                "restart/reassign; original files, folders and shortcuts; rename");
            return 0;
        }
        catch (Exception error) { File.WriteAllText(report, error.ToString()); return 1; }
    }

    private static void Run(string root)
    {
        string desktop = Directory.CreateDirectory(Path.Combine(root, "user-desktop")).FullName;
        string shared = Directory.CreateDirectory(Path.Combine(root, "public-desktop")).FullName;
        string external = Directory.CreateDirectory(Path.Combine(root, "external")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(external, "folder")).FullName;
        string document = Path.Combine(external, "document.txt"), inside = Path.Combine(folder, "inside.txt");
        string userLink = Path.Combine(desktop, "same.lnk"), publicLink = Path.Combine(shared, "same.lnk");
        string outsideLink = Path.Combine(external, "same.lnk");
        File.WriteAllText(document, "external file");
        File.WriteAllText(inside, "folder contents");
        foreach (var path in new[] { userLink, publicLink, outsideLink }) MakeShortcut(path, document);
        var originals = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var inventory = new[] { Icon(userLink, "用户入口"), Icon(userLink.ToUpperInvariant(), "重复行"),
            Icon(publicLink, "公共入口"), Icon(null, "此电脑") };
        var source = new Group { Name = "来源", Paths = { document, userLink, publicLink, outsideLink, folder,
            folder + Path.DirectorySeparatorChar, document.ToUpperInvariant(), inside } };
        var target = new Group { Name = "保留", Paths = { inside } };
        var data = new OrganizerData { Groups = { source, target } };
        data.Profiles.Add(new Profile { Key = "old-monitor", Positions = {
            new Position { GroupId = source.Id }, new Position { GroupId = target.Id } } });
        string config = Path.Combine(root, "settings.xml");
        var file = new DataFile(config);
        file.Save(data);
        // Older versions had no UnassignedPaths element.
        var previousXml = File.ReadAllText(config).Replace("<UnassignedPaths />", "");
        File.WriteAllText(config, previousXml);
        Require(new DataFile(config).Load().UnassignedPaths.Count == 0, "Cannot open pre-upgrade data.");
        var expected = new[] { document, userLink, publicLink, outsideLink, folder };
        using (var app = Start(data, file, desktop, shared))
        {
            CheckUnassigned(app, inventory);
            Answer("解散格子", 2, () => app.DeleteGroup(source, null));
            Require(data.Groups[0] == source && File.ReadAllText(config) == previousXml, "Cancel modified the grid.");
            Directory.CreateDirectory(config + ".pending");
            Answer("布局保存失败", 1, () => Answer("解散格子", 1, () => app.DeleteGroup(source, null)));
            Require(data.Groups.SequenceEqual(new[] { source, target }) && data.Profiles[0].Positions.Count == 2 &&
                data.UnassignedPaths.Count == 0 && File.ReadAllText(config) == previousXml, "Disband rollback failed.");
            Answer("布局保存失败", 1, () => Require(!app.TryRenameGroup(source, "失败", null), "Rename should fail."));
            Require(source.Name == "来源", "Rename failed to roll back.");
            Directory.Delete(config + ".pending");
            Require(!app.TryRenameGroup(source, "  ", null) && !app.TryRenameGroup(source, new string('x', 65), null) &&
                app.TryRenameGroup(source, "  新名称  ", null) && new DataFile(config).Load().Groups[0].Name == "新名称",
                "Rename validation or persistence failed.");
            Field("nextIconCheck").SetValue(app, long.MaxValue);
            Answer("解散格子", 1, () => app.DeleteGroup(source, null));
            Require((long)Field("nextIconCheck").GetValue(app) == 0 && data.Groups.Single() == target &&
                data.Profiles[0].Positions.Single().GroupId == target.Id, "Released desktop icons or layout are stale.");
            CheckUnassigned(app, inventory, expected);
            CheckUnassigned(app, new DesktopView.DesktopItem[0], expected);
            CheckUnassigned(app, null, expected);
            Require(app.UnassignedItems(inventory).Single(item => item.Path == userLink).Name == "用户入口",
                "Duplicate paths replaced the desktop display name.");
        }
        var restored = new DataFile(config).Load();
        target = restored.Groups.Single();
        using (var app = Start(restored, file, desktop, shared))
        {
            CheckUnassigned(app, inventory, expected);
            var before = File.ReadAllBytes(config);
            Directory.CreateDirectory(config + ".pending");
            Answer("布局保存失败", 1, () => Require(!app.ChangeMembership(null, target, new[] { document }, null),
                "Assignment should fail."));
            CheckUnassigned(app, inventory, expected);
            Require(before.SequenceEqual(File.ReadAllBytes(config)) && target.Paths.SequenceEqual(new[] { inside }),
                "Failed assignment changed the group or saved XML.");
            Directory.Delete(config + ".pending");
            Require(app.ChangeMembership(null, target, new[] { document, publicLink }, null), "Cannot reassign.");
            app.AddPaths(target, new[] { outsideLink });
            CheckUnassigned(app, inventory, userLink, folder);
            Require(app.ChangeMembership(target, null, new[] { document }, null), "Cannot release one item.");
            CheckUnassigned(app, inventory, userLink, folder, document);
        }
        restored = new DataFile(config).Load();
        using (var app = Start(restored, file, desktop, shared))
        {
            CheckUnassigned(app, inventory, userLink, folder, document);
            Require(new HashSet<string>(restored.Groups.Single().Paths, GroupItems.PathComparer)
                .SetEquals(new[] { inside, publicLink, outsideLink }), "Reassignment did not survive restart.");
            Answer("解散格子", 1, () => app.DeleteGroup(restored.Groups.Single(), null));
            CheckUnassigned(app, inventory, expected.Concat(new[] { inside }).ToArray());
            Require(new DataFile(config).Load().Groups.Count == 0, "Empty desktop recreated a group.");
        }
        var untouched = new[] { desktop, shared, external }.SelectMany(dir =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories)).ToArray();
        Require(untouched.Length == originals.Count && untouched.All(path =>
            originals.ContainsKey(path) && originals[path].SequenceEqual(File.ReadAllBytes(path))),
            "Original files, shortcuts or folder contents changed.");
        // Simulate changes made by the user after the application has released its references.
        string renamed = Path.Combine(desktop, "renamed.lnk");
        File.Move(userLink, renamed);
        File.Delete(publicLink);
        File.Delete(document);
        restored = new DataFile(config).Load();
        using (var app = Start(restored, file, desktop, shared))
        {
            CheckUnassigned(app, new[] { Icon(renamed, "重命名后") }, renamed, outsideLink, document, folder, inside);
            CheckUnassigned(app, null, outsideLink, document, folder, inside);
        }
    }
}
