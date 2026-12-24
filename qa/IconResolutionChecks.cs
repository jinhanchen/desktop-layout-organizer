using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class IconResolutionChecks
{
    private static readonly List<string> report = new List<string>();
    private static readonly Type shellIcons = typeof(ShellIcons);
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static int failures;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string folder = args[0];
            string multi = Path.Combine(folder, "图标 fixture.ico"), tiny = Path.Combine(folder, "tiny.ico");
            WriteIcon(multi, 16, 32, 48, 72, 256);
            WriteIcon(tiny, 16);
            string target = Path.Combine(folder, "untouched.txt");
            File.WriteAllText(target, "Icon extraction fixture");
            string link = Path.Combine(folder, "custom.lnk");
            CreateLink(link, target, multi);
            string inherited = Path.Combine(folder, "inherited.lnk");
            CreateLink(inherited, multi, null);
            var read = shellIcons.GetMethod("ReadBitmap", Static, null, new[] { typeof(string), typeof(int) }, null);
            report.Add(read == null ? "Reader: legacy ShellIcons.Read." : "Reader: ShellIcons.ReadBitmap.");
            foreach (int size in new[] { 35, 43, 48, 72 })
            {
                using (var rawIcon = Read(read, multi, size))
                using (var rawLink = Read(read, link, size))
                using (var rawInherited = Read(read, inherited, size))
                using (var rawLow = Read(read, tiny, size))
                using (var icon = AtSize(rawIcon, size))
                using (var shortcut = AtSize(rawLink, size))
                using (var targetIcon = AtSize(rawInherited, size))
                using (var low = AtSize(rawLow, size))
                {
                    report.Add(string.Format("Requested {0}px; ICO {1} ({2}), shortcut {3} ({4}), 16px-only ICO {5} ({6}).",
                        size, Dimensions(rawIcon), FrameName(icon), Dimensions(rawLink), FrameName(shortcut),
                        Dimensions(rawLow), FrameName(low)));
                    Check(IsHighFrame(icon, size), size + "px ICO shows a high-resolution source frame");
                    Check(IsHighFrame(shortcut, size), size + "px custom shortcut shows a high-resolution source frame");
                    Check(IsHighFrame(targetIcon, size), size + "px shortcut inherits its target's high-resolution frame");
                    Check(HasTransparentCorners(icon) && HasTransparentCorners(shortcut), size + "px ICO and shortcut preserve transparency");
                    Check(Family(low) == 'R' && HasTransparentCorners(low), size + "px view of a 16px-only ICO retains its artwork and alpha");
                    CheckOverlay(icon, shortcut, size + "px shortcut");
                }
            }
            CheckMissingJumboFrame(read, folder, target);
            CheckLegacyShortcut(read, folder, target);
            CheckNativeDetail();
            CheckConcurrentIconReaders(read, link);
        }
        catch (Exception e) { failures++; report.Add("FAIL " + e); }
        finally { File.WriteAllLines(Path.Combine(args[0], "result.txt"), report, Encoding.UTF8); }
        return failures == 0 ? 0 : 1;
    }

    private static void CheckLegacyShortcut(MethodInfo read, string folder, string target)
    {
        // Reproduce Shell padding even when the test machine uses 100% scale.
        using (var canvas = new Bitmap(256, 256, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(canvas))
        {
            foreach (int edge in new[] { 48, 72, 96, 120 })
            {
                graphics.FillEllipse(Brushes.Blue, 2, 2, edge - 4, edge - 4);
                graphics.FillRectangle(Brushes.White, 0, edge * 2 / 3, edge / 3, edge / 3);
                Check(ShellIcons.IsPaddedJumbo(canvas), edge + "px corner artwork with arrow is padded");
            }
            graphics.Clear(Color.Transparent);
            graphics.FillEllipse(Brushes.Blue, 92, 92, 72, 72);
            Check(!ShellIcons.IsPaddedJumbo(canvas), "small centered artwork retains intentional margins");
        }
        string icon = Path.Combine(folder, "legacy.ico");
        string link = Path.Combine(folder, "legacy.lnk");
        WriteIcon(icon, 16, 32, 48);
        CreateLink(link, target, icon);
        foreach (int size in new[] { 35, 43, 48, 72, 96 })
        using (var image = Read(read, link, size))
        {
            Check(image != null && image.Size == new Size(size, size) && Family(image) != '?' &&
                HasTransparentCorners(image), size + "px legacy shortcut is centered and keeps its transparency");
        }
    }

    private static void CheckNativeDetail()
    {
        foreach (var format in new[] { PixelFormat.Format32bppArgb, PixelFormat.Format32bppPArgb })
        using (var icon = new Bitmap(48, 48, format))
        {
            using (var graphics = Graphics.FromImage(icon)) graphics.Clear(Color.FromArgb(40, 40, 40));
            for (int y = 0; y < 48; y++)
                for (int x = 23; x < 48; x++)
                {
                    int shade = x == 23 ? 78 : x == 24 ? 182 : 220;
                    icon.SetPixel(x, y, Color.FromArgb(shade, shade, shade));
                }
            icon.SetPixel(10, 10, Color.FromArgb(128, 64, 88, 120));
            icon.SetPixel(11, 10, Color.White);
            var edge = icon.GetPixel(10, 10);
            ShellIcons.EnhanceIconDetail(icon);
            int left = icon.GetPixel(23, 20).R, right = icon.GetPixel(24, 20).R;
            Check(left < 78 && left >= 64 && right > 182 && right <= 196 &&
                icon.GetPixel(22, 20).R == 40 && icon.GetPixel(25, 20).R == 220 &&
                icon.GetPixel(10, 10) == edge && icon.GetPixel(11, 10).ToArgb() == Color.White.ToArgb(),
                "Native 48px detail improves without overshoot or alpha changes in " + format);
        }
    }

    private static void CheckConcurrentIconReaders(MethodInfo read, string shortcut)
    {
        var sizes = new[] { 35, 43, 48, 72 };
        var errors = new Exception[sizes.Length];
        var workers = new Thread[errors.Length];
        using (var start = new ManualResetEvent(false))
        {
            for (int index = 0; index < workers.Length; index++)
            {
                int slot = index;
                workers[slot] = new Thread(delegate() {
                    try
                    {
                        start.WaitOne();
                        for (int attempt = 0; attempt < 16; attempt++)
                            using (var image = Read(read, shortcut, sizes[slot]))
                                if (image == null || image.Width != sizes[slot])
                                    throw new InvalidOperationException("The shell image was not available.");
                    }
                    catch (Exception error) { errors[slot] = error; }
                }) { IsBackground = true };
                workers[slot].SetApartmentState(ApartmentState.STA);
                workers[slot].Start();
            }
            start.Set();
            foreach (var worker in workers)
                if (!worker.Join(15000)) throw new TimeoutException("Icon worker did not finish.");
        }
        foreach (var error in errors)
            if (error != null) throw new InvalidOperationException("Concurrent icon worker failed.", error);
        Check(true, "independent STA workers can read the common shell image list concurrently");
    }

    private static void CheckMissingJumboFrame(MethodInfo read, string folder, string target)
    {
        const int size = 72;
        string ico = Path.Combine(folder, "up-to-128.ico");
        string custom = Path.Combine(folder, "custom-128.lnk"), inherited = Path.Combine(folder, "inherited-128.lnk");
        WriteIcon(ico, 16, 32, 48, 128);
        CreateLink(custom, target, ico);
        CreateLink(inherited, ico, null);
        using (var rawIcon = Read(read, ico, size))
        using (var rawCustom = Read(read, custom, size))
        using (var rawInherited = Read(read, inherited, size))
        using (var icon = AtSize(rawIcon, size))
        using (var customIcon = AtSize(rawCustom, size))
        using (var inheritedIcon = AtSize(rawInherited, size))
        {
            // This file has exactly one blue frame: 128px. The 48px frame is green.
            Check(Family(icon) == 'B', "72px ICO without a 256px frame uses its 128px source");
            Check(Family(customIcon) == 'B', "72px custom shortcut without a 256px frame uses its 128px source");
            Check(Family(inheritedIcon) == 'B', "72px inherited shortcut without a 256px frame uses its 128px source");
            Check(HasTransparentCorners(icon) && HasTransparentCorners(customIcon) && HasTransparentCorners(inheritedIcon),
                "128px source preserves transparency in all three views");
            CheckOverlay(icon, customIcon, "Custom shortcut with a 128px source");
            CheckOverlay(icon, inheritedIcon, "Inherited shortcut with a 128px source");
        }
    }

    private static void CheckOverlay(Bitmap icon, Bitmap shortcut, string label)
    {
        // Our artwork is transparent in the left/bottom margins. Only the shortcut should add ink here.
        int size = icon.Width, overlay = 0, control = 0;
        for (int y = size / 2; y < size; y++)
            for (int x = 0; x < size / 2; x++)
            {
                if (icon.GetPixel(x, y).A < 16 && shortcut.GetPixel(x, y).A > 120) overlay++;
                int otherX = size - 1 - x, otherY = size - 1 - y;
                if (icon.GetPixel(otherX, otherY).A < 16 && shortcut.GetPixel(otherX, otherY).A > 120) control++;
            }
        Check(overlay - control >= Math.Max(4, size * size / 300), label +
            " has a lower-left overlay (" + overlay + " changed pixels, opposite corner " + control + ")");
    }

    private static Bitmap Read(MethodInfo current, string path, int pixels)
    {
        if (current != null) return (Bitmap)current.Invoke(null, new object[] { path, pixels });
        // Keep the same checks runnable on the old product to confirm the original upscaling problem.
        var legacy = shellIcons.GetMethod("Read", Static, null, new[] { typeof(string) }, null);
        using (var icon = (Icon)legacy.Invoke(null, new object[] { path }))
            return icon == null ? null : icon.ToBitmap();
    }

    private static string Dimensions(Bitmap image) { return image == null ? "null" : image.Width + "x" + image.Height; }
    private static void Check(bool ok, string text) { if (!ok) failures++; report.Add((ok ? "PASS " : "FAIL ") + text); }

    private static Bitmap AtSize(Bitmap source, int size)
    {
        var image = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        if (source == null) return image;
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            double scale = Math.Min((double)size / source.Width, (double)size / source.Height);
            int w = Math.Max(1, (int)Math.Round(source.Width * scale)), h = Math.Max(1, (int)Math.Round(source.Height * scale));
            graphics.DrawImage(source, new Rectangle((size - w) / 2, (size - h) / 2, w, h), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
        }
        return image;
    }

    // Color identifies the frame even when Shell scales or pads it. The center is clear of the arrow.
    private static char Family(Bitmap image)
    {
        int red = 0, green = 0, blue = 0;
        for (int y = image.Height * 3 / 8; y < image.Height * 5 / 8; y++)
            for (int x = image.Width / 2; x < image.Width * 5 / 8; x++)
            {
                Color c = image.GetPixel(x, y);
                if (c.A < 160) continue;
                if (c.R > c.G + 35 && c.R > c.B + 35) red++;
                if (c.G > c.R + 35 && c.G > c.B + 35) green++;
                if (c.B > c.R + 35 && c.B > c.G + 35) blue++;
            }
        if (red > green + blue) return 'R';
        if (green > red + blue) return 'G';
        return blue > red + green ? 'B' : '?';
    }

    private static bool IsHighFrame(Bitmap image, int requested)
    {
        char family = Family(image);
        return family == 'B' || (requested == 48 && family == 'G');
    }

    private static string FrameName(Bitmap image)
    {
        switch (Family(image))
        {
            case 'R': return "16/32px frame";
            case 'G': return "48px frame";
            case 'B': return "72/256px frame";
            default: return "unrecognized";
        }
    }

    private static bool HasTransparentCorners(Bitmap image)
    {
        return image.GetPixel(1, 1).A < 16 && image.GetPixel(image.Width - 2, 1).A < 16;
    }

    private static void CreateLink(string path, string target, string icon)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        try
        {
            dynamic link = shell.CreateShortcut(path);
            try
            {
                link.TargetPath = target;
                if (icon != null) link.IconLocation = icon + ",0";
                link.Save();
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void WriteIcon(string path, params int[] sizes)
    {
        byte[][] frames = sizes.Select(Frame).ToArray();
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write((ushort)0); file.Write((ushort)1); file.Write((ushort)sizes.Length);
            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                byte side = (byte)(sizes[i] == 256 ? 0 : sizes[i]);
                file.Write(side); file.Write(side); file.Write((ushort)0);
                file.Write((ushort)1); file.Write((ushort)32); file.Write(frames[i].Length); file.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var frame in frames) file.Write(frame);
        }
    }

    private static byte[] Frame(int size)
    {
        // Uncompressed 32-bit ICO DIB, followed by the DWORD-aligned 1-bit transparency mask.
        int stride = ((size + 31) / 32) * 4;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(40); writer.Write(size); writer.Write(size * 2); writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(0); writer.Write(size * size * 4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            var mask = new byte[size * stride];
            for (int row = 0; row < size; row++)
                for (int x = 0; x < size; x++)
                {
                    int y = size - row - 1;
                    bool inside = x >= size / 5 && y >= size / 5 && x < size - size / 5 && y < size - size / 5;
                    int shade = (x / Math.Max(1, size / 12) % 2) * 35;
                    Color c = size <= 32 ? Color.FromArgb(220 - shade, 40, 30) : size == 48 ?
                        Color.FromArgb(30, 220 - shade, 40) : Color.FromArgb(30, 65, 230 - shade);
                    writer.Write(inside ? c.ToArgb() : 0);
                    if (!inside) mask[row * stride + x / 8] |= (byte)(128 >> (x % 8));
                }
            writer.Write(mask);
            return stream.ToArray();
        }
    }
}
