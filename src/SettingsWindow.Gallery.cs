using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private enum GalleryAction { Item, Symbol, Rename, Appearance, Edit, Delete }

    // Item geometry stays in document coordinates. Scrolling changes only the viewport origin.
    private sealed class GalleryEntry
    {
        public string Path, Name;
        public Group Group;
        public Rectangle Bounds;
        public int Icon;
        public GalleryAction Action;
        public string ActionText;
    }

    private sealed class GallerySection
    {
        public Group Group;
        public string MenuLabel;
        public Rectangle Bounds, Count, EditorBounds;
        public int HeaderHeight;
        public GalleryEntry Symbol, Rename, Appearance, Manage, Delete;
        public GalleryEntry[] HeaderActions;
        public GalleryEntry[] Items;
        public string CountText { get { return Items.Length == 0 ? "格子为空" : Items.Length + " 个项目"; } }
        public IEnumerable<string> ItemNames { get { return Items.OrderBy(i => i.Bounds.Left)
            .ThenBy(i => i.Bounds.Top).Select(i => i.Name); } }

        public GallerySection(Group group)
        {
            Group = group;
            Symbol = HeaderEntry(GalleryAction.Symbol, "更换图标");
            Rename = HeaderEntry(GalleryAction.Rename, "重命名");
            Appearance = HeaderEntry(GalleryAction.Appearance, "格子外观");
            Manage = HeaderEntry(GalleryAction.Edit, "编辑");
            Delete = HeaderEntry(GalleryAction.Delete, "删除格子");
            HeaderActions = new[] { Symbol, Rename, Appearance, Manage, Delete };
            Items = group.Paths.Select(path => new GalleryEntry { Group = group, Path = path,
                Name = Organizer.ItemName(path), ActionText = "打开" }).ToArray();
        }

        private GalleryEntry HeaderEntry(GalleryAction action, string text)
        {
            return new GalleryEntry { Group = Group, Action = action, ActionText = text,
                Name = text + "「" + Group.Name + "」" };
        }
    }

    private sealed partial class GalleryView : ScrollableControl
    {
        private readonly SettingsWindow owner;
        private Font heading { get { return owner.PanelFont(13, FontStyle.Bold); } }
        private Font countFont { get { return owner.PanelFont(9); } }
        internal readonly List<GallerySection> Sections = new List<GallerySection>();
        private readonly List<GalleryEntry> actions = new List<GalleryEntry>();
        private readonly Dictionary<Rectangle, BufferedGraphics> itemBands = new Dictionary<Rectangle, BufferedGraphics>();
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, int operation);
        private GalleryEntry hover, pressed, keyboard;
        private GalleryEntry contextEntry;
        private Point? pointerOnScreen;
        private readonly ItemHover hoverFade;
        private Keys activationKey;
        private Point pressPoint;
        private bool sizing;
        private int lastWidth, lastDpi, columns;
        private const TextFormatFlags Names = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter;
        private const TextFormatFlags Line = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        internal GalleryView(SettingsWindow owner)
        {
            this.owner = owner;
            hoverFade = new ItemHover(delegate { Redraw(hover); });
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            AutoScroll = true;
            TabStop = true;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            AccessibleRole = AccessibleRole.List;
            AccessibleName = "全部格子和项目";
        }

        private int Px(int value) { return owner.ScalePixels(value); }

        internal void Reload(IList<Group> groups)
        {
            int offset = -AutoScrollPosition.Y;
            contextEntry = null;
            CancelPress();
            activationKey = Keys.None;
            UpdateHover(null);
            var previousKeyboard = keyboard;
            keyboard = null;
            Sections.Clear();
            actions.Clear();
            var numbers = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            var totals = groups.GroupBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.CurrentCultureIgnoreCase);
            foreach (var group in groups)
            {
                int index;
                numbers.TryGetValue(group.Name, out index);
                numbers[group.Name] = ++index;
                var section = new GallerySection(group) {
                    MenuLabel = group.Name + (totals[group.Name] > 1 ? "（" + index + "）" : "") + " · " + group.Paths.Count + " 项" };
                actions.AddRange(section.HeaderActions);
                actions.AddRange(section.Items);
                Sections.Add(section);
                foreach (var entry in section.Items) entry.Icon = owner.GetCatalogIcon(entry.Path, entry);
            }
            lastWidth = -1;
            Measure();
            AutoScrollPosition = new Point(0, offset);
            if (previousKeyboard != null)
                SetKeyboard(actions.FirstOrDefault(i => i.Group == previousKeyboard.Group &&
                    i.Action == previousKeyboard.Action && i.Path == previousKeyboard.Path));
            RefreshPointerTarget();
            AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
            Invalidate();
        }

        internal void Measure()
        {
            if (sizing || owner == null || Width < 16) return;
            int width = Math.Max(1, Width - SystemInformation.VerticalScrollBarWidth - Px(3));
            if (lastWidth == width && lastDpi == owner.scaleDpi) return;
            sizing = true;
            try
            {
                lastWidth = width;
                lastDpi = owner.scaleDpi;
                ClearBands();
                int pad = Px(16), gap = Px(8), area = Math.Max(1, width - 2 * pad);
                columns = area >= Px(470) ? 3 : area >= Px(270) ? 2 : 1;
                int cellWidth = Math.Max(1, (area - (columns - 1) * gap) / columns), top = 0;
                using (var graphics = CreateGraphics())
                foreach (var section in Sections)
                {
                    MeasureHeader(graphics, section, top, width);
                    int header = section.HeaderHeight;
                    int y = top + header + Px(6), rows = (section.Items.Length + columns - 1) / columns;
                    for (int row = 0; row < rows; row++)
                    {
                        int height = Px(28);
                        for (int i = row; i < section.Items.Length; i += rows)
                            height = Math.Max(height, TextRenderer.MeasureText(graphics, section.Items[i].Name, Font,
                                new Size(Math.Max(1, cellWidth - Px(49)), int.MaxValue), Names).Height + Px(4));
                        for (int i = row; i < section.Items.Length; i += rows)
                            section.Items[i].Bounds = new Rectangle(pad + i / rows * (cellWidth + gap), y, cellWidth, height);
                        y += height;
                    }
                    section.Bounds = new Rectangle(0, top, width, (rows == 0 ? header + Px(3) : y - top + Px(12)));
                    top = section.Bounds.Bottom + Px(14);
                }
                AutoScrollMinSize = new Size(0, Math.Max(0, top - Px(14)));
                VerticalScroll.SmallChange = Px(28);
                PositionNameEditor();
                Invalidate();
            }
            finally { sizing = false; }
            RefreshPointerTarget();
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Measure(); }

        internal void Jump(GallerySection section)
        {
            AutoScrollPosition = new Point(0, section.Bounds.Top);
            RefreshPointerTarget();
            Focus();
            SetKeyboard(section.Manage);
            Invalidate();
        }

        private Rectangle ViewBounds(GalleryEntry entry)
        {
            var box = entry.Bounds;
            box.Offset(0, AutoScrollPosition.Y);
            return box;
        }

        internal void Redraw(GalleryEntry entry)
        {
            if (entry == null || !Visible) return;
            var box = ViewBounds(entry);
            if (ClientRectangle.IntersectsWith(box)) Invalidate(box);
        }

        internal void ChangedIcon(GalleryEntry entry)
        {
            foreach (var band in itemBands.Keys.Where(bounds => bounds.IntersectsWith(entry.Bounds)).ToArray())
                DropBand(band);
            Redraw(entry);
        }

        private void DropBand(Rectangle band)
        {
            itemBands[band].Dispose();
            itemBands.Remove(band);
        }

        private void ClearBands()
        {
            foreach (var image in itemBands.Values) image.Dispose();
            itemBands.Clear();
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            if (itemBands != null) ClearBands();
            base.OnSystemColorsChanged(e);
        }

        private GalleryEntry At(Point cursor)
        {
            if (!ClientRectangle.Contains(cursor)) return null;
            cursor.Y -= AutoScrollPosition.Y;
            foreach (var s in Sections)
                if (s.Bounds.Contains(cursor))
                    return Array.Find(s.HeaderActions, item => item.Bounds.Contains(cursor)) ??
                        Array.Find(s.Items, item => item.Bounds.Contains(cursor));
            return null;
        }

        private void UpdateHover(GalleryEntry next)
        {
            if (hover == next) return;
            Redraw(hover);
            hover = next;
            hoverFade.Change(next != null);
            Cursor = next == null ? Cursors.Default : Cursors.Hand;
            Redraw(next);
        }

        private void RefreshPointerTarget()
        {
            if (pointerOnScreen.HasValue && Visible) UpdateHover(At(PointToClient(pointerOnScreen.Value)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerOnScreen = PointToScreen(e.Location);
            if ((pressed != null || contextEntry != null) && !InsideClick(e.Location))
            {
                contextEntry = null;
                CancelPress();
            }
            UpdateHover(At(e.Location));
        }
        internal void ClearHover() { pointerOnScreen = null; UpdateHover(null); }
        protected override void OnMouseLeave(EventArgs e) { ClearHover(); base.OnMouseLeave(e); }
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) ClearHover();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            contextEntry = null;
            if (e.Button == MouseButtons.Right)
            {
                // Disarm single-click launch before either mouse button can be released.
                pressed = null;
                activationKey = Keys.None;
                var entry = At(e.Location);
                if (entry == null || entry.Action != GalleryAction.Item) return;
                Focus();
                SetKeyboard(entry);
                contextEntry = entry;
                pressPoint = e.Location;
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            Focus();
            pressed = e.Clicks == 1 ? At(e.Location) : null;
            pressPoint = e.Location;
            if (pressed != null) { Capture = true; SetKeyboard(pressed); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                var target = contextEntry;
                contextEntry = null;
                base.OnMouseUp(e);
                if (target != null && target == At(e.Location) && InsideClick(e.Location))
                    ShowItemMenu(target, e.Location);
                return;
            }
            var chosen = pressed;
            CancelPress();
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && chosen != null && chosen == At(e.Location) && InsideClick(e.Location))
                ActivateEntry(chosen);
        }
        private bool InsideClick(Point point)
        {
            Size size = SystemInformation.DragSize;
            return new Rectangle(pressPoint.X - size.Width / 2, pressPoint.Y - size.Height / 2,
                size.Width, size.Height).Contains(point);
        }

        private void ShowItemMenu(GalleryEntry entry, Point location)
        {
            activationKey = Keys.None;
            CancelPress();
            if (entry.Group.Paths.Contains(entry.Path))
                ShellItemMenu.ShowSelection(this, PointToScreen(location), new[] { entry.Path }, null);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if ((keys == Keys.Apps || keys == (Keys.Shift | Keys.F10)) &&
                keyboard != null && keyboard.Action == GalleryAction.Item)
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0)
                {
                    var target = keyboard;
                    EnsureVisible(target);
                    var bounds = ViewBounds(target);
                    ShowItemMenu(target, new Point(bounds.Left + bounds.Width / 2, bounds.Bottom));
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }
        private void CancelPress() { pressed = null; if (Capture) Capture = false; }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) pressed = null; }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            contextEntry = null;
            CancelPress();
            base.OnMouseWheel(e);
            RefreshPointerTarget();
        }
        protected override void OnScroll(ScrollEventArgs e)
        {
            contextEntry = null;
            base.OnScroll(e);
            CancelPress();
            RefreshPointerTarget();
        }

        private void SetKeyboard(GalleryEntry entry)
        {
            if (keyboard != entry) activationKey = Keys.None;
            Redraw(keyboard);
            keyboard = entry;
            Redraw(entry);
            if (entry != null) AccessibilityNotifyClients(AccessibleEvents.Focus, actions.IndexOf(entry));
        }
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (keyboard == null) SetKeyboard(actions.FirstOrDefault(i => ClientRectangle.IntersectsWith(ViewBounds(i))));
            else Redraw(keyboard);
        }
        protected override void OnLostFocus(EventArgs e)
        {
            contextEntry = null;
            activationKey = Keys.None;
            CancelPress();
            base.OnLostFocus(e);
            Redraw(keyboard);
        }

        private void EnsureVisible(GalleryEntry entry)
        {
            var rect = ViewBounds(entry);
            if (rect.Top < 0) AutoScrollPosition = new Point(0, entry.Bounds.Top);
            else if (rect.Bottom > ClientSize.Height)
                AutoScrollPosition = new Point(0, entry.Bounds.Bottom - ClientSize.Height);
            RefreshPointerTarget();
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right ||
                key == Keys.Home || key == Keys.End || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (actions.Count == 0) return;
            int current = Math.Max(0, actions.IndexOf(keyboard)), next = current;
            switch (e.KeyCode)
            {
                case Keys.Space: case Keys.Enter:
                    if (activationKey == Keys.None) activationKey = e.KeyCode;
                    break;
                case Keys.Escape: activationKey = Keys.None; break;
                case Keys.Home: next = 0; break;
                case Keys.End: next = actions.Count - 1; break;
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                    var section = Sections.First(s => s.Group == actions[current].Group);
                    int rows = Math.Max(1, (section.Items.Length + columns - 1) / columns);
                    int index = Array.IndexOf(section.Items, actions[current]);
                    if (index < 0)
                    {
                        int first = actions.IndexOf(section.Symbol), afterHeader = first + section.HeaderActions.Length;
                        if (e.KeyCode == Keys.Left && current > first) next--;
                        if (e.KeyCode == Keys.Right && current + 1 < afterHeader) next++;
                        if (e.KeyCode == Keys.Down && afterHeader < actions.Count) next = afterHeader;
                        if (e.KeyCode == Keys.Up && first > 0) next = first - 1;
                    }
                    else if (e.KeyCode == Keys.Left && index >= rows) next -= rows;
                    else if (e.KeyCode == Keys.Right && index + rows < section.Items.Length) next += rows;
                    else if (e.KeyCode == Keys.Up) next = index % rows == 0 ? actions.IndexOf(section.Manage) : current - 1;
                    else if (e.KeyCode == Keys.Down)
                    {
                        if (index % rows < rows - 1 && index + 1 < section.Items.Length) next++;
                        else if (current - index + section.Items.Length < actions.Count) next = current - index + section.Items.Length;
                    }
                    break;
                default: return;
            }
            if (next != current)
            {
                var target = actions[Math.Max(0, Math.Min(actions.Count - 1, next))];
                SetKeyboard(target);
                EnsureVisible(target);
            }
            e.SuppressKeyPress = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (activationKey != Keys.None && activationKey == e.KeyCode)
            {
                activationKey = Keys.None;
                e.Handled = true;
                if (keyboard != null) ActivateEntry(keyboard);
            }
        }

        internal void ActivateEntry(GalleryEntry entry)
        {
            switch (entry.Action)
            {
                case GalleryAction.Symbol: ShowSymbolMenu(entry); break;
                case GalleryAction.Rename: BeginNameEdit(entry); break;
                case GalleryAction.Appearance: owner.EditGroupAppearance(entry.Group); break;
                case GalleryAction.Edit: owner.ShowCollection(entry.Group); break;
                case GalleryAction.Delete: owner.organizer.DeleteGroup(entry.Group, owner); break;
                case GalleryAction.Item: owner.openItem(entry.Path); break;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Rectangle clip = e.ClipRectangle;
            int offset = AutoScrollPosition.Y;
            PaintGalleryBackdrop(g, clip, offset);
            clip.Offset(0, -offset);
            int bandHeight = Px(192);
            var retained = new Rectangle(0, -offset - bandHeight, ClientSize.Width, ClientSize.Height + 2 * bandHeight);
            foreach (var old in itemBands.Keys.Where(bounds => !retained.IntersectsWith(bounds)).ToArray())
                DropBand(old);
            foreach (var section in Sections)
            {
                if (section.Bounds.Top >= clip.Bottom) break;
                if (section.Bounds.Bottom < clip.Top) continue;
                var card = section.Bounds;
                card.Offset(0, offset);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var outline = RoundRect(new RectangleF(.5f, card.Y + .5f, card.Width - 1, card.Height - 1), Px(CardCornerRadius)))
                using (var fill = new SolidBrush(Paper))
                using (var border = new Pen(Border))
                {
                    g.FillPath(fill, outline);
                    g.DrawPath(border, outline);
                }
                if (clip.Top < section.Bounds.Top + section.HeaderHeight + 1)
                {
                    using (var rule = new Pen(Border))
                        g.DrawLine(rule, 1, card.Top + section.HeaderHeight, card.Right - 1, card.Top + section.HeaderHeight);
                    foreach (var entry in section.HeaderActions) PaintEntry(g, entry);
                    var count = section.Count; count.Offset(0, offset);
                    TextRenderer.DrawText(g, section.CountText, countFont, count, Muted, Line);
                }
                PaintItems(g, section, clip, offset, bandHeight);
            }
            PaintActiveItem(g, hover, clip);
            if (keyboard != hover && Focused && ShowFocusCues) PaintActiveItem(g, keyboard, clip);
            if (Sections.Count == 0) TextRenderer.DrawText(g, "暂无格子，点击「新建格子」开始整理。",
                Font, ClientRectangle, Muted, TextFormatFlags.Left | TextFormatFlags.Top);
        }

        private void PaintGalleryBackdrop(Graphics g, Rectangle clip, int offset)
        {
            if (Sections.Count == 0) { PaintUnder(this, g, clip); return; }
            // Only the gutters and rounded edges expose the fixed wallpaper behind the cards.
            var rim = Px(CardCornerRadius) + 1;
            int left = Math.Max(clip.Left, rim), right = Math.Min(clip.Right, Sections[0].Bounds.Right - rim);
            if (left >= right) { PaintUnder(this, g, clip); return; }
            if (clip.Left < left) PaintUnder(this, g, Rectangle.FromLTRB(clip.Left, clip.Top, left, clip.Bottom));
            if (clip.Right > right) PaintUnder(this, g, Rectangle.FromLTRB(right, clip.Top, clip.Right, clip.Bottom));
            int y = clip.Top;
            foreach (var section in Sections)
            {
                if (section.Bounds.Bottom + offset <= y) continue;
                int end = Math.Min(section.Bounds.Top + offset + 2, clip.Bottom);
                if (y < end) PaintUnder(this, g, Rectangle.FromLTRB(left, y, right, end));
                y = Math.Max(y, section.Bounds.Bottom + offset - 2);
                if (end == clip.Bottom || y >= clip.Bottom) return;
            }
            if (y < clip.Bottom) PaintUnder(this, g, Rectangle.FromLTRB(left, y, right, clip.Bottom));
        }

        // ScrollableControl repaints the whole viewport on wheel input. Keep only the item rows
        // around that viewport. Headers, focus and the pointer highlight still paint live.
        private void PaintItems(Graphics target, GallerySection section, Rectangle clip, int offset, int bandHeight)
        {
            if (section.Items.Length == 0) return;
            int left = Px(16), top = section.Bounds.Top + section.HeaderHeight + Px(6);
            int bottom = section.Bounds.Bottom - Px(12);
            int first = top + Math.Max(0, clip.Top - top) / bandHeight * bandHeight;
            for (int y = first; y < Math.Min(clip.Bottom, bottom); y += bandHeight)
            {
                var bounds = new Rectangle(left, y, section.Bounds.Width - 2 * left, Math.Min(bandHeight, bottom - y));
                if (bounds.Width < 1 || !clip.IntersectsWith(bounds)) continue;
                BufferedGraphics image;
                if (!itemBands.TryGetValue(bounds, out image))
                {
                    image = BufferedGraphicsManager.Current.Allocate(target, new Rectangle(Point.Empty, bounds.Size));
                    itemBands.Add(bounds, image);
                    image.Graphics.Clear(Paper);
                    PaintRows(image.Graphics, section, bounds, -bounds.Left, -bounds.Top);
                }
                var visible = Rectangle.Intersect(bounds, clip);
                var destination = target.GetHdc();
                bool copied;
                try
                {
                    var source = image.Graphics.GetHdc();
                    try { copied = BitBlt(destination, visible.Left, visible.Top + offset, visible.Width, visible.Height,
                        source, visible.Left - bounds.Left, visible.Top - bounds.Top, 0x00CC0020); }
                    finally { image.Graphics.ReleaseHdc(source); }
                }
                finally { target.ReleaseHdc(destination); }
                if (!copied) PaintRows(target, section, visible, 0, offset);
            }
        }

        private void PaintRows(Graphics g, GallerySection section, Rectangle area, int dx, int dy)
        {
            foreach (var entry in section.Items)
                if (area.IntersectsWith(entry.Bounds))
                {
                    var box = entry.Bounds;
                    box.Offset(dx, dy);
                    PaintItemContent(g, entry, box);
                }
        }

        private void PaintActiveItem(Graphics g, GalleryEntry entry, Rectangle clip)
        {
            if (entry == null || entry.Action != GalleryAction.Item || !clip.IntersectsWith(entry.Bounds)) return;
            using (var fill = new SolidBrush(Paper)) g.FillRectangle(fill, ViewBounds(entry));
            PaintEntry(g, entry);
        }

        private void PaintEntry(Graphics g, GalleryEntry entry)
        {
            var box = ViewBounds(entry);
            bool focused = Focused && ShowFocusCues && entry == keyboard;
            bool button = entry.Action == GalleryAction.Appearance || entry.Action == GalleryAction.Edit ||
                entry.Action == GalleryAction.Delete;
            if (button || focused)
                using (var shape = RoundRect(new RectangleF(box.X + .5f, box.Y + .5f, box.Width - 1, box.Height - 1), Px(6)))
                using (var fill = new SolidBrush(focused ? SelectedPaper : Paper))
                using (var border = new Pen(focused ? Accent : Border))
                {
                    g.FillPath(fill, shape);
                    g.DrawPath(border, shape);
                }
            if (entry == hover)
                ItemHover.Paint(g, box, owner.scaleDpi / 96f, hoverFade.Strength, false, focused);
            if (entry.Action != GalleryAction.Item) { PaintHeaderAction(g, entry, box); return; }
            PaintItemContent(g, entry, box);
        }

        private void PaintItemContent(Graphics g, GalleryEntry entry, Rectangle box)
        {
            int icon = Px(23);
            var iconBox = new Rectangle(box.Left + Px(7), box.Top + (box.Height - icon) / 2, icon, icon);
            if (entry.Icon >= 0 && entry.Icon < owner.catalogImages.Count)
                g.DrawImage(owner.catalogImages[entry.Icon], iconBox);
            int inset = Px(42);
            TextRenderer.DrawText(g, entry.Name, Font,
                new Rectangle(box.X + inset, box.Y, Math.Max(1, box.Width - inset - Px(7)), box.Height), Ink, Names);
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new GalleryAccessible(this); }

        private sealed class GalleryAccessible : ControlAccessibleObject
        {
            private readonly GalleryView view;
            public GalleryAccessible(GalleryView view) : base(view) { this.view = view; }
            public override int GetChildCount() { return view.actions.Count + (view.nameEditor == null ? 0 : 1); }
            public override AccessibleObject GetChild(int index)
            {
                if (index == view.actions.Count && view.nameEditor != null) return view.nameEditor.AccessibilityObject;
                return index >= 0 && index < view.actions.Count ? new EntryAccessible(view, view.actions[index], this) : null;
            }
            public override AccessibleObject HitTest(int x, int y)
            {
                var point = view.PointToClient(new Point(x, y));
                if (view.nameEditor != null && view.nameEditor.Bounds.Contains(point)) return view.nameEditor.AccessibilityObject;
                var entry = view.At(point);
                return entry == null ? base.HitTest(x, y) : GetChild(view.actions.IndexOf(entry));
            }
            public override AccessibleObject GetFocused()
            {
                if (view.nameEditor != null && view.nameEditor.Focused) return view.nameEditor.AccessibilityObject;
                return view.Focused && view.keyboard != null ? GetChild(view.actions.IndexOf(view.keyboard)) : null;
            }
        }

        private sealed class EntryAccessible : AccessibleObject
        {
            private readonly GalleryView view;
            private readonly GalleryEntry entry;
            private readonly AccessibleObject parent;
            public EntryAccessible(GalleryView view, GalleryEntry entry, AccessibleObject parent)
            { this.view = view; this.entry = entry; this.parent = parent; }
            public override string Name { get { return entry.Name; } }
            public override string Description { get { return entry.Group.Name; } }
            public override string DefaultAction { get { return entry.ActionText; } }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override AccessibleObject Parent { get { return parent; } }
            public override Rectangle Bounds { get { return view.RectangleToScreen(view.ViewBounds(entry)); } }
            public override AccessibleStates State { get { return AccessibleStates.Focusable |
                (view.Focused && view.keyboard == entry ? AccessibleStates.Focused : 0) |
                (view.ClientRectangle.IntersectsWith(view.ViewBounds(entry)) ? 0 : AccessibleStates.Offscreen); } }
            public override void DoDefaultAction()
            {
                if (!view.IsDisposed && view.actions.Contains(entry)) view.ActivateEntry(entry);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (symbolMenu != null) symbolMenu.Dispose();
                ClearBands();
                hoverFade.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
