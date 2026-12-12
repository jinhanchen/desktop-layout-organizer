using System;
using System.Drawing;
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
            case "code": case "music": case "game": case "layers":
            case "spark": case "person": case "branch": case "bot": case "apps": case "sun": return symbol;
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

    // Automatic icons are display-only. Renaming a group never overwrites an explicit choice.
    internal static string AutomaticSymbol(string name)
    {
        string value = (name ?? "").Trim().ToLowerInvariant();
        if (value.Contains("游戏") || value.Contains("game")) return "game";
        if (value.Contains("github") || value.Contains("gitlab") || value.Contains("仓库")) return "branch";
        if (value.Contains("机器人") || value.Contains("智能体") || value.Contains("agent")) return "bot";
        if (value.Contains("代码") || value.Contains("开发") || value.Contains("coding") || value.Contains("code")) return "code";
        if (value.Contains("音乐") || value.Contains("music")) return "music";
        if (value.Contains("个人") || value.Contains("私人") || value.Contains("personal")) return "person";
        if (value.Contains("应用") || value.Contains("软件") || value == "apps") return "apps";
        if (value.StartsWith("ai", StringComparison.Ordinal) || value.Contains("人工智能")) return "spark";
        if (value.Contains("工作") || value.Contains("办公")) return "work";
        if (value.Contains("项目") || value.Contains("文件") || value.Contains("资料")) return "folder";
        if (value.StartsWith("solar", StringComparison.Ordinal) || value.Contains("太阳")) return "sun";
        return "grid";
    }

    public static string EffectiveSymbol(Group group)
    {
        if (group == null) return "grid";
        return group.Symbol.Length == 0 ? AutomaticSymbol(group.Name) : group.Symbol;
    }

    internal static void DrawBadge(Graphics g, Rectangle bounds, string symbol, Color accent, bool highContrast)
    {
        GroupGlyphs.Badge(g, bounds, symbol, accent, highContrast);
    }

    public static void DrawSymbol(Graphics g, Rectangle bounds, string symbol, Color color)
    {
        GroupGlyphs.Draw(g, bounds, symbol, color);
    }
}
