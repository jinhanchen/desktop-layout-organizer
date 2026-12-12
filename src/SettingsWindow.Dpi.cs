using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    // All children are constructed once in 96-DPI design units. Store only fixed layout
    // inputs; docking, percentages, the viewport width and selection stay live.
    private readonly WindowMetrics dpiMetrics = new WindowMetrics();
    private readonly Dictionary<Tuple<string, float, FontStyle, int>, Font> panelFonts =
        new Dictionary<Tuple<string, float, FontStyle, int>, Font>();

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    private int StartupPanelDpi()
    {
        try
        {
            uint dpi = GetDpiForWindow(Handle);
            if (dpi != 0) return (int)dpi;
        }
        catch (EntryPointNotFoundException) { }
        using (var graphics = CreateGraphics()) return Platform.WindowDpi(Handle, graphics.DpiX);
    }

    private Font PanelFont(float points, FontStyle style = FontStyle.Regular, string family = "Microsoft YaHei UI")
    {
        return FontAtDpi(scaleDpi, points, style, family);
    }

    private Font FontAtDpi(int dpi, float points, FontStyle style, string family)
    {
        var key = Tuple.Create(family, points, style, dpi);
        Font font;
        if (!panelFonts.TryGetValue(key, out font))
        {
            // GDI TextRenderer and native HWND controls otherwise convert point fonts with the desktop DC's DPI.
            font = new Font(family, points * dpi / 72f, style, GraphicsUnit.Pixel);
            panelFonts.Add(key, font);
        }
        return font;
    }

    private sealed class WindowMetrics
    {
        internal readonly List<Action<int>> Updates = new List<Action<int>>();
        internal readonly List<Control> Containers = new List<Control>();

        internal void Apply(int dpi, Action resize)
        {
            foreach (var c in Containers) c.SuspendLayout();
            try
            {
                foreach (var update in Updates) update(dpi);
                resize();
            }
            finally
            {
                for (int i = Containers.Count - 1; i >= 0; --i) Containers[i].ResumeLayout(true);
            }
        }
    }

    private static int Metric(float value, int dpi, int designDpi) { return (int)Math.Round(value * dpi / designDpi); }
    private static Padding ScalePadding(Padding p, int dpi, int design)
    {
        return new Padding(Metric(p.Left, dpi, design), Metric(p.Top, dpi, design), Metric(p.Right, dpi, design), Metric(p.Bottom, dpi, design));
    }

    private void CaptureDpiMetrics(Control c, WindowMetrics snapshot, int designDpi)
    {
        if (c.HasChildren) snapshot.Containers.Add(c);
        var padding = c.Padding;
        var margin = c.Margin;
        var minimum = c is Form ? Size.Empty : c.MinimumSize;
        var type = c.Font;
        float points = type.Unit == GraphicsUnit.Pixel ? type.Size * 72f / designDpi : type.SizeInPoints;
        var face = type.Name;
        var style = type.Style;
        bool buttonSize = c is Button && !c.AutoSize && c.Dock == DockStyle.None;
        int width = c.Dock == DockStyle.Right || (buttonSize && c.Parent != navigation) ? c.Width : -1;
        int height = c != savedLayouts && (c.Dock == DockStyle.Top || c.Parent is VerticalPage || buttonSize || c is TrackBar) ? c.Height : -1;
        snapshot.Updates.Add(delegate(int dpi) {
            c.Font = FontAtDpi(dpi, points, style, face);
            if (c.ContextMenuStrip != null) c.ContextMenuStrip.Font = c.Font;
            c.Padding = ScalePadding(padding, dpi, designDpi);
            c.Margin = ScalePadding(margin, dpi, designDpi);
            if (!minimum.IsEmpty) c.MinimumSize = new Size(Metric(minimum.Width, dpi, designDpi), Metric(minimum.Height, dpi, designDpi));
            if (width >= 0) c.Width = Metric(width, dpi, designDpi);
            if (height >= 0) c.Height = Metric(height, dpi, designDpi);
        });
        var table = c as TableLayoutPanel;
        if (table != null)
        {
            foreach (RowStyle row in table.RowStyles)
                if (row.SizeType == SizeType.Absolute)
                {
                    var fixedRow = row;
                    float logical = row.Height;
                    snapshot.Updates.Add(dpi => fixedRow.Height = Metric(logical, dpi, designDpi));
                }
            foreach (ColumnStyle column in table.ColumnStyles)
                if (column.SizeType == SizeType.Absolute)
                {
                    var fixedColumn = column;
                    float logical = column.Width;
                    snapshot.Updates.Add(dpi => fixedColumn.Width = Metric(logical, dpi, designDpi));
                }
        }
        foreach (Control child in c.Controls) CaptureDpiMetrics(child, snapshot, designDpi);
    }

    private static Rectangle FitToWorkArea(Rectangle proposed, Rectangle work)
    {
        proposed.Size = new Size(Math.Min(work.Width, proposed.Width), Math.Min(work.Height, proposed.Height));
        proposed.Location = new Point(Math.Max(work.Left, Math.Min(proposed.Left, work.Right - proposed.Width)),
            Math.Max(work.Top, Math.Min(proposed.Top, work.Bottom - proposed.Height)));
        return proposed;
    }

    private static Rectangle SuggestedBounds(Form form, IntPtr address)
    {
        if (address == IntPtr.Zero) return form.Bounds;
        var rect = (DpiRectangle)Marshal.PtrToStructure(address, typeof(DpiRectangle));
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    private void ApplyPanelDpi(int dpi, Rectangle proposed, Rectangle work)
    {
        scaleDpi = dpi;
        dpiMetrics.Apply(dpi, delegate {
            MinimumSize = new Size(Math.Min(work.Width, ScalePixels(620)), Math.Min(work.Height, ScalePixels(420)));
            if (WindowState == FormWindowState.Normal) Bounds = FitToWorkArea(proposed, work);
            ((TableLayoutPanel)Controls[0]).ColumnStyles[0].Width = ScalePixels(ClientSize.Width < ScalePixels(760) ? 139 : 174);
            RefreshCatalogImageSize(icons, 24);
            RefreshCatalogImageSize(largeIcons, 44);
        });
        UpdateCaptionGeometry();
        UpgradeCatalogResolution();
        SizeNavigation();
        SizeGallery();
        savedLayouts.FitHeight();
        LayoutCollection();
        ResizeColumns();
        fitAppearance();
        foreach (TextBox editor in title.Parent.Controls.OfType<TextBox>())
        {
            editor.Font = title.Font;
            editor.Bounds = title.Bounds;
        }
        Invalidate(true);
    }

    private sealed class PanelDialog : Form
    {
        private readonly SettingsWindow owner;
        private readonly WindowMetrics metrics = new WindowMetrics();
        internal int ScaleDpi { get; private set; }

        internal PanelDialog(SettingsWindow owner)
        {
            this.owner = owner;
            ScaleDpi = owner.scaleDpi;
        }

        internal void CaptureMetrics() { owner.CaptureDpiMetrics(this, metrics, ScaleDpi); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg != 0x02e0 || metrics == null || metrics.Updates.Count == 0)
            { base.WndProc(ref m); return; }
            int dpi = (int)(m.WParam.ToInt64() & 0xffff);
            if (dpi <= 0) { base.WndProc(ref m); return; }
            var suggested = SuggestedBounds(this, m.LParam);
            ScaleDpi = dpi;
            metrics.Apply(dpi, delegate { Bounds = FitToWorkArea(suggested, Screen.FromRectangle(suggested).WorkingArea); });
            Invalidate(true);
            m.Result = IntPtr.Zero;
        }
    }

    private void RefreshCatalogImageSize(ImageList images, int logicalSize)
    {
        int side = Math.Min(256, Math.Max(1, ScalePixels(logicalSize)));
        if (images.ImageSize.Width == side) return;
        images.Images.Clear();
        images.ImageSize = new Size(side, side);
        foreach (var source in catalogImages) images.Images.Add(source);
    }

    private void UpgradeCatalogResolution()
    {
        // Keep the larger source when the window moves back to a lower-DPI screen.
        int physicalPixels = largeIcons.ImageSize.Width;
        if (physicalPixels <= catalogPixels) return;
        catalogPixels = physicalPixels;
        foreach (var section in galleryCards.Sections)
            foreach (var entry in section.Items)
                entry.Icon = GetCatalogIcon(entry.Path, entry);
        foreach (ListViewItem row in items.Items)
        {
            var path = row.Tag as string;
            if (path == null) continue;
            row.ImageIndex = GetCatalogIcon(path, null);
            if (waitingIcons.ContainsKey(path)) pendingRows[path] = row;
        }
    }
}
