using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class GroupWindow
{
    private readonly Timer renameDelay = new Timer();
    private string pendingRename;
    private Form namePopup;

    internal void CancelPendingRename()
    {
        pendingRename = null;
        renameDelay.Stop();
    }

    internal void ItemRenamed(string source, string destination)
    {
        bool changed = SelectedPath == source;
        if (changed) SelectedPath = destination;
        if (DiscardRemovedIcons() || changed) RefreshPanel();
    }

    internal bool DiscardRemovedIcons()
    {
        // A failed size change may still have an older bitmap while awaiting a retry.
        var stale = new HashSet<string>(iconRequests.Keys, StringComparer.Ordinal);
        stale.UnionWith(icons.Keys);
        stale.UnionWith(retriedIcons);
        stale.ExceptWith(Group.Paths);
        foreach (var path in stale)
        {
            iconRequests.Remove(path);
            failedIcons.Remove(path);
            retriedIcons.Remove(path);
            Bitmap old;
            if (icons.TryGetValue(path, out old)) old.Dispose();
            icons.Remove(path);
        }
        if (failedIcons.Count == 0) iconRetry.Stop();
        if (stale.Count > 0)
        {
            hoverItem = -1;
            hoverFade.Change(false);
            toolTip.SetToolTip(this, null);
        }
        return stale.Count > 0;
    }

    private Rectangle LabelBounds(Rectangle cell)
    {
        if (item.Group.ListDisplay)
        {
            int side = Math.Min(ListIcon, Math.Max(1, cell.Width - Px(10)));
            int left = cell.Left + Px(5) + side + Px(9);
            return new Rectangle(left, cell.Top, Math.Max(1, cell.Right - left - Px(5)), cell.Height);
        }
        bool compact = item.Group.Compact;
        int icon = GridIconSide(cell);
        int inset = compact ? Math.Max(Px(2), (cell.Height - icon - Px(31)) / 2) : 0;
        int pad = Px(compact ? 1 : 3);
        return new Rectangle(cell.Left + pad, cell.Top + inset + icon + Px(compact ? 2 : 5),
            Math.Max(1, cell.Width - pad * 2), Px(31));
    }

    private Rectangle RevealItem(int index)
    {
        scrollTimer.Stop();
        var view = ItemViewport();
        var cell = view.Cell(index);
        int delta = cell.Top < view.Area.Top ? cell.Top - view.Area.Top :
            Math.Max(0, cell.Bottom - view.Area.Bottom);
        scrollTarget = scrollOffset = view.Clamp(view.Offset + delta);
        if (delta != 0) RefreshPanel();
        return ItemViewport().Cell(index);
    }

    // Group windows stay non-activating, so the desktop list routes keys for the selected group.
    internal bool HandleItemKey(Keys keys)
    {
        int index = Group.Paths.IndexOf(SelectedPath);
        if (index < 0 || item.Collapsed || namePopup != null) return false;
        renameDelay.Stop();
        int columns = ItemViewport().Columns;
        switch (keys)
        {
            case Keys.Escape: SetSelection(null); return true;
            case Keys.Enter: Organizer.OpenPath(SelectedPath); return true;
            case Keys.F2: BeginItemRename(); return true;
            case Keys.Alt | Keys.Enter:
                ShellItemMenu.SHObjectProperties(Handle, 2, SelectedPath, null);
                return true;
            case Keys.Control | Keys.C:
            case Keys.Control | Keys.Shift | Keys.C:
                DesktopLayerWindow.CopyPaths(new[] { SelectedPath }, (keys & Keys.Shift) != 0);
                return true;
            case Keys.Apps:
            case Keys.Shift | Keys.F10:
                var cell = RevealItem(index);
                ShowMenu(new Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2));
                return true;
            case Keys.Home: index = 0; break;
            case Keys.End: index = Group.Paths.Count - 1; break;
            case Keys.Up: if (index >= columns) index -= columns; break;
            case Keys.Down:
                if (index / columns < (Group.Paths.Count - 1) / columns)
                    index = Math.Min(Group.Paths.Count - 1, index + columns);
                break;
            case Keys.Left: if (index > 0) index--; break;
            case Keys.Right: if (index + 1 < Group.Paths.Count) index++; break;
            default: return false;
        }
        RevealItem(index);
        SetSelection(Group.Paths[index]);
        return true;
    }

    private void BeginItemRename()
    {
        renameDelay.Stop();
        int index = Group.Paths.IndexOf(SelectedPath);
        if (index < 0 || namePopup != null || item.Collapsed || !Visible) return;
        ItemRename edit;
        try { edit = new ItemRename(SelectedPath, Organizer.ItemName(SelectedPath)); }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "无法重命名", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var area = RectangleToScreen(LabelBounds(RevealItem(index)));
        toolTip.Hide(this);
        var work = Screen.FromRectangle(area).WorkingArea;
        bool list = Group.ListDisplay;
        var box = new GroupNameEditor.NameBox {
            AccessibleName = "重命名", Text = edit.Label, Font = label, BorderStyle = BorderStyle.FixedSingle,
            Multiline = true, WordWrap = true, MaxLength = 255, Dock = DockStyle.Fill,
            TextAlign = list ? HorizontalAlignment.Left : HorizontalAlignment.Center
        };
        // The grid is painted with UpdateLayeredWindow. A separate edit window
        // gives the system text control its own caret, focus and IME composition.
        var popup = namePopup = new Form {
            AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, Text = "重命名"
        };
        popup.Controls.Add(box);
        Action resize = delegate {
            int width = Math.Min(work.Width, Math.Max(Px(76), area.Width + Px(6)));
            int height = TextRenderer.MeasureText(box.Text + " ", label, new Size(width - Px(8), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            height = Math.Min(Px(150), Math.Max(label.Height, height) + Px(6));
            int x = area.Left + (area.Width - width) / 2;
            int y = list ? area.Top + (area.Height - height) / 2 : area.Top - Px(2);
            popup.Bounds = new Rectangle(Math.Max(work.Left, Math.Min(work.Right - width, x)),
                Math.Max(work.Top, Math.Min(work.Bottom - height, y)), width, height);
        };
        Action<bool, bool> finish = delegate(bool apply, bool keyboard) {
            if (namePopup != popup || popup.IsDisposed || Disposing) return;
            namePopup = null;
            string value = box.Text;
            popup.Close();
            if (IsDisposed || !Group.Paths.Contains(edit.Source)) return;
            if (apply) context.RenameItem(edit, value, this);
            if (keyboard && !IsDisposed && SelectedPath != null) context.SelectGroupItem(this, SelectedPath);
        };
        box.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (box.Composing || (e.KeyCode != Keys.Escape && e.KeyCode != Keys.Enter)) return;
            e.SuppressKeyPress = true;
            finish(e.KeyCode == Keys.Enter, true);
        };
        popup.Deactivate += delegate { finish(true, false); };
        popup.FormClosed += delegate { if (namePopup == popup) namePopup = null; };
        box.TextChanged += delegate { resize(); };
        resize();
        popup.Show();
        box.Focus();
        box.Select(0, edit.SelectionLength);
    }
}
