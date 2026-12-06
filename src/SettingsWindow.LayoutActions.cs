using System.Drawing;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private void AttachLayoutMenu(LayoutListBox list)
    {
        var menu = new ContextMenuStrip();
        list.ContextMenuStrip = menu;
        NamedLayout target = null;
        LayoutChoice detailTarget = null;
        var details = (ToolStripMenuItem)menu.Items.Add("查看布局详情…", null, delegate { ShowLayoutDetails(detailTarget); });
        details.ShortcutKeyDisplayString = "Alt+Enter";
        menu.Items.Add("恢复此布局", null, delegate { RestoreOnPanel(target); });
        menu.Items.Add("用当前桌面更新此布局…", null, delegate { SavedLayoutChanged(organizer.UpdateLayout(target, this)); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("重命名…", null, delegate { SavedLayoutChanged(organizer.RenameLayout(target, this)); });
        menu.Items.Add("创建副本", null, delegate { SavedLayoutChanged(organizer.DuplicateLayout(target, this)); });
        menu.Items.Add(new ToolStripSeparator());
        var up = menu.Items.Add("上移", null, delegate { SavedLayoutChanged(organizer.MoveLayout(target, -1, this)); });
        var down = menu.Items.Add("下移", null, delegate { SavedLayoutChanged(organizer.MoveLayout(target, 1, this)); });
        menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            int index = list.SelectedIndex;
            if (index < 0) { e.Cancel = true; return; }
            detailTarget = (LayoutChoice)list.Items[index];
            target = detailTarget.Layout;
            up.Enabled = index > 0;
            down.Enabled = index + 1 < list.Items.Count;
        };
        list.Disposed += delegate { menu.Dispose(); };
    }

    private sealed partial class LayoutListBox : ListBox
    {
        private LayoutChoice pressedCard;
        private LayoutChoice pressedDetails;

        internal int RowAt(Point point)
        {
            if (!ClientRectangle.Contains(point)) return -1;
            int row = IndexFromPoint(point);
            return row >= 0 && CardBounds(GetItemRectangle(row)).Contains(point) ? row : -1;
        }

        private void ShowSelectedMenu()
        {
            int index = SelectedIndex;
            if (index < 0) return;
            if (!ClientRectangle.IntersectsWith(GetItemRectangle(index))) TopIndex = index;
            var row = Rectangle.Intersect(ClientRectangle, GetItemRectangle(index));
            ContextMenuStrip.Show(this, new Point(row.Left + 4, row.Bottom));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Alt | Keys.Enter) && SelectedItem is LayoutChoice)
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0) owner.ShowLayoutDetails((LayoutChoice)SelectedItem);
                return true;
            }
            if (keyData == Keys.Enter && SelectedIndex >= 0)
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0) owner.RestoreSelectedLayout();
                return true;
            }
            if (keyData != Keys.Apps && keyData != (Keys.Shift | Keys.F10))
                return base.ProcessCmdKey(ref msg, keyData);
            ShowSelectedMenu();
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_CONTEXTMENU = 0x007b, WM_RBUTTONDOWN = 0x0204;
            const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONDBLCLK = 0x0203;
            if (m.Msg == WM_CONTEXTMENU)
            {
                int packed = unchecked((int)m.LParam.ToInt64());
                if (packed == -1)
                {
                    ShowSelectedMenu();
                    return;
                }
                var anchor = PointToClient(UnpackPoint(packed));
                int index = RowAt(anchor);
                if (index < 0) return;
                Focus();
                SelectedIndex = index;
                ContextMenuStrip.Show(this, anchor);
                return;
            }
            const int WM_LBUTTONUP = 0x0202, WM_CANCELMODE = 0x001f, WM_CAPTURECHANGED = 0x0215;
            if (m.Msg == WM_RBUTTONDOWN || m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
            {
                var point = UnpackPoint(unchecked((int)m.LParam.ToInt64()));
                int row = RowAt(point);
                pressedDetails = null;
                pressedCard = row >= 0 && m.Msg == WM_LBUTTONDOWN ? (LayoutChoice)Items[row] : null;
                if (row < 0) return;
                if (m.Msg != WM_RBUTTONDOWN && DetailsBounds(CardBounds(GetItemRectangle(row))).Contains(point))
                {
                    pressedCard = null;
                    Focus();
                    SelectedIndex = row;
                    pressedDetails = (LayoutChoice)Items[row];
                    Capture = true;
                    return;
                }
            }
            if (m.Msg == WM_LBUTTONUP)
            {
                var pressed = pressedCard;
                pressedCard = null;
                var point = UnpackPoint(unchecked((int)m.LParam.ToInt64()));
                int row = RowAt(point);
                bool overDetails = row >= 0 && DetailsBounds(CardBounds(GetItemRectangle(row))).Contains(point);
                if (pressedDetails != null)
                {
                    var choice = pressedDetails;
                    pressedDetails = null;
                    Capture = false;
                    if (overDetails && Items[row] == choice) owner.ShowLayoutDetails(choice);
                    return;
                }
                bool apply = !overDetails && pressed != null && row >= 0 && Items[row] == pressed;
                base.WndProc(ref m);
                if (apply && SelectedItem == pressed) owner.RestoreOnPanel(pressed.Layout);
                return;
            }
            if (m.Msg == WM_CANCELMODE || m.Msg == WM_CAPTURECHANGED) { pressedCard = null; pressedDetails = null; }
            base.WndProc(ref m);
        }

        private static Point UnpackPoint(int packed)
        {
            return new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
        }
    }
}
