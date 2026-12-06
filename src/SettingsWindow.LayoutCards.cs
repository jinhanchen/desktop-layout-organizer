using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private sealed class LayoutChoice
    {
        internal readonly NamedLayout Layout;
        internal readonly string Statistics, PreviewCaption, EmptyPreview;
        internal readonly PreviewPane[] Panes;
        internal readonly SavedScreen[] Screens;
        internal readonly string ScreenNames;
        internal string GroupNames;
        private ILookup<string, string> groupLabels;
        private readonly System.Collections.Generic.List<Position> previewPositions;
        private readonly int previewPage;

        internal bool Matches(NamedLayout layout)
        {
            return Layout == layout && previewPositions == layout.Positions && previewPage == layout.Page;
        }

        internal LayoutChoice(NamedLayout layout)
        {
            Layout = layout;
            previewPositions = layout.Positions;
            previewPage = layout.Page;
            var positions = layout.Positions.Where(position => position != null).ToArray();
            Screens = layout.Screens == null ? new SavedScreen[0] : layout.Screens.Where(screen => screen != null).ToArray();
            if (Screens.Length > 0)
            {
                Statistics = Screens.Length + " 块屏幕   ·   " + positions.Length + " 个格子";
                ScreenNames = string.Join("、", Screens.Select(screen => screen.Name).Where(name => !string.IsNullOrWhiteSpace(name)));
                PreviewCaption = positions.Any(p => p.Page != layout.Page) || layout.Page > 0 ?
                    "屏幕排列 · 格子第 " + ((long)layout.Page + 1) + " 页" : "保存时的屏幕排列";
                Panes = new PreviewPane[0];
                return;
            }
            var identified = positions.Where(position => !string.IsNullOrWhiteSpace(position.MonitorId)).ToArray();
            int screens = identified.Select(position => position.MonitorId).Distinct(StringComparer.Ordinal).Count();
            Statistics = positions.Length + " 个格子" + (screens == 0 ? "" :
                (identified.Length == positions.Length ? "   ·   分布在 " : "   ·   已知分布在 ") + screens + " 块屏幕");

            // Snapshots store offsets relative to each work area, without monitor bounds or physical ordering.
            var pages = identified.Where(HasGeometry).GroupBy(position => position.Page)
                .OrderByDescending(page => page.Key == layout.Page).ThenBy(page => page.Key);
            var shown = pages.FirstOrDefault();
            if (shown == null)
            {
                Panes = new PreviewPane[0];
                EmptyPreview = positions.Length == 0 ? "没有格子" :
                    identified.Length == 0 && positions.Any(HasGeometry) ? "未记录屏幕" : "缺少位置数据";
                return;
            }
            var byScreen = shown.GroupBy(position => position.MonitorId, StringComparer.Ordinal).ToArray();
            Panes = byScreen.Take(2).Select(screen => new PreviewPane(screen.ToArray())).ToArray();
            bool manyPages = positions.Any(position => position.Page != shown.Key) || shown.Key != 0;
            PreviewCaption = manyPages ? "第 " + ((long)shown.Key + 1) + " 页位置示意" : "格子位置示意";
            if (byScreen.Length > Panes.Length) PreviewCaption += " · " + Panes.Length + "/" + byScreen.Length + " 屏";
        }

        private static bool FiniteOffset(double value)
        {
            return value >= int.MinValue && value <= int.MaxValue;
        }

        private static bool HasGeometry(Position p)
        {
            return p.Page >= 0 && FiniteOffset(p.X) && FiniteOffset(p.Y) && p.Width > 0 && p.Width <= int.MaxValue &&
                p.Height > 0 && p.Height <= int.MaxValue;
        }

        internal void UpdateNames(ILookup<string, string> names)
        {
            groupLabels = names;
            var labels = Layout.Positions.Where(p => p != null).Select(LabelFor)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
            GroupNames = string.Join("、", labels.Take(3)) + (labels.Length > 3 ? " 等" : "");
        }

        internal string LabelFor(Position p)
        {
            if (!string.IsNullOrWhiteSpace(p.GroupName)) return p.GroupName;
            return p.GroupId == null || groupLabels == null ? null : groupLabels[p.GroupId].FirstOrDefault();
        }
        public override string ToString() { return Layout.Name; }
    }

    private sealed class PreviewPane
    {
        internal readonly Position[] Positions;
        internal readonly double Left, Top, Width, Height;

        internal PreviewPane(Position[] positions)
        {
            Positions = positions;
            Left = Math.Min(0, positions.Min(p => p.X));
            Top = Math.Min(0, positions.Min(p => p.Y));
            Width = Math.Max(1, Math.Max(0, positions.Max(p => p.X + p.Width)) - Left);
            Height = Math.Max(1, Math.Max(0, positions.Max(p => p.Y + VisibleHeight(p))) - Top);
        }

        // Positions retain the expanded height. Compact mode isn't saved in a named layout, so use a
        // schematic title strip between the normal (39 DIP) and compact (32 DIP) header heights.
        internal static double VisibleHeight(Position p) { return p.Collapsed ? Math.Min(p.Height, 36) : p.Height; }
    }

    private sealed partial class LayoutListBox
    {
        private readonly SettingsWindow owner;
        private Font heading { get { return owner.PanelFont(15, FontStyle.Bold); } }
        private Font caption { get { return owner.PanelFont(8); } }
        private const TextFormatFlags Line = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

        internal LayoutListBox(SettingsWindow owner) { this.owner = owner; }
        private int Px(int value) { return owner.ScalePixels(value); }

        internal void FitHeight()
        {
            if (Parent == null) return;
            int pitch = Math.Max(1, Math.Min(255, Px(122))); // Windows list boxes limit the item height to 255 px.
            if (ItemHeight != pitch) ItemHeight = pitch;
            int height = (int)Math.Min(Parent.ClientSize.Height, (long)pitch * Items.Count);
            if (Height != height) Height = height;
        }

        internal void UpdateDescription()
        {
            var choice = SelectedItem as LayoutChoice;
            AccessibleDescription = choice == null ? "选择布局后可恢复或打开菜单。" :
                choice.Statistics + "。" + choice.GroupNames + "。Alt+Enter 查看布局详情。" +
                (choice.EmptyPreview == null ? "" : choice.EmptyPreview);
        }

        private Rectangle CardBounds(Rectangle row)
        {
            return new Rectangle(row.X + 1, row.Y + 1, Math.Max(0, row.Width - 3), Math.Max(0, row.Height - Px(9) - 1));
        }

        private Rectangle DetailsBounds(Rectangle card)
        {
            int width = Px(48);
            return new Rectangle(card.Right - Px(9) - width, card.Top + Px(7), width, Px(28));
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            base.OnDrawItem(e);
            if (e.Index < 0 || e.Index >= Items.Count) return;
            var g = e.Graphics;
            var state = g.Save();
            try
            {
                PaintUnder(this, g, e.Bounds);
                var card = CardBounds(e.Bounds);
                if (card.Width < Px(96) || card.Height < Px(28)) return;
                var choice = (LayoutChoice)Items[e.Index];
                bool selected = (e.State & DrawItemState.Selected) != 0, contrast = SystemInformation.HighContrast;
                Color paper = contrast ? (selected ? SystemColors.Highlight : SystemColors.Window) :
                    selected ? Color.FromArgb(235, 244, 251) : Color.FromArgb(245, 249, 251);
                Color edge = contrast ? SystemColors.WindowText : selected ? Accent : Border;
                Color ink = contrast ? (selected ? SystemColors.HighlightText : SystemColors.WindowText) : Ink;
                Color detail = contrast ? ink : Muted;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var shape = RoundRect(card, Px(13)))
                using (var fill = new SolidBrush(paper))
                using (var line = new Pen(edge, selected ? Px(2) : 1))
                { g.FillPath(fill, shape); g.DrawPath(line, shape); }

                int pad = Px(9);
                var preview = new Rectangle(card.X + pad, card.Y + pad,
                    Math.Min(Px(252), card.Width * 38 / 100), card.Height - 2 * pad);
                DrawPreview(g, preview, choice, contrast);
                int x = preview.Right + Px(card.Width < Px(460) ? 13 : 22);
                int width = Math.Max(1, card.Right - x - Px(14));
                int titleH = Math.Min(card.Height / 2, Math.Max(Px(29), TextRenderer.MeasureText(g, "国", heading).Height));
                int infoH = Math.Max(Px(19), TextRenderer.MeasureText(g, "国", Font).Height);
                string names = string.IsNullOrEmpty(choice.ScreenNames) ? choice.GroupNames : choice.ScreenNames;
                bool showNames = !string.IsNullOrEmpty(names) && titleH + 2 * infoH + Px(12) < card.Height;
                int y = card.Top + (card.Height - titleH - infoH - Px(3) - (showNames ? infoH + Px(2) : 0)) / 2;
                var details = DetailsBounds(card);
                TextRenderer.DrawText(g, choice.Layout.Name, heading, new Rectangle(x, y,
                    Math.Max(1, details.Left - x - Px(5)), titleH), ink, Line);
                TextRenderer.DrawText(g, "详情 ›", Font, details, contrast ? ink : Accent, Line | TextFormatFlags.HorizontalCenter);
                y += titleH + Px(3);
                TextRenderer.DrawText(g, choice.Statistics, Font, new Rectangle(x, y, width, infoH), detail, Line);
                if (showNames)
                    TextRenderer.DrawText(g, names, Font, new Rectangle(x, y + infoH + Px(2), width, infoH), detail, Line);
                if (ShowFocusCues && (e.State & DrawItemState.Focus) != 0)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(card, -Px(4), -Px(4)), ink, paper);
            }
            finally { g.Restore(state); }
        }

        private void DrawPreview(Graphics g, Rectangle box, LayoutChoice choice, bool contrast)
        {
            Color line = contrast ? SystemColors.WindowText : Color.FromArgb(151, 176, 186);
            var state = g.Save();
            try
            {
                using (var frame = RoundRect(box, Px(8)))
                using (var wash = new LinearGradientBrush(box, contrast ? SystemColors.Window : Color.FromArgb(224, 237, 234),
                    contrast ? SystemColors.Window : Color.FromArgb(187, 205, 219), 25f))
                using (var pen = new Pen(line))
                {
                    g.FillPath(wash, frame);
                    g.DrawPath(pen, frame);
                    g.SetClip(frame, CombineMode.Intersect);
                }
                if (!contrast)
                {
                    int pitch = Math.Max(1, Px(9)), size = Math.Max(1, Px(1));
                    var dots = Rectangle.FromLTRB(box.Left + Px(7), box.Top + Px(7), box.Right, box.Bottom);
                    using (var tile = new Bitmap(pitch, pitch, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                    {
                        using (var canvas = Graphics.FromImage(tile))
                        using (var ink = new SolidBrush(Color.FromArgb(66, 103, 126, 142)))
                            canvas.FillRectangle(ink, 0, 0, size, size);
                        using (var pattern = new TextureBrush(tile))
                        {
                            pattern.TranslateTransform(dots.Left, dots.Top);
                            g.FillRectangle(pattern, dots);
                        }
                    }
                }
                if (choice.Screens.Length == 0 && choice.Panes.Length == 0)
                {
                    TextRenderer.DrawText(g, choice.EmptyPreview, Font, box, contrast ? line : Muted, Line | TextFormatFlags.HorizontalCenter);
                    return;
                }
                int pad = Px(8), captionHeight = Math.Min(Px(22), box.Height / 3);
                var drawing = new Rectangle(box.Left + pad, box.Top + pad, Math.Max(1, box.Width - 2 * pad),
                    Math.Max(1, box.Height - pad - captionHeight - Px(3)));
                if (choice.Screens.Length > 0)
                    DrawSavedScreens(g, drawing, choice, caption, owner.scaleDpi, contrast);
                else
                {
                    int gap = Px(7), width = (drawing.Width - gap * (choice.Panes.Length - 1)) / choice.Panes.Length;
                    for (int i = 0; i < choice.Panes.Length; i++)
                    {
                        var pane = new Rectangle(drawing.Left + i * (width + gap), drawing.Top, width, drawing.Height);
                        if (i > 0)
                            using (var rule = new Pen(line) { DashStyle = DashStyle.Dot })
                                g.DrawLine(rule, pane.Left - gap / 2, pane.Top, pane.Left - gap / 2, pane.Bottom);
                        DrawPositions(g, pane, choice.Panes[i], choice, contrast);
                    }
                }
                var captionBox = new Rectangle(box.Left + pad, box.Bottom - captionHeight - 1, box.Width - 2 * pad, captionHeight);
                TextRenderer.DrawText(g, choice.PreviewCaption, caption, captionBox, contrast ? line : Color.FromArgb(53, 77, 88), Line);
            }
            finally { g.Restore(state); }
        }

        private void DrawPositions(Graphics g, Rectangle pane, PreviewPane snapshot, LayoutChoice choice, bool contrast)
        {
            double scale = Math.Min(pane.Width / snapshot.Width, pane.Height / snapshot.Height);
            double x = pane.Left + (pane.Width - snapshot.Width * scale) / 2, y = pane.Top + (pane.Height - snapshot.Height * scale) / 2;
            using (var shadow = new SolidBrush(Color.FromArgb(39, 64, 91, 105)))
            using (var glass = new SolidBrush(contrast ? SystemColors.Window : Color.FromArgb(244, 249, 249, 246)))
            using (var edge = new Pen(contrast ? SystemColors.WindowText : Color.FromArgb(79, 115, 128), Math.Max(1, Px(1))))
            using (var header = new SolidBrush(contrast ? SystemColors.WindowText : Color.FromArgb(125, 159, 173)))
                foreach (var p in snapshot.Positions)
                {
                    var tile = new RectangleF((float)(x + (p.X - snapshot.Left) * scale), (float)(y + (p.Y - snapshot.Top) * scale),
                        Math.Max(1, (float)(p.Width * scale)), Math.Max(1, (float)(PreviewPane.VisibleHeight(p) * scale)));
                    float radius = Math.Min(Px(3), Math.Min(tile.Width, tile.Height) / 4);
                    if (!contrast && tile.Width > Px(7) && tile.Height > Px(4))
                        using (var shade = RoundRect(new RectangleF(tile.X + Px(1), tile.Y + Px(2), tile.Width, tile.Height), radius))
                            g.FillPath(shadow, shade);
                    using (var path = RoundRect(tile, radius))
                    {
                        g.FillPath(glass, path);
                        g.DrawPath(edge, path);
                    }
                    if (tile.Width > Px(10) && tile.Height > Px(8))
                    {
                        g.FillRectangle(header, tile.X + Px(3), tile.Y + Px(3), Math.Min(tile.Width - Px(6), tile.Width * .32f), Math.Max(1, Px(2)));
                        string label = choice.LabelFor(p);
                        if (!string.IsNullOrEmpty(label) && !p.Collapsed)
                        {
                            const TextFormatFlags labelFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                            var size = TextRenderer.MeasureText(g, label, caption, new Size(int.MaxValue, int.MaxValue), labelFlags);
                            var bounds = new Rectangle((int)tile.X + Px(4), (int)tile.Y + Px(7),
                                (int)tile.Width - Px(8), (int)tile.Height - Px(9));
                            if (bounds.Width >= size.Width && bounds.Height >= size.Height)
                                TextRenderer.DrawText(g, label, caption, bounds,
                                    contrast ? SystemColors.WindowText : Color.FromArgb(55, 79, 88), labelFlags);
                        }
                    }
                }
        }

    }
}
