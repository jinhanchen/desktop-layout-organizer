using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Xml.Serialization;

public sealed class AppearanceSettings
{
    internal const string DefaultTint = "#3D4D5E";
    internal const int DefaultBlur = 50, DefaultTransparency = 20;
    private int blur = DefaultBlur, transparency = DefaultTransparency;
    private string tint = DefaultTint;

    [XmlIgnore]
    public int Blur { get { return blur; } set { blur = Math.Max(0, Math.Min(100, value)); } }
    [XmlIgnore]
    public int Transparency
    {
        get { return transparency; }
        set { transparency = Math.Max(0, Math.Min(100, value)); }
    }
    public string Tint { get { return tint; } set { tint = AppearanceStyle.NormalizeTint(value, DefaultTint); } }

    // Invalid optional appearance values must not prevent loading the user's groups and paths.
    [XmlElement("Blur")]
    public string StoredBlur
    {
        get { return Blur.ToString(CultureInfo.InvariantCulture); }
        set { Blur = ReadPercent(value, DefaultBlur); }
    }
    [XmlElement("Transparency")]
    public string StoredTransparency
    {
        get { return Transparency.ToString(CultureInfo.InvariantCulture); }
        set { Transparency = ReadPercent(value, DefaultTransparency); }
    }

    private static int ReadPercent(string input, int fallback)
    {
        int number;
        return int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : fallback;
    }

    internal AppearanceSettings Copy() { return (AppearanceSettings)MemberwiseClone(); }
}

public static class AppearanceStyle
{
    internal static string NormalizeTint(string text, string fallback)
    {
        int rgb;
        if (text == null || text.Length != 7 || text[0] != '#' ||
            !int.TryParse(text.Substring(1), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out rgb)) return fallback;
        return "#" + rgb.ToString("X6", CultureInfo.InvariantCulture);
    }

    internal static string NormalizeSymbol(string symbol)
    {
        switch (symbol)
        {
            case "grid": case "folder": case "star": case "work":
            case "code": case "music": case "game": case "layers": return symbol;
            default: return "";
        }
    }

    public static Color EffectiveColor(AppearanceSettings settings, Group group)
    {
        string hex = group != null && group.AccentColor.Length != 0 ? group.AccentColor :
            settings != null ? settings.Tint : AppearanceSettings.DefaultTint;
        int rgb = int.Parse(hex.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return Color.FromArgb(255, Color.FromArgb(rgb));
    }

    public static string EffectiveSymbol(Group group)
    {
        return group == null || group.Symbol.Length == 0 ? "grid" : group.Symbol;
    }

    internal static void DrawBadge(Graphics g, Rectangle bounds, string symbol, Color accent, bool highContrast)
    {
        Color fillColor = highContrast ? SystemColors.Highlight : accent;
        Color ink = highContrast ? SystemColors.HighlightText :
            (fillColor.R * 299 + fillColor.G * 587 + fillColor.B * 114 >= 144000 ? Color.Black : Color.White);
        using (var fill = new SolidBrush(fillColor)) g.FillEllipse(fill, bounds);
        using (var border = new Pen(Color.FromArgb(100, highContrast ? ink : Color.White))) g.DrawEllipse(border, bounds);
        int pad = Math.Max(1, bounds.Width / 5);
        DrawSymbol(g, Rectangle.Inflate(bounds, -pad, -pad), symbol, ink);
    }

    public static void DrawSymbol(Graphics g, Rectangle bounds, string symbol, Color color)
    {
        int side = Math.Min(bounds.Width, bounds.Height);
        if (side <= 0) return;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(bounds.Left + (bounds.Width - side) / 2f, bounds.Top + (bounds.Height - side) / 2f);
            g.ScaleTransform(side / 24f, side / 24f);
            using (var p = new Pen(color, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var fill = new SolidBrush(color))
            {
                switch (symbol)
                {
                    case "folder":
                        g.DrawPolygon(p, new[] { new Point(2,5), new Point(9,5), new Point(12,8),
                            new Point(22,8), new Point(22,20), new Point(2,20) }); break;
                    case "star":
                        g.DrawPolygon(p, new[] { new Point(12,2), new Point(15,9), new Point(22,10),
                            new Point(17,15), new Point(18,22), new Point(12,18), new Point(6,22),
                            new Point(7,15), new Point(2,10), new Point(9,9) }); break;
                    case "work":
                        g.DrawRectangle(p, 2,8,20,13); g.DrawRectangle(p, 8,4,8,4);
                        g.DrawLine(p,2,13,22,13); g.DrawLine(p,11,15,13,15); break;
                    case "code":
                        g.DrawLines(p, new[] { new Point(7,7), new Point(2,12), new Point(7,17) });
                        g.DrawLine(p,14,5,10,19);
                        g.DrawLines(p, new[] { new Point(17,7), new Point(22,12), new Point(17,17) }); break;
                    case "music":
                        g.DrawLines(p, new[] { new Point(8,17), new Point(8,6), new Point(20,3), new Point(20,15) });
                        g.DrawLine(p,8,9,20,6);
                        g.FillEllipse(fill,2,15,7,6); g.FillEllipse(fill,14,13,7,6); break;
                    case "game":
                        using (var pad = new GraphicsPath())
                        {
                            pad.AddBezier(5,7,7,5,9,7,12,7);
                            pad.AddBezier(12,7,16,7,18,5,20,8);
                            pad.AddBezier(20,8,25,21,20,22,16,16);
                            pad.AddLine(16,16,8,16);
                            pad.AddBezier(8,16,3,23,-1,19,4,9); pad.CloseFigure();
                            g.DrawPath(p,pad);
                        }
                        g.DrawLine(p,5,11,10,11); g.DrawLine(p,7.5f,8.5f,7.5f,13.5f);
                        g.FillEllipse(fill,16,9,2.4f,2.4f); g.FillEllipse(fill,18,12,2.4f,2.4f); break;
                    case "layers":
                        g.DrawPolygon(p, new[] { new Point(2,8), new Point(12,3), new Point(22,8), new Point(12,13) });
                        g.DrawLines(p, new[] { new Point(2,13), new Point(12,18), new Point(22,13) });
                        g.DrawLines(p, new[] { new Point(2,17), new Point(12,22), new Point(22,17) }); break;
                    default:
                        for (int i = 0; i < 4; i++) g.DrawRectangle(p, 3 + i % 2 * 11, 3 + i / 2 * 11, 7, 7);
                        break;
                }
            }
        }
        finally { g.Restore(state); }
    }
}
