using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class GroupItemDrag
{
    public readonly Group Source;
    public readonly string Path;

    public GroupItemDrag(Group source, string path)
    {
        Source = source;
        Path = path;
    }
}

internal static class GroupItems
{
    // Compare filesystem references without following shortcuts or resolving their targets.
    internal static readonly IEqualityComparer<string> PathComparer = new ReferencePathComparer();

    private sealed class ReferencePathComparer : IEqualityComparer<string>
    {
        private static string Key(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            try
            {
                if (!Path.IsPathRooted(path)) return path;
                string full = Path.GetFullPath(path);
                return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
            }
            catch (ArgumentException) { return path; }
            catch (NotSupportedException) { return path; }
            catch (PathTooLongException) { return path; }
        }

        public bool Equals(string left, string right)
        {
            return StringComparer.OrdinalIgnoreCase.Equals(left, right) ||
                StringComparer.OrdinalIgnoreCase.Equals(Key(left), Key(right));
        }

        public int GetHashCode(string path)
        {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(Key(path));
        }
    }

    public static bool Move(Group source, Group target, string path, int insertAt)
    {
        int original = source.Paths.FindIndex(p => PathComparer.Equals(p, path));
        if (original < 0) return false;
        bool sameGroup = source == target;
        insertAt = Math.Max(0, Math.Min(insertAt, target.Paths.Count));
        if (sameGroup)
        {
            if (original < insertAt) insertAt--;
            if (original == insertAt) return false;
        }
        else if (target.Paths.Exists(p => PathComparer.Equals(p, path)))
        {
            return false;
        }
        string value = source.Paths[original];
        source.Paths.RemoveAt(original);
        target.Paths.Insert(insertAt, value);
        return true;
    }

    public static HashSet<string> AssignedPaths(IEnumerable<Group> groups)
    {
        var paths = new HashSet<string>(PathComparer);
        foreach (var group in groups) paths.UnionWith(group.Paths);
        return paths;
    }

    internal static List<string> ReleasedPaths(OrganizerData data, IEnumerable<string> released)
    {
        var seen = AssignedPaths(data.Groups);
        return data.UnassignedPaths.Concat(released)
            .Where(path => !string.IsNullOrWhiteSpace(path) && seen.Add(path)).ToList();
    }

    internal static bool OnDesktop(string path, HashSet<string> desktopFolders)
    {
        return desktopFolders.Contains(Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
    }

    internal static DesktopView.DesktopItem[] UnassignedItems(OrganizerData data, DesktopView.DesktopItem[] desktop,
        HashSet<string> desktopFolders)
    {
        var seen = AssignedPaths(data.Groups);
        var items = new List<DesktopView.DesktopItem>();
        if (desktop != null)
            foreach (var item in desktop)
                if (item.Path == null || seen.Add(item.Path)) items.Add(item);
        foreach (string path in data.UnassignedPaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(path)) continue;
            if (OnDesktop(path, desktopFolders) && !File.Exists(path) && !Directory.Exists(path)) continue;
            items.Add(new DesktopView.DesktopItem { Path = path, Name = Organizer.ItemName(path) });
        }
        return items.ToArray();
    }

    public static bool Add(Group group, IEnumerable<string> paths, int insertAt, Func<string, bool> exists)
    {
        insertAt = Math.Max(0, Math.Min(insertAt, group.Paths.Count));
        var already = new HashSet<string>(group.Paths, PathComparer);
        bool changed = false;
        foreach (string path in paths)
        {
            if (!exists(path) || !already.Add(path)) continue;
            group.Paths.Insert(insertAt++, path);
            changed = true;
        }
        return changed;
    }
}
