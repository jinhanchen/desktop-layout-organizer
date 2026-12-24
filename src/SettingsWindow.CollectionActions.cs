using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private void BeginDetailRename()
    {
        Group group = current;
        if (group == null || activePage != ManagementPage.Collection || title.Parent.Controls.OfType<TextBox>().Any()) return;
        GroupNameEditor.Begin(title.Parent, title.Bounds, title.Font, group.Name, delegate(string name) {
            if (organizer.TryRenameGroup(group, name, this) && current == group &&
                activePage == ManagementPage.Collection) title.Text = group.Name;
        });
    }

    private void AttachCollectionMenu()
    {
        var menu = new ContextMenuStrip();
        var moveTo = new ToolStripMenuItem();
        var release = new ToolStripMenuItem("移出格子", null, delegate { ApplyMove(null); });
        menu.Items.AddRange(new ToolStripItem[] { moveTo, release });
        menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            if (activePage != ManagementPage.Collection || SelectedPaths().Length == 0)
            {
                e.Cancel = true;
                return;
            }
            while (moveTo.DropDownItems.Count > 0) moveTo.DropDownItems[0].Dispose();
            foreach (var group in groups.Where(group => group != current))
                moveTo.DropDownItems.Add(group.Name.Replace("&", "&&"), null, delegate { ApplyMove(group); }).Tag = group;
            moveTo.Text = current == null ? "移入格子" : "移动到";
            moveTo.Enabled = moveTo.DropDownItems.Count != 0;
            release.Visible = current != null;
            e.Cancel = !moveTo.Enabled && current == null;
        };
        items.ContextMenuStrip = menu;
        items.Disposed += delegate { menu.Dispose(); };
    }

    private sealed partial class LaunchListView
    {
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys != Keys.Apps && keys != (Keys.Shift | Keys.F10))
                return base.ProcessCmdKey(ref msg, keys);
            CancelClick();
            ShowCollectionMenu(new IntPtr(-1));
            return true;
        }

        private void ShowCollectionMenu(IntPtr packed)
        {
            Point anchor;
            if (packed.ToInt64() == -1)
            {
                if (SelectedItems.Count == 0) return;
                var target = FocusedItem != null && FocusedItem.Selected ? FocusedItem : SelectedItems[0];
                target.EnsureVisible();
                var bounds = Rectangle.Intersect(ClientRectangle, target.Bounds);
                anchor = new Point(bounds.Left + 2, Math.Min(ClientSize.Height - 1, bounds.Bottom));
            }
            else
            {
                int coordinates = unchecked((int)packed.ToInt64());
                anchor = PointToClient(new Point((short)coordinates, (short)(coordinates >> 16)));
                ShowCollectionMenuAt(anchor);
                return;
            }
            ContextMenuStrip.Show(this, anchor);
        }

        private void ShowCollectionMenuAt(Point anchor)
        {
            var target = GetItemAt(anchor.X, anchor.Y);
            if (target == null || !(target.Tag is string)) return;
            Focus();
            if (!target.Selected)
            {
                SelectedItems.Clear();
                target.Selected = true;
            }
            target.Focused = true;
            ContextMenuStrip.Show(this, anchor);
        }
    }
}
