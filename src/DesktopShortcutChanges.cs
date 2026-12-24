using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

// Explorer's inventory can keep the same name, path and position after a
// shortcut is replaced. File events only mark paths; all UI work stays on Tick.
internal sealed class DesktopShortcutChanges : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
    private readonly Dictionary<string, long> pending = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch clock = Stopwatch.StartNew();

    internal DesktopShortcutChanges(IEnumerable<string> folders)
    {
        foreach (string folder in folders)
        {
            if (string.IsNullOrEmpty(folder) || folder.StartsWith(@"\")) continue;
            var watcher = new FileSystemWatcher();
            try
            {
                watcher.Path = folder;
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Renamed += Changed;
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception error)
            {
                watcher.Dispose();
                if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException ||
                    error is System.ComponentModel.Win32Exception || error is System.Security.SecurityException)) throw;
                Trace.WriteLine(error);
            }
        }
    }

    private void Changed(object sender, FileSystemEventArgs args)
    {
        string path = args.FullPath;
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return;
        lock (pending) pending[path] = clock.ElapsedMilliseconds + 180;
    }

    internal string[] TakeReady()
    {
        lock (pending)
        {
            if (pending.Count == 0) return null;
            long now = clock.ElapsedMilliseconds;
            var ready = pending.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray();
            foreach (var path in ready) pending.Remove(path);
            return ready.Length == 0 ? null : ready;
        }
    }

    public void Dispose()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }
}
