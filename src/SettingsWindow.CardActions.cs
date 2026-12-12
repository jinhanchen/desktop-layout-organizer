using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private static readonly string[] SymbolKeys = { "", "grid", "folder", "star", "work", "code", "music", "game", "layers",
        "spark", "person", "branch", "bot", "apps", "sun" };
    private static readonly string[] SymbolNames = { "自动", "网格", "文件夹", "星标", "工作", "代码", "音乐", "游戏", "图层",
        "星芒", "个人", "分支", "机器人", "程序", "太阳" };

    internal static ContextMenuStrip CreateSymbolMenu(Group group, Font font, int side, Action<string> select)
    {
        var menu = new ContextMenuStrip { AccessibleName = "更换图标", ShowCheckMargin = true, Font = font,
            ImageScalingSize = new Size(side, side) };
        for (int i = 0; i < SymbolKeys.Length; i++)
        {
            string key = SymbolKeys[i];
            var icon = new Bitmap(side, side);
            using (var g = Graphics.FromImage(icon))
                AppearanceStyle.DrawBadge(g, new Rectangle(0, 0, side, side),
                    key.Length == 0 ? AppearanceStyle.AutomaticSymbol(group.Name) : key,
                    Glass.BaseColor, SystemInformation.HighContrast);
            var choice = new ToolStripMenuItem(SymbolNames[i], icon) {
                AccessibleName = SymbolNames[i], Checked = key == group.Symbol
            };
            choice.Click += delegate { select(key); };
            menu.Items.Add(choice);
            choice.Disposed += delegate { icon.Dispose(); };
        }
        return menu;
    }

    private sealed partial class GalleryView
    {
        private ContextMenuStrip symbolMenu;
        private TextBox nameEditor;
        private Group editingGroup;

        private void MeasureHeader(Graphics graphics, GallerySection section, int top, int width)
        {
            int pad = Px(12), gap = Px(6), row = Px(48), height = Px(31), buttonTop = top + (row - height) / 2;
            int left = pad + Px(34), right = width - pad;
            int appearance = TextRenderer.MeasureText(graphics, section.Appearance.ActionText, Font).Width + Px(14);
            int edit = TextRenderer.MeasureText(graphics, section.Manage.ActionText, Font).Width + Px(34);
            int delete = TextRenderer.MeasureText(graphics, section.Delete.ActionText, Font).Width + Px(14);
            int count = TextRenderer.MeasureText(graphics, section.CountText, countFont).Width;
            int buttonsWidth = appearance + edit + delete + 2 * gap;
            bool twoRows = right - buttonsWidth - left < Px(94) + count + 2 * gap;
            int buttonsLeft = Math.Max(pad, right - buttonsWidth);
            if (twoRows) buttonTop += row - Px(5);
            section.HeaderHeight = twoRows ? row * 2 - Px(5) : row;
            section.Delete.Bounds = new Rectangle(right - delete, buttonTop, delete, height);
            section.Manage.Bounds = new Rectangle(section.Delete.Bounds.Left - gap - edit, buttonTop, edit, height);
            section.Appearance.Bounds = new Rectangle(buttonsLeft, buttonTop,
                Math.Max(1, section.Manage.Bounds.Left - gap - buttonsLeft), height);

            int titleRight = twoRows ? right : buttonsLeft - gap;
            int available = Math.Max(1, titleRight - left);
            int title = Math.Max(1, Math.Min(TextRenderer.MeasureText(graphics, section.Group.Name, heading).Width + Px(6),
                available - count - gap));
            var name = new Rectangle(left, top + (row - height) / 2, title, height);
            section.Rename.Bounds = name;
            section.EditorBounds = new Rectangle(left, name.Top, available, height);
            section.Symbol.Bounds = new Rectangle(pad, name.Top, Px(30), height);
            section.Count = new Rectangle(name.Right + gap, top, Math.Min(count, Math.Max(0, titleRight - name.Right - gap)), row);
        }

        private void PaintHeaderAction(Graphics graphics, GalleryEntry entry, Rectangle box)
        {
            if (entry.Action == GalleryAction.Symbol)
            {
                int side = Px(22);
                var badge = new Rectangle(box.Left + (box.Width - side) / 2, box.Top + (box.Height - side) / 2, side, side);
                var tint = owner.organizer.GroupAccent(entry.Group);
                AppearanceStyle.DrawBadge(graphics, badge, AppearanceStyle.EffectiveSymbol(entry.Group),
                    tint, SystemInformation.HighContrast);
                return;
            }
            if (entry.Action == GalleryAction.Rename)
            {
                box.Inflate(-Px(3), 0);
                TextRenderer.DrawText(graphics, entry.Group.Name, heading, box, Ink, Line);
                return;
            }
            if (entry.Action == GalleryAction.Edit)
            {
                int side = Px(15);
                DrawMark(graphics, Mark.Pencil, new Rectangle(box.Left + Px(8), box.Top + (box.Height - side) / 2, side, side), Ink);
                box.X += side + Px(6);
                box.Width -= side + Px(6);
            }
            TextRenderer.DrawText(graphics, entry.ActionText, Font, box, Ink, Line | TextFormatFlags.HorizontalCenter);
        }

        private void BeginNameEdit(GalleryEntry entry)
        {
            if (nameEditor != null && editingGroup == entry.Group) { nameEditor.Focus(); return; }
            Focus();
            var section = Sections.Find(s => s.Group == entry.Group);
            if (section == null) return;
            EnsureVisible(section.Rename);
            SetKeyboard(section.Rename);
            var bounds = section.EditorBounds;
            bounds.Offset(0, AutoScrollPosition.Y);
            editingGroup = entry.Group;
            nameEditor = GroupNameEditor.Begin(this, bounds, heading, entry.Group.Name, delegate(string value) {
                if (owner.organizer.TryRenameGroup(entry.Group, value, owner)) owner.SyncGroups();
            });
            nameEditor.Disposed += delegate { nameEditor = null; editingGroup = null; };
        }

        private void PositionNameEditor()
        {
            if (nameEditor == null || nameEditor.IsDisposed) return;
            nameEditor.Font = heading;
            var section = Sections.Find(s => s.Group == editingGroup);
            if (section == null) { nameEditor.Dispose(); return; }
            var bounds = section.EditorBounds;
            bounds.Offset(0, AutoScrollPosition.Y);
            nameEditor.SetBounds(bounds.X, bounds.Y, bounds.Width, nameEditor.Height);
        }

        private void ShowSymbolMenu(GalleryEntry entry)
        {
            if (symbolMenu != null) symbolMenu.Dispose();
            EnsureVisible(entry);
            var menu = CreateSymbolMenu(entry.Group, Font, Px(20), key => {
                if (owner.organizer.SetGroupAppearance(entry.Group, key, entry.Group.AccentColor, owner))
                    Redraw(entry);
            });
            symbolMenu = menu;
            menu.Closed += delegate {
                if (IsHandleCreated && !Disposing && !IsDisposed)
                    BeginInvoke(new Action(menu.Dispose));
            };
            menu.Disposed += delegate { if (symbolMenu == menu) symbolMenu = null; };
            var anchor = ViewBounds(entry);
            menu.Show(this, new Point(anchor.Left, anchor.Bottom));
        }
    }
}
