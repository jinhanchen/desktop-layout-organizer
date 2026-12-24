using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Edit the directory entry itself. Never resolve a shortcut or use its target as a filename.
internal sealed class ItemRename
{
    internal readonly string Source, Label;
    internal readonly int SelectionLength;
    private readonly string hiddenSuffix;
    private readonly bool directory;

    internal ItemRename(string path, string caption)
    {
        if (!Path.IsPathRooted(path) || path.TrimEnd('\\').Length <= Path.GetPathRoot(path).TrimEnd('\\').Length)
            throw new IOException("无法重命名此项目。");
        Source = path.TrimEnd('\\');
        directory = (File.GetAttributes(Source) & FileAttributes.Directory) != 0;
        string leaf = Path.GetFileName(Source);
        string ext = directory ? "" : Path.GetExtension(leaf);
        string stem = leaf.Substring(0, leaf.Length - ext.Length);
        bool hidden = stem.Length > 0 && (string.Equals(stem, caption, StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase));
        hiddenSuffix = hidden ? ext : "";
        Label = hidden ? stem : leaf;
        SelectionLength = stem.Length == 0 ? leaf.Length : stem.Length;
    }

    internal string Destination(string value)
    {
        string name = value.Trim();
        if (name.Length == 0 || name.EndsWith(".", StringComparison.Ordinal) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Length + hiddenSuffix.Length > 255)
            throw new IOException("请输入有效的名称，不能包含路径、特殊字符或以句点结尾。");
        return Path.Combine(Path.GetDirectoryName(Source), name + hiddenSuffix);
    }

    internal bool ChangesType(string destination)
    {
        return !directory && hiddenSuffix.Length == 0 && Path.GetExtension(Source).Length != 0 &&
            !string.Equals(Path.GetExtension(Source), Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase);
    }

    // Flags 0: same directory only, no copy across volumes and no overwrite.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string source, string destination, int flags);

    private static void Move(string source, string destination)
    {
        if (MoveFileEx(source, destination, 0)) return;
        int code = Marshal.GetLastWin32Error();
        if (code == 80 || code == 183) throw new IOException("该位置已有同名项目，请换一个名称。");
        throw new Win32Exception(code);
    }

    internal void Commit(string destination, OrganizerData data, Action save)
    {
        if (Source == destination) return;
        if (!string.Equals(Path.GetDirectoryName(Source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("只能在原文件夹中重命名。");
        var changes = new List<Action<bool>>();
        foreach (var paths in data.Groups.Select(group => group.Paths).Concat(new[] { data.UnassignedPaths }))
        {
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                if (string.IsNullOrEmpty(path)) continue;
                bool self = GroupItems.PathComparer.Equals(path, Source);
                if (!self && (!directory || !path.StartsWith(Source + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    if (GroupItems.PathComparer.Equals(path, destination))
                        throw new IOException("该名称已被其他桌面引用使用，请换一个名称。");
                    continue;
                }
                int index = i;
                string updated = self ? destination : destination + path.Substring(Source.Length);
                changes.Add(forward => paths[index] = forward ? updated : path);
            }
        }
        Move(Source, destination);
        if (changes.Count == 0) return;
        foreach (var change in changes) change(true);
        try { save(); }
        catch (Exception error)
        {
            try { Move(destination, Source); }
            catch (Exception rollback)
            {
                throw new IOException("布局保存失败，文件已改名为 " + destination + "，无法恢复原名。\n" +
                    rollback.Message, error);
            }
            foreach (var change in changes) change(false);
            throw;
        }
    }
}

internal sealed partial class Organizer
{
    internal string RenameItem(ItemRename edit, string value, IWin32Window owner)
    {
        if (disposed || string.IsNullOrWhiteSpace(value) || value.Trim() == edit.Label) return null;
        try
        {
            string destination = edit.Destination(value);
            if (edit.ChangesType(destination) && MessageBox.Show(owner,
                "更改扩展名可能导致文件不可用。确定要更改吗？", "重命名", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return null;
            edit.Commit(destination, data, delegate { if (file != null) file.Save(data); });
            // An inventory read already in flight can still contain the old path.
            renameRevision++;
            nextIconCheck = 0;
            foreach (var window in windows) window.ItemRenamed(edit.Source, destination);
            if (manager != null) manager.SyncGroups();
            return destination;
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, error.Message, "无法重命名", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }
}
