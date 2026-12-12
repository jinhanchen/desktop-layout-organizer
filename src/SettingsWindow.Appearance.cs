using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private Panel appearancePage;
    private TrackBar blurInput, transparencyInput;
    private Label blurPercent, transparencyPercent, globalTintName;
    private Button applyAppearance, revertAppearance;
    private TintPalette globalTints;
    private AppearancePreview globalPreview;
    private bool loadingAppearance;
    private Action fitAppearance;

    private void BuildAppearancePage()
    {
        appearancePage = new MaterialPanel { Dock = DockStyle.Fill, Visible = false, Margin = Padding.Empty };
        var page = Table(1, 2);
        page.Dock = DockStyle.None;
        Action fitEditor = delegate {
            page.SetBounds(0, 0, appearancePage.ClientSize.Width,
                Math.Min(appearancePage.ClientSize.Height, ScalePixels(364)));
        };
        appearancePage.SizeChanged += delegate { fitEditor(); };
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(47)));
        appearancePage.Controls.Add(page);
        fitEditor();
        var scroll = new VerticalPage { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true };
        page.Controls.Add(scroll, 0, 0);
        var content = Table(1, 2);
        content.Dock = DockStyle.None;
        content.Height = ScalePixels(317);
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(128)));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        scroll.Controls.Add(content);

        globalPreview = new AppearancePreview(this, "格子预览", "项目文件夹") {
            Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, ScalePixels(11)) };
        content.Controls.Add(globalPreview, 0, 0);
        var card = new SurfaceCard(Paper, Border) { Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(ScalePixels(13), ScalePixels(9), ScalePixels(13), ScalePixels(12)) };
        content.Controls.Add(card, 0, 1);
        var fields = Table(1, 4);
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(36)));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(35)));
        card.Controls.Add(fields);
        fields.Controls.Add(BuildPercentRow("磨砂强度", out blurInput, out blurPercent), 0, 0);
        fields.Controls.Add(BuildPercentRow("透明度", out transparencyInput, out transparencyPercent), 0, 1);
        fields.Controls.Add(ChoiceHeading("默认主题色", out globalTintName), 0, 2);
        globalTints = new TintPalette(this, false, Glass.BaseColor);
        fields.Controls.Add(globalTints.View, 0, 3);
        blurInput.ValueChanged += delegate { UpdateAppearanceDraft(); };
        transparencyInput.ValueChanged += delegate { UpdateAppearanceDraft(); };
        globalTints.Changed += UpdateAppearanceDraft;
        Action fitContent = delegate {
            bool compact = scroll.ClientSize.Height < ScalePixels(317);
            int previewRow = ScalePixels(compact ? 73 : 128);
            if (content.RowStyles[0].Height != previewRow) content.RowStyles[0].Height = previewRow;
            int height = ScalePixels(compact ? 226 : 317);
            if (content.Height != height) content.Height = height;
        };
        scroll.SizeChanged += delegate { fitContent(); };
        fitAppearance = delegate { fitEditor(); fitContent(); };

        applyAppearance = AppearanceButton("应用", true, ApplyAppearanceDraft);
        revertAppearance = AppearanceButton("撤销更改", false, delegate { LoadAppearanceValues(); status.Text = ""; });
        page.Controls.Add(AppearanceFooter(revertAppearance, applyAppearance), 0, 1);
        body.Controls.Add(appearancePage);
        LoadAppearanceValues();
    }

    private Control BuildPercentRow(string caption, out TrackBar input, out Label percent)
    {
        var row = Table(3, 1);
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePixels(86)));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScalePixels(48)));
        row.Controls.Add(Label(caption, Ink, 10, true), 0, 0);
        input = new TrackBar { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10,
            TickStyle = TickStyle.None, AccessibleName = caption, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            AutoSize = false, Height = ScalePixels(24), BackColor = Paper, Margin = Padding.Empty };
        row.Controls.Add(input, 1, 0);
        percent = Label("", Ink, 10, false);
        percent.TextAlign = ContentAlignment.MiddleRight;
        row.Controls.Add(percent, 2, 0);
        return row;
    }

    private TableLayoutPanel ChoiceHeading(string titleText, out Label selection)
    {
        var heading = Table(2, 1);
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var name = Label(titleText, Ink, 10, true);
        name.AutoSize = true;
        heading.Controls.Add(name, 0, 0);
        selection = Label("", Muted, 9, false);
        selection.TextAlign = ContentAlignment.MiddleRight;
        selection.AutoEllipsis = true;
        heading.Controls.Add(selection, 1, 0);
        return heading;
    }

    private Button AppearanceButton(string caption, bool primary, Action click)
    {
        var button = MakeButton(caption, primary, click);
        button.AutoSize = false;
        button.Size = new Size(ScalePixels(88), ScalePixels(33));
        button.Margin = new Padding(ScalePixels(7), ScalePixels(8), 0, 0);
        button.AccessibleName = caption;
        return button;
    }

    private static Control AppearanceFooter(Button secondary, Button primary)
    {
        var footer = Table(3, 1);
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(secondary, 1, 0);
        footer.Controls.Add(primary, 2, 0);
        return footer;
    }

    private void LoadAppearanceValues()
    {
        var settings = organizer.Appearance;
        loadingAppearance = true;
        try
        {
            blurInput.Value = settings.Blur;
            transparencyInput.Value = settings.Transparency;
            globalTints.Value = settings.Tint;
        }
        finally { loadingAppearance = false; }
        UpdateAppearanceDraft();
    }

    private AppearanceSettings AppearanceDraft()
    {
        return new AppearanceSettings { Blur = blurInput.Value, Transparency = transparencyInput.Value,
            Tint = globalTints.Value };
    }

    private void UpdateAppearanceDraft()
    {
        if (loadingAppearance) return;
        var draft = AppearanceDraft();
        var saved = organizer.Appearance;
        blurPercent.Text = draft.Blur + "%";
        transparencyPercent.Text = draft.Transparency + "%";
        globalTintName.Text = globalTints.Description;
        globalPreview.UpdateMaterial(draft, AppearanceStyle.EffectiveColor(draft, null), AppearanceStyle.EffectiveSymbol(null));
        bool dirty = draft.Blur != saved.Blur || draft.Transparency != saved.Transparency ||
            !string.Equals(draft.Tint, saved.Tint, StringComparison.OrdinalIgnoreCase);
        ((GlassButton)applyAppearance).Surface = dirty ? Accent : SelectedPaper;
        applyAppearance.Enabled = revertAppearance.Enabled = dirty;
        if (appearancePage.Visible) status.Text = dirty ? "有未应用的外观更改" : "";
    }

    private void ApplyAppearanceDraft()
    {
        if (!organizer.SetAppearance(AppearanceDraft(), this)) return;
        LoadAppearanceValues();
        if (galleryCards != null) galleryCards.Invalidate();
        status.Text = "默认外观已应用";
    }

    private void EditGroupAppearance(Group group)
    {
        if (group == null) return;
        var settings = organizer.Appearance;
        var draft = new Group { Name = group.Name, Symbol = group.Symbol, AccentColor = group.AccentColor };
        using (var dialog = new PanelDialog(this) { Text = "格子外观 · " + group.Name, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.None, Font = Font, BackColor = Paper, ForeColor = Ink })
        {
            var area = Screen.FromControl(this).WorkingArea;
            dialog.ClientSize = new Size(Math.Min(ScalePixels(462), Math.Max(1, area.Width - ScalePixels(24))),
                Math.Min(ScalePixels(429), Math.Max(1, Math.Min(area.Height, Height) - ScalePixels(46))));
            dialog.Padding = new Padding(ScalePixels(16), ScalePixels(12), ScalePixels(16), ScalePixels(5));
            var outer = Table(1, 2);
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePixels(47)));
            dialog.Controls.Add(outer);
            var scroll = new VerticalPage { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            outer.Controls.Add(scroll, 0, 0);
            var content = Table(1, 5);
            content.Dock = DockStyle.None;
            var rowHeights = dialog.ClientSize.Height < ScalePixels(418) ?
                new[] { 70, 29, 98, 29, 66 } : new[] { 96, 35, 115, 34, 74 };
            int contentHeight = 0;
            foreach (int height in rowHeights)
            {
                int pixels = ScalePixels(height);
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, pixels));
                contentHeight += pixels;
            }
            content.Height = contentHeight;
            scroll.Controls.Add(content);

            var preview = new AppearancePreview(this, group.Name,
                group.Paths.Count == 0 ? "项目文件夹" : Organizer.ItemName(group.Paths[0])) { Dock = DockStyle.Fill };
            content.Controls.Add(preview, 0, 0);
            Label symbolName, tintName;
            content.Controls.Add(ChoiceHeading("标题图标", out symbolName), 0, 1);
            const int symbolColumns = 5;
            var symbols = ChoiceGrid(symbolColumns, 3);
            content.Controls.Add(symbols, 0, 2);
            content.Controls.Add(ChoiceHeading("格子主题色", out tintName), 0, 3);
            var tints = new TintPalette(this, true, AppearanceStyle.EffectiveColor(settings, null));
            content.Controls.Add(tints.View, 0, 4);
            var symbolButtons = new List<AppearanceChoice>();
            string[] keys = SymbolKeys;
            string[] names = SymbolNames;
            Action refresh = delegate {
                int index = Math.Max(0, Array.IndexOf(keys, draft.Symbol ?? ""));
                var tint = AppearanceStyle.EffectiveColor(settings, draft);
                var symbol = AppearanceStyle.EffectiveSymbol(draft);
                for (int i = 0; i < symbolButtons.Count; i++)
                {
                    symbolButtons[i].Selected = index == i;
                    symbolButtons[i].Invalidate();
                }
                symbolName.Text = names[index];
                tintName.Text = tints.Description;
                preview.UpdateMaterial(settings, tint, symbol);
            };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                var choice = ChoiceButton(names[i]);
                choice.Symbol = key.Length == 0 ? AppearanceStyle.AutomaticSymbol(draft.Name) : key;
                choice.Click += delegate { draft.Symbol = key; refresh(); };
                symbolButtons.Add(choice);
                symbols.Controls.Add(choice, i % symbolColumns, i / symbolColumns);
            }
            tints.Changed += delegate { draft.AccentColor = tints.Value; refresh(); };
            tints.Value = draft.AccentColor;
            refresh();
            var cancel = AppearanceButton("取消", false, delegate { dialog.DialogResult = DialogResult.Cancel; });
            var save = AppearanceButton("应用", true, delegate {
                if (organizer.SetGroupAppearance(group, draft.Symbol ?? "", tints.Value, dialog))
                    dialog.DialogResult = DialogResult.OK;
            });
            outer.Controls.Add(AppearanceFooter(cancel, save), 0, 1);
            dialog.CancelButton = cancel;
            dialog.AcceptButton = save;
            dialog.CaptureMetrics();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        }
        if (galleryCards != null) galleryCards.Invalidate();
        status.Text = "已更新「" + group.Name + "」的外观";
    }

    private static TableLayoutPanel ChoiceGrid(int columns, int rows)
    {
        var grid = Table(columns, rows);
        for (int i = 0; i < columns; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int i = 0; i < rows; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
        return grid;
    }

    private AppearanceChoice ChoiceButton(string name)
    {
        return new AppearanceChoice { Text = name, AccessibleName = name, Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, ScalePixels(4), ScalePixels(4)), Font = Font, ForeColor = Ink };
    }

    private sealed class TintPalette
    {
        private static readonly string[] Colors = { AppearanceSettings.DefaultTint, "#597166", "#83725F", "#71677F" };
        private static readonly string[] Names = { "雾蓝", "松绿", "暖砂", "灰紫" };
        private readonly List<AppearanceChoice> choices = new List<AppearanceChoice>();
        private readonly AppearanceChoice custom;
        private readonly Color inheritedTint;
        private readonly bool allowInherit;
        private string value;
        public readonly TableLayoutPanel View;
        public event Action Changed;
        public string Description { get; private set; }

        public TintPalette(SettingsWindow window, bool allowInherit, Color inheritedTint)
        {
            this.allowInherit = allowInherit;
            this.inheritedTint = inheritedTint;
            int columns = allowInherit ? 3 : 5;
            View = ChoiceGrid(columns, allowInherit ? 2 : 1);
            if (allowInherit) Add(window, "跟随默认", "", inheritedTint, columns);
            for (int i = 0; i < Colors.Length; i++)
                Add(window, Names[i], Colors[i], ColorTranslator.FromHtml(Colors[i]), columns);
            custom = window.ChoiceButton("自选…");
            View.Controls.Add(custom, choices.Count % columns, choices.Count / columns);
            custom.Click += delegate {
                using (var picker = new ColorDialog { FullOpen = true, Color = ResolveColor() })
                    if (picker.ShowDialog(View.FindForm()) == DialogResult.OK)
                        Value = string.Format("#{0:X2}{1:X2}{2:X2}", picker.Color.R, picker.Color.G, picker.Color.B);
            };
        }

        private void Add(SettingsWindow window, string name, string hex, Color tint, int columns)
        {
            var button = window.ChoiceButton(name);
            button.Tag = hex;
            button.Swatch = tint;
            button.Click += delegate { Value = hex; };
            View.Controls.Add(button, choices.Count % columns, choices.Count / columns);
            choices.Add(button);
        }

        private Color ResolveColor() { return string.IsNullOrEmpty(value) ? inheritedTint : ColorTranslator.FromHtml(value); }

        public string Value
        {
            get { return value; }
            set
            {
                this.value = string.IsNullOrEmpty(value) ? (allowInherit ? "" : Colors[0]) : value;
                AppearanceChoice selected = null;
                foreach (var entry in choices)
                {
                    entry.Selected = string.Equals(this.value, (string)entry.Tag, StringComparison.OrdinalIgnoreCase);
                    if (entry.Selected) selected = entry;
                    entry.Invalidate();
                }
                custom.Selected = selected == null;
                custom.Swatch = custom.Selected ? ResolveColor() : Color.Empty;
                custom.Invalidate();
                string hex = this.value.Length == 0 ? "#" + (inheritedTint.ToArgb() & 0xffffff).ToString("X6") : this.value;
                Description = (selected == null ? "自选" : selected.Text) + "  " + hex;
                if (Changed != null) Changed();
            }
        }
    }

    private sealed class AppearanceChoice : Button
    {
        public Color Swatch = Color.Empty;
        public string Symbol;
        public bool Selected;
        private bool hover;
        public AppearanceChoice()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            AccessibleRole = AccessibleRole.RadioButton;
            Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new ChoiceAccessible(this); }
        private sealed class ChoiceAccessible : ButtonBaseAccessibleObject
        {
            private readonly AppearanceChoice choice;
            public ChoiceAccessible(AppearanceChoice owner) : base(owner) { choice = owner; }
            public override AccessibleStates State { get { return base.State | (choice.Selected ? AccessibleStates.Checked : 0); } }
            public override string DefaultAction { get { return "选择"; } }
            public override void DoDefaultAction() { choice.PerformClick(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintUnder(this, g, e.ClipRectangle);
            if (Width < 4 || Height < 4) return;
            float scale = SurfaceScale(this, g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = RoundRect(new RectangleF(1, 1, Width - 2, Height - 2), 6 * scale))
            using (var fill = new SolidBrush(Selected ? SelectedPaper : hover ? Canvas : Paper))
            using (var edge = new Pen(Selected ? Accent : Border, Selected ? 2 * scale : 1))
            { g.FillPath(fill, shape); g.DrawPath(edge, shape); }
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            int glyph = (int)Math.Round((Symbol == null ? 11 : 16) * scale), gap = (int)Math.Round(5 * scale);
            int textWidth = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width;
            bool hasGlyph = !Swatch.IsEmpty || Symbol != null;
            int x = Math.Max((int)(4 * scale), (Width - textWidth - (hasGlyph ? glyph + gap : 0)) / 2);
            if (hasGlyph)
            {
                var box = new Rectangle(x, (Height - glyph) / 2, glyph, glyph);
                if (Symbol != null) AppearanceStyle.DrawSymbol(g, box, Symbol, Ink);
                else
                {
                    using (var brush = new SolidBrush(Swatch))
                    using (var pen = new Pen(Color.FromArgb(95, Ink)))
                    { g.FillEllipse(brush, box); g.DrawEllipse(pen, box); }
                }
                x += glyph + gap;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Math.Max(1, Width - x - 3), Height), Ink, flags);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -(int)(4 * scale), -(int)(4 * scale)));
        }
    }

    private sealed class AppearancePreview : Control
    {
        private readonly string groupName, itemName;
        private readonly SettingsWindow owner;
        private AppearanceSettings settings;
        private Color tint;
        private string symbol;
        private Bitmap scene, texture;
        private int textureBlur = -1;

        public AppearancePreview(SettingsWindow owner, string groupName, string itemName)
        {
            this.owner = owner;
            this.groupName = groupName;
            this.itemName = itemName;
            AccessibleName = "格子外观预览";
            AccessibleRole = AccessibleRole.Graphic;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }
        public void UpdateMaterial(AppearanceSettings value, Color color, string glyph)
        {
            settings = value;
            tint = color;
            symbol = glyph;
            Invalidate();
        }
        private void PrepareTexture(int blur)
        {
            if (scene == null || scene.Size != ClientSize)
            {
                if (scene != null) scene.Dispose();
                scene = new Bitmap(Width, Height);
                using (var draw = Graphics.FromImage(scene))
                {
                    draw.Clear(Canvas);
                    var image = mist.Value;
                    if (image != null)
                    {
                        float zoom = Math.Max((float)Width / image.Width, (float)Height / image.Height);
                        float w = Width / zoom, h = Height / zoom;
                        draw.DrawImage(image, ClientRectangle, (image.Width - w) / 2, (image.Height - h) * .7f,
                            w, h, GraphicsUnit.Pixel);
                    }
                }
                textureBlur = -1;
            }
            if (textureBlur == blur) return;
            var next = Glass.BlurWallpaper(scene, ClientRectangle, ClientRectangle, 2, Canvas, blur);
            if (texture != null) texture.Dispose();
            texture = next;
            textureBlur = blur;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintUnder(this, g, e.ClipRectangle);
            if (Width < 8 || Height < 8 || settings == null) return;
            float scale = SurfaceScale(this, g);
            PrepareTexture(settings.Blur);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var state = g.Save();
            try
            {
                using (var frame = RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), CardCornerRadius * scale))
                {
                    g.SetClip(frame, CombineMode.Intersect);
                    g.DrawImageUnscaled(scene, 0, 0);
                }
                int w = Math.Min((int)(254 * scale), Width * 3 / 4), h = Math.Min((int)(78 * scale), Height * 4 / 5);
                var card = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
                using (var shape = RoundRect(card, 14 * scale))
                {
                    g.SetClip(shape, CombineMode.Intersect);
                    Glass.PaintSample(g, ClientRectangle, texture, settings, tint);
                    if (!SystemInformation.HighContrast) GroupGlyphs.Shade(g, card, card.Height / 2, settings.Transparency);
                    if (SystemInformation.HighContrast)
                        using (var line = new Pen(SystemColors.WindowText)) g.DrawPath(line, shape);
                }
                int pad = (int)(12 * scale), header = card.Height / 2, glyph = Math.Min((int)(23 * scale), header - 2);
                var icon = new Rectangle(card.X + pad, card.Y + (header - glyph) / 2, glyph, glyph);
                AppearanceStyle.DrawBadge(g, icon, symbol, tint, SystemInformation.HighContrast);
                var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
                int x = icon.Right + (int)(6 * scale);
                var titleBox = new Rectangle(x, card.Y, Math.Max(1, card.Right - x - pad), header);
                DrawPreviewText(g, groupName, owner.FontAtDpi((int)Math.Round(96 * scale), 11, FontStyle.Bold, "Microsoft YaHei UI"), titleBox, flags);
                using (var pen = new Pen(Color.FromArgb(66, Color.White)))
                    g.DrawLine(pen, card.X + pad, card.Y + header, card.Right - pad, card.Y + header);
                icon.Offset(0, header);
                var fileIcon = Rectangle.Inflate(icon, -(int)(3 * scale), -(int)(3 * scale));
                AppearanceStyle.DrawSymbol(g, fileIcon, "folder", Color.FromArgb(235, 240, 247));
                titleBox.Offset(0, header);
                DrawPreviewText(g, itemName, Font, titleBox, flags);
            }
            finally { g.Restore(state); }
        }
        private static void DrawPreviewText(Graphics g, string text, Font font, Rectangle rect, TextFormatFlags flags)
        {
            var shadow = rect;
            shadow.Offset(1, 1);
            TextRenderer.DrawText(g, text, font, shadow, Color.FromArgb(49, 61, 73), flags);
            TextRenderer.DrawText(g, text, font, rect, Color.White, flags);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (texture != null) texture.Dispose();
                if (scene != null) scene.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
