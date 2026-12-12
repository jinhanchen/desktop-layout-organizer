using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

// Each symbol uses the same 24 x 24 SVG viewBox. Only the built-in paths are
// decoded, once. The per-pixel desktop window needs no web view or icon font.
internal static class GroupGlyphs
{
    private sealed class Glyph
    {
        internal readonly Color Tint;
        internal readonly GraphicsPath Outline, Solid;

        internal Glyph(int rgb, string outline, string solid = "")
        {
            Tint = Color.FromArgb(255, Color.FromArgb(rgb));
            Outline = Path(outline);
            Solid = Path(solid);
        }
    }

    private static readonly Dictionary<string, Glyph> Shapes = new Dictionary<string, Glyph> {
        { "grid", new Glyph(0x9EC8FF, "M3 5 C3 3.6 3.6 3 5 3 L8 3 C9.4 3 10 3.6 10 5 L10 8 C10 9.4 9.4 10 8 10 L5 10 C3.6 10 3 9.4 3 8 Z " +
            "M14 16 C14 14.6 14.6 14 16 14 L19 14 C20.4 14 21 14.6 21 16 L21 19 C21 20.4 20.4 21 19 21 L16 21 C14.6 21 14 20.4 14 19 Z",
            "M13.2 4.5 C13.2 3 14 2.2 15.5 2.2 L19.5 2.2 C21 2.2 21.8 3 21.8 4.5 L21.8 8.5 C21.8 10 21 10.8 19.5 10.8 L15.5 10.8 C14 10.8 13.2 10 13.2 8.5 Z " +
            "M2.2 15.5 C2.2 14 3 13.2 4.5 13.2 L8.5 13.2 C10 13.2 10.8 14 10.8 15.5 L10.8 19.5 C10.8 21 10 21.8 8.5 21.8 L4.5 21.8 C3 21.8 2.2 21 2.2 19.5 Z") },
        { "folder", new Glyph(0xFFD278, "M2.5 16 L2.5 6.5 C2.5 5 3.5 4 5 4 L8.5 4 C10 4 10.5 4.5 11.5 5.5 L13 7 L19 7 C20.5 7 21.5 8 21.5 9.5 L21.5 15",
            "M2 12 C2 10.6 2.7 10 4 10 L20 10 C21.5 10 22.3 10.7 22 12.4 L21.2 18 C21 19.9 20 20.6 18.2 20.6 L5.8 20.6 C4 20.6 3 19.9 2.8 18 Z") },
        { "star", new Glyph(0xFFCE70, "", "M10.6 3 C11.2 1.7 12.8 1.7 13.4 3 L16 8.2 L21.4 9 C23 9.2 23.3 10.8 22.2 11.8 L18.2 15.7 L19.2 21 C19.4 22.4 18 23 16.8 22.4 L12 19.8 L7.2 22.4 C6 23 4.6 22.4 4.8 21 L5.8 15.7 L1.8 11.8 C0.7 10.8 1 9.2 2.6 9 L8 8.2 Z") },
        { "work", new Glyph(0xF5BB94, "M8 7 L8 5 C8 3.6 8.8 3 10 3 L14 3 C15.2 3 16 3.6 16 5 L16 7 M5 7 L19 7 C21 7 22 8 22 10 L22 17.5 C22 19.5 21 20.5 19 20.5 L5 20.5 C3 20.5 2 19.5 2 17.5 L2 10 C2 8 3 7 5 7 Z M2 11 C8 14.4 16 14.4 22 11 M12 12.5 L12 15") },
        { "code", new Glyph(0x76E5DF, "M7 6.6 L1.9 12 L7 17.4 M14.3 3.5 L9.7 20.5 M17 6.6 L22.1 12 L17 17.4") },
        { "music", new Glyph(0xFFA7C9, "M8 17 L8 6 L20 3 L20 14 M8 9 L20 6",
            "M9 17 C9 21.6 1 23.6 1 18.7 C1 15 5.8 14 9 14 Z M21 14 C21 18.6 13 20.6 13 15.7 C13 12 17.8 11 21 11 Z") },
        { "game", new Glyph(0xFFAA8B, "M6.5 5.8 C8.8 5.3 10.1 6.4 12 6.4 C13.9 6.4 15.2 5.3 17.5 5.8 C20 6.4 21.1 10.4 22 16.4 C22.5 20.4 19.7 21 17.6 18.6 L15.4 16 L8.6 16 L6.4 18.6 C4.3 21 1.5 20.4 2 16.4 C2.9 10.4 4 6.4 6.5 5.8 Z M5.7 11.2 L9.7 11.2 M7.7 9.2 L7.7 13.2 M15.2 12.3 L15.4 12.3 M17.8 9.8 L18 9.8") },
        { "layers", new Glyph(0x9EB4FF, "M2.5 12.2 L12 17 L21.5 12.2 M2.5 16.7 L12 21.5 L21.5 16.7",
            "M11 2.1 C11.6 1.8 12.4 1.8 13 2.1 L21.5 6.4 C22.5 6.9 22.5 7.8 21.5 8.3 L13 12.6 C12.4 12.9 11.6 12.9 11 12.6 L2.5 8.3 C1.5 7.8 1.5 6.9 2.5 6.4 Z") },
        { "spark", new Glyph(0xCEABFF, "M18.7 2 L18.7 7.4 M16 4.7 L21.4 4.7",
            "M9 4 C9.3 2.7 10.7 2.7 11 4 C12.3 9.4 13.4 10.5 18.4 12 C19.7 12.4 19.7 13.6 18.4 14 C13.4 15.5 12.3 16.6 11 22 C10.7 23.3 9.3 23.3 9 22 C7.7 16.6 6.6 15.5 1.6 14 C0.3 13.6 0.3 12.4 1.6 12 C6.6 10.5 7.7 9.4 9 4 Z") },
        { "person", new Glyph(0x83E6C0, "M3.6 20.4 C3.6 12.2 20.4 12.2 20.4 20.4 L3.6 20.4 Z",
            "M7.2 7 C7.2 0.6 16.8 0.6 16.8 7 C16.8 13.4 7.2 13.4 7.2 7 Z") },
        { "branch", new Glyph(0xA7B7FF, "M6 3 L6 16 M6 16 C6 10.5 18 14 18 7.8 M15.3 5.4 C15.3 1.8 20.7 1.8 20.7 5.4 C20.7 9 15.3 9 15.3 5.4 Z M3.3 18.5 C3.3 14.9 8.7 14.9 8.7 18.5 C8.7 22.1 3.3 22.1 3.3 18.5 Z") },
        { "bot", new Glyph(0xF8ABD8, "M12 3 L12 7 M7 7 L17 7 C20 7 21 8.5 21 11 L21 16 C21 18.5 20 20 17 20 L7 20 C4 20 3 18.5 3 16 L3 11 C3 8.5 4 7 7 7 Z M8.6 12.5 L8.6 14.5 M15.4 12.5 L15.4 14.5 M1 12.5 L1 14.5 M23 12.5 L23 14.5") },
        { "apps", new Glyph(0x85D5FF, "M3 5 C3 3.6 3.6 3 5 3 L8 3 C9.4 3 10 3.6 10 5 L10 8 C10 9.4 9.4 10 8 10 L5 10 C3.6 10 3 9.4 3 8 Z " +
            "M3 16 C3 14.6 3.6 14 5 14 L8 14 C9.4 14 10 14.6 10 16 L10 19 C10 20.4 9.4 21 8 21 L5 21 C3.6 21 3 20.4 3 19 Z " +
            "M14 16 C14 14.6 14.6 14 16 14 L19 14 C20.4 14 21 14.6 21 16 L21 19 C21 20.4 20.4 21 19 21 L16 21 C14.6 21 14 20.4 14 19 Z",
            "M16.5 1.8 C17.2 1.1 18 1.1 18.7 1.8 L22.2 5.3 C22.9 6 22.9 6.8 22.2 7.5 L18.7 11 C18 11.7 17.2 11.7 16.5 11 L13 7.5 C12.3 6.8 12.3 6 13 5.3 Z") },
        { "sun", new Glyph(0xFFCA7B, "M12 1.8 L12 3.8 M12 20.2 L12 22.2 M1.8 12 L3.8 12 M20.2 12 L22.2 12 M4.8 4.8 L6.2 6.2 M17.8 17.8 L19.2 19.2 M4.8 19.2 L6.2 17.8 M17.8 6.2 L19.2 4.8",
            "M6.6 12 C6.6 4.8 17.4 4.8 17.4 12 C17.4 19.2 6.6 19.2 6.6 12 Z") },
        { "collapse", new Glyph(0, "M5 15 L12 8 L19 15") },
        { "expand", new Glyph(0, "M5 9 L12 16 L19 9") },
        { "locked", new Glyph(0, LockBody + " M7 10 L7 7 C7 0.5 17 0.5 17 7 L17 10") },
        { "unlocked", new Glyph(0, LockBody + " M7 10 L7 7 C7 0.5 17 0.5 17 7") },
        { "more", new Glyph(0, "M4 12 L4.4 12 M11.8 12 L12.2 12 M19.6 12 L20 12") }
    };
    private const string LockBody = "M6 10 L18 10 C19.4 10 20 10.7 20 12 L20 19 C20 20.4 19.4 21 18 21 L6 21 C4.6 21 4 20.4 4 19 L4 12 C4 10.7 4.6 10 6 10 Z M12 14.5 L12 16.5";

    private static GraphicsPath Path(string data)
    {
        var result = new GraphicsPath();
        var tokens = data.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        int index = 0;
        Func<float> number = () => float.Parse(tokens[index++], CultureInfo.InvariantCulture);
        Func<PointF> point = () => new PointF(number(), number());
        var last = PointF.Empty;
        while (index < tokens.Length)
        {
            string token = tokens[index++];
            switch (token[0])
            {
                case 'M':
                    result.StartFigure();
                    last = new PointF(float.Parse(token.Substring(1), CultureInfo.InvariantCulture), number());
                    break;
                case 'L':
                    var line = new PointF(float.Parse(token.Substring(1), CultureInfo.InvariantCulture), number());
                    result.AddLine(last, line);
                    last = line;
                    break;
                case 'C':
                    var c1 = new PointF(float.Parse(token.Substring(1), CultureInfo.InvariantCulture), number());
                    var c2 = point();
                    var end = point();
                    result.AddBezier(last, c1, c2, end);
                    last = end;
                    break;
                case 'Z': result.CloseFigure(); break;
                default: throw new FormatException("Invalid built-in symbol command.");
            }
        }
        return result;
    }

    private static Glyph Get(string name)
    {
        Glyph shape;
        return name != null && Shapes.TryGetValue(name, out shape) ? shape : Shapes["grid"];
    }

    internal static void Shade(Graphics g, Rectangle box, int header, int transparency)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        int depth = Math.Min(72, 100 - transparency);
        using (var shade = new SolidBrush(Color.FromArgb(depth, 8, 14, 34)))
            g.FillRectangle(shade, box);
        var band = new Rectangle(box.Left, box.Top, box.Width, Math.Max(1, header));
        using (var light = new LinearGradientBrush(band, Color.FromArgb(21, 223, 237, 255),
            Color.FromArgb(4, 223, 237, 255), LinearGradientMode.Vertical))
            g.FillRectangle(light, band);
    }

    internal static void Badge(Graphics g, Rectangle box, string name, Color accent, bool contrast)
    {
        if (box.Width < 2 || box.Height < 2) return;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var tint = Get(name).Tint;
            var top = Color.FromArgb((tint.R * 2 + 255) / 3, (tint.G * 2 + 255) / 3, (tint.B * 2 + 255) / 3);
            var ink = contrast ? SystemColors.HighlightText :
                Color.FromArgb((tint.R + accent.R) / 7, (tint.G + accent.G) / 7, (tint.B + accent.B) / 7);
            var rect = new RectangleF(box.X, box.Y, box.Width - 1, box.Height - 1);
            using (var shape = ItemHover.RoundedRectangle(rect, box.Width * .31f))
            using (var fill = new LinearGradientBrush(box, contrast ? SystemColors.Highlight : top,
                contrast ? SystemColors.Highlight : tint, 78f))
            using (var rim = new Pen(contrast ? ink : Color.FromArgb(110, Color.White)))
            {
                g.FillPath(fill, shape);
                g.DrawPath(rim, shape);
            }
            int pad = Math.Max(1, (int)Math.Round(box.Width * .14));
            Draw(g, Rectangle.Inflate(box, -pad, -pad), name, ink);
        }
        finally { g.Restore(state); }
    }

    internal static void Draw(Graphics g, Rectangle box, string name, Color ink)
    {
        int side = Math.Min(box.Width, box.Height);
        if (side < 1) return;
        var state = g.Save();
        try
        {
            var shape = Get(name);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.X + (box.Width - side - 1) / 2f, box.Y + (box.Height - side - 1) / 2f);
            g.ScaleTransform(side / 24f, side / 24f);
            if (shape.Solid.PointCount != 0)
                using (var fill = new SolidBrush(ink)) g.FillPath(fill, shape.Solid);
            if (shape.Outline.PointCount != 0)
                using (var pen = new Pen(ink, name == "more" ? 3.7f : 2.15f) {
                    LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawPath(pen, shape.Outline);
        }
        finally { g.Restore(state); }
    }
}
