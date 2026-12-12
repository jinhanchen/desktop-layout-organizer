using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class AppearanceChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        Persistence();
        Material();
        ReentrantWallpaper();
        Symbols();
        CompactRows();
        HoverFeedback();
        Console.WriteLine("PASS appearance: legacy XML, validation, inheritance, cached blur, transparency, 14 symbols and 5 actions");
    }

    private static void HoverFeedback()
    {
        using (var fade = new ItemHover(delegate { }))
        using (var preview = new Bitmap(60, 40))
        using (var g = Graphics.FromImage(preview))
        {
            var rect = new Rectangle(4, 4, 50, 30);
            fade.Change(true, false);
            Check(fade.Strength == 1, "Immediate hover must be fully visible without waiting for a timer.");
            var background = SystemInformation.HighContrast ? SystemColors.Highlight : Color.White;
            g.Clear(background);
            ItemHover.Paint(g, rect, 1, fade.Strength, false, true);
            Check(preview.GetPixel(29, 18).ToArgb() == background.ToArgb(),
                "A hover outline must preserve the selected item's background.");
            Check(Enumerable.Range(3, 5).Any(y => preview.GetPixel(29, y).ToArgb() != background.ToArgb()),
                "Hover must draw a visible outline around the target.");
            fade.Change(false);
            g.Clear(Color.White);
            ItemHover.Paint(g, rect, 1, fade.Strength, false, false);
            Check(fade.Strength == 0 && Enumerable.Range(3, 5).All(y => preview.GetPixel(29, y).ToArgb() == Color.White.ToArgb()),
                "Leaving the item must remove its outline.");
        }
        Console.WriteLine("PASS hover: immediate outline, preserved selection, clean pointer leave");
    }

    private static void Persistence()
    {
        string folder = Path.Combine(Path.GetTempPath(), "DesktopOrganizer-Appearance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "layout.xml");
        try
        {
            const string group = "<Groups><Group><Id>one</Id><Name>Work</Name><Paths><string>original.txt</string></Paths></Group></Groups>";
            var file = new DataFile(path);
            File.WriteAllText(path, "<OrganizerData>" + group + "</OrganizerData>");
            var data = file.Load();
            Check(data.Appearance.Blur == 50 && data.Appearance.Transparency == 20 &&
                data.Appearance.Tint == "#3D4D5E" && AppearanceStyle.EffectiveSymbol(data.Groups[0]) == "grid",
                "Missing optional appearance nodes must preserve the original material defaults.");
            string invalidGroup = group.Replace("</Group>", "<Symbol>unsupported</Symbol><AccentColor>red</AccentColor></Group>");
            File.WriteAllText(path, "<OrganizerData>" + invalidGroup +
                "<Appearance><Blur>invalid</Blur><Transparency>200</Transparency><Tint>#nope</Tint></Appearance></OrganizerData>");
            data = file.Load();
            var first = data.Groups.Single();
            Check(!file.Recovered && data.Appearance.Blur == 50 && data.Appearance.Transparency == 100 &&
                data.Appearance.Tint == "#3D4D5E" && first.Symbol == "" && first.AccentColor == "" &&
                first.Paths.Single() == "original.txt", "Invalid appearance fields must be repaired independently of group content.");
            data.Appearance.Blur = -4;
            data.Appearance.Tint = "#f5edab";
            first.Symbol = "music";
            first.AccentColor = "#1c77a6";
            var second = new Group { Name = "Other" };
            data.Groups.Add(second);
            file.Save(data);
            var saved = file.Load();
            Check(saved.Appearance.Blur == 0 && saved.Appearance.Tint == "#F5EDAB" &&
                AppearanceStyle.EffectiveColor(saved.Appearance, saved.Groups[0]).ToArgb() == Color.FromArgb(28,119,166).ToArgb() &&
                AppearanceStyle.EffectiveColor(saved.Appearance, saved.Groups[1]).ToArgb() == Color.FromArgb(245,237,171).ToArgb() &&
                AppearanceStyle.EffectiveSymbol(saved.Groups[0]) == "music" && saved.Groups[0].Paths.Single() == "original.txt",
                "Group overrides, inheritance, and original references must round trip.");
        }
        finally
        {
            foreach (string generated in Directory.EnumerateFiles(folder)) File.Delete(generated);
            Directory.Delete(folder);
        }
    }

    private static Bitmap Pattern(Rectangle bounds)
    {
        var image = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White, image.Width / 2, 0, image.Width / 2, image.Height);
        }
        return image;
    }

    private static void Material()
    {
        var bounds = new Rectangle(-80, 25, 400, 240);
        var display = new Display { Bounds = bounds, Work = bounds, Primary = true, Id = "fixture" };
        int reads = 0, previousBand = -1;
        using (var glass = new Glass(new[] { display }, delegate(Rectangle monitor, Rectangle span) {
            Check(monitor == bounds && span == bounds, "Negative monitor coordinates must be preserved.");
            reads++;
            return Pattern(bounds);
        }))
        using (var frame = new Bitmap(bounds.Width, bounds.Height))
        using (var g = Graphics.FromImage(frame))
        {
            var settings = new AppearanceSettings { Transparency = 100 };
            var canvas = new Rectangle(Point.Empty, frame.Size);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            foreach (int blur in new[] { 0, 50, 100 })
            {
                settings.Blur = blur;
                Bitmap texture = glass.Texture(bounds, blur);
                Check(object.ReferenceEquals(texture, glass.Texture(bounds, blur)), "Repeated paints must reuse the active blur texture.");
                Glass.PaintSample(g, canvas, texture, settings, Color.OrangeRed);
                int band = Enumerable.Range(3, frame.Width - 6).Count(x => {
                    int r = frame.GetPixel(x, frame.Height / 2).R;
                    return r > 8 && r < 247;
                });
                Check(blur == 0 ? band <= 2 : band >= previousBand + 10, "Increasing blur must spread the sampled edge.");
                previousBand = band;
            }
            settings.Blur = 0;
            var sharp = glass.Texture(bounds, 0);
            int previous = -1;
            foreach (int trans in new[] { 0, 50, 100 })
            {
                settings.Transparency = trans;
                Glass.PaintSample(g, canvas, sharp, settings, Color.Blue);
                int red = frame.GetPixel(frame.Width - 20, 20).R;
                Check(red > previous && (trans != 0 || red == 0) && (trans != 100 || red == 255),
                    "Transparency must expose increasing wallpaper detail even in opaque wallpaper mode.");
                previous = red;
            }
            if (!SystemInformation.HighContrast)
            {
                settings.Transparency = 0;
                glass.Paint(g, bounds, true, true, settings, Color.OrangeRed);
                Check(frame.GetPixel(20, 20).ToArgb() == Color.OrangeRed.ToArgb(),
                    "The desktop paint path must use the selected group tint.");
                settings.Transparency = 100;
                glass.Paint(g, bounds, true, true, settings, Color.Blue);
                Check(frame.GetPixel(20, 20).ToArgb() == Color.Black.ToArgb() &&
                    frame.GetPixel(380, 20).ToArgb() == Color.White.ToArgb(), "Opaque compatibility must show the actual wallpaper.");
                settings.Transparency = 50;
                glass.Paint(g, bounds, true, false, settings, Color.Blue);
                Check(Math.Abs(frame.GetPixel(380, 20).A - Glass.BackgroundAlpha(true, false, false, 50, 0)) <= 1,
                    "The live layered surface must respond to the transparency slider.");
            }
            Check(reads == 1, "Changing group tint, transparency or blur must not reopen the wallpaper.");
        }
    }

    private static void ReentrantWallpaper()
    {
        var display = new Display { Bounds = new Rectangle(0, 0, 100, 60) };
        Glass active = null;
        int reads = 0;
        using (active = new Glass(new[] { display }, delegate(Rectangle bounds, Rectangle span) {
            reads++;
            Check(reads == 1 && active.Texture(bounds, 75) == null, "Nested paints must reuse the pending wallpaper read.");
            return Pattern(bounds);
        }))
        {
            var first = active.Texture(display.Bounds, 15);
            Check(first != null && object.ReferenceEquals(first, active.Texture(display.Bounds, 15)) &&
                !object.ReferenceEquals(first, active.Texture(display.Bounds, 75)) && reads == 1,
                "A reentrant read must preserve the correct blur cache.");
        }

        Glass replaced = null;
        Bitmap late = null;
        using (replaced = new Glass(new[] { display }, delegate(Rectangle bounds, Rectangle span) {
            replaced.Dispose();
            late = Pattern(bounds);
            return late;
        }))
        {
            Check(replaced.Texture(display.Bounds, 50) == null && replaced.Texture(display.Bounds, 0) == null,
                "A material retired during the COM call must discard the late result.");
            bool released = false;
            try { late.GetPixel(0, 0); }
            catch (ArgumentException) { released = true; }
            Check(released, "The retired material must release the late wallpaper bitmap.");
        }
    }

    private static void CompactRows()
    {
        foreach (int height in new[] { 310, 334, 337, 367 })
        {
            int pitch = GroupViewport.CompactPitch(height, 126, 5);
            var view = new GroupViewport(new Rectangle(8, 54, 360, height), 120, pitch, 15, false, 0);
            Check(view.Area.Contains(view.Cell(8)) && view.Hit(view.Cell(8).Location) == 8 &&
                view.Insertion(view.Cell(8).Location) == 8, "Three visible rows must agree with hit testing.");
            var end = new GroupViewport(view.Area, 120, pitch, 15, false, view.MaximumOffset);
            Check(end.Area.Contains(end.Cell(14)) && end.Hit(end.Cell(14).Location) == 14,
                "The final item must remain accessible after scrolling.");
        }
        Check(GroupViewport.CompactPitch(310, 126, 2) == 126, "Do not shrink rows that already fit.");
    }

    private static void Symbols()
    {
        var seen = new HashSet<string>();
        var automatic = new Group { Name = "AI 游戏" };
        Check(AppearanceStyle.EffectiveSymbol(automatic) == "game" && automatic.Symbol == "", "Automatic icon is display-only.");
        automatic.Symbol = "branch";
        automatic.Name = "个人空间";
        Check(AppearanceStyle.EffectiveSymbol(automatic) == "branch", "A manual icon must survive a rename.");
        automatic.Symbol = "";
        Check(AppearanceStyle.EffectiveSymbol(automatic) == "person", "Automatic icon follows the current group name.");
        foreach (string symbol in new[] { "grid", "folder", "star", "work", "code", "music", "game", "layers",
            "spark", "person", "branch", "bot", "apps", "sun", "collapse", "expand", "locked", "unlocked", "more" })
        using (var icon = new Bitmap(36, 36))
        using (var g = Graphics.FromImage(icon))
        {
            AppearanceStyle.DrawSymbol(g, new Rectangle(2, 2, 32, 32), symbol, Color.Cyan);
            var pixels = new byte[icon.Width * icon.Height];
            for (int y = 0; y < icon.Height; y++)
                for (int x = 0; x < icon.Width; x++) pixels[y * icon.Width + x] = icon.GetPixel(x, y).A;
            Check(pixels.Count(p => p > 128) > 30 && seen.Add(Convert.ToBase64String(pixels)),
                "Each gallery symbol must paint a distinct visible icon: " + symbol);
        }
    }
}
