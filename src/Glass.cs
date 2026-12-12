using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Glass : IDisposable
{
    private readonly Dictionary<Rectangle, Bitmap> originals = new Dictionary<Rectangle, Bitmap>();
    private readonly Dictionary<Rectangle, Bitmap> surfaces = new Dictionary<Rectangle, Bitmap>();
    private readonly Display[] displays;
    private readonly Rectangle span;
    private readonly Func<Rectangle, Rectangle, Bitmap> readTexture;
    private Task<Bitmap> primaryTexture;
    private int cachedBlur = -1;
    private bool disposed;
    internal static readonly Color BaseColor = Color.FromArgb(61, 77, 94);

    public Glass(Display[] displays) : this(displays, Wallpaper.ReadTexture) { }

    internal Glass(Display[] displays, Func<Rectangle, Rectangle, Bitmap> readTexture)
    {
        this.displays = displays;
        this.readTexture = readTexture;
        span = displays.Select(d => d.Bounds).Aggregate(Rectangle.Empty,
            (bounds, next) => bounds.IsEmpty ? next : Rectangle.Union(bounds, next));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void RoundWindow(IntPtr window)
    {
        int rounded = 2;
        DwmSetWindowAttribute(window, 33, ref rounded, sizeof(int));
    }

    internal static int BackgroundAlpha(bool translucent, bool wallpaperOnly, bool highContrast,
        int transparency = AppearanceSettings.DefaultTransparency, int blur = AppearanceSettings.DefaultBlur)
    {
        if (!translucent || wallpaperOnly || highContrast) return 255;
        // At high blur, use more of the blurred wallpaper and less of the sharp live desktop.
        // An alpha of one preserves drag-and-drop hit testing even on clear glass.
        double liveShare = 1 - Math.Pow(blur / 100d, 2.2);
        return Math.Max(1, 255 - (int)Math.Round(255 * transparency / 100d * liveShare));
    }

    // Topology orders the primary screen first. Decode it while WinForms builds the
    // tray and group windows. Only the UI thread ever touches the bitmap caches.
    internal void PrefetchPrimary()
    {
        if (disposed || displays.Length == 0 || primaryTexture != null || originals.Count != 0) return;
        var display = displays[0].Bounds;
        primaryTexture = Task.Run(() => readTexture(display, span));
    }

    internal Bitmap Texture(Rectangle display, int blur)
    {
        if (disposed) return null;
        Bitmap original, texture;
        if (!originals.TryGetValue(display, out original))
        {
            // Desktop Wallpaper COM can dispatch another WM_PAINT while reading the picture.
            // Nested paints use the already-filled material color until this read completes.
            originals.Add(display, null);
            try
            {
                if (primaryTexture != null && display == displays[0].Bounds)
                {
                    var pending = primaryTexture;
                    primaryTexture = null;
                    try { original = pending.GetAwaiter().GetResult(); }
                    catch (ExternalException) { original = readTexture(display, span); }
                }
                else original = readTexture(display, span);
            }
            catch { originals.Remove(display); throw; }
            if (disposed)
            {
                if (original != null) original.Dispose();
                return null;
            }
            originals[display] = original;
        }
        if (original == null) return null;
        // The desktop uses the original while groups use the blurred image.
        // Reading the original should not discard the groups' prepared surfaces.
        if (blur == 0 || (original.Width == 1 && original.Height == 1)) return original;
        if (cachedBlur != blur)
        {
            Clear(surfaces);
            cachedBlur = blur;
        }
        if (!surfaces.TryGetValue(display, out texture))
        {
            texture = BlurWallpaper(original, display, display, 2, Color.Black, blur);
            surfaces.Add(display, texture);
        }
        return texture;
    }

    public void Paint(Graphics graphics, Rectangle screenBounds, bool translucent, bool wallpaperOnly,
        AppearanceSettings settings, Color tint)
    {
        bool highContrast = SystemInformation.HighContrast;
        int alpha = BackgroundAlpha(translucent, wallpaperOnly, highContrast, settings.Transparency, settings.Blur);
        var saved = graphics.Save();
        try
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using (var baseLayer = new SolidBrush(Color.FromArgb(alpha, highContrast ? SystemColors.Window : tint)))
                graphics.FillRectangle(baseLayer, 0, 0, screenBounds.Width, screenBounds.Height);
            if (highContrast || settings.Transparency == 0) return;
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            using (var attributes = MaterialAttributes(settings.Transparency, tint, alpha))
            {
                foreach (var display in displays)
                {
                    var overlap = Rectangle.Intersect(screenBounds, display.Bounds);
                    if (overlap.Width <= 0 || overlap.Height <= 0) continue;
                    Bitmap background = Texture(display.Bounds, settings.Blur);
                    if (background == null) continue;
                    var v = display.Bounds;
                    // A full display at native resolution already has its final
                    // wallpaper pixels. No tint, resampling or alpha conversion.
                    if (wallpaperOnly && settings.Transparency == 100 && settings.Blur == 0 &&
                        overlap == v && background.Size == v.Size)
                    {
                        graphics.DrawImageUnscaled(background, v.X - screenBounds.X, v.Y - screenBounds.Y);
                        continue;
                    }
                    float xScale = (float)background.Width / v.Width, yScale = (float)background.Height / v.Height;
                    var sample = new RectangleF((overlap.X - v.X) * xScale, (overlap.Y - v.Y) * yScale,
                        overlap.Width * xScale, overlap.Height * yScale);
                    overlap.Offset(-screenBounds.X, -screenBounds.Y);
                    graphics.DrawImage(background, overlap, sample.X, sample.Y, sample.Width, sample.Height,
                        GraphicsUnit.Pixel, attributes);
                }
            }
        }
        finally { graphics.Restore(saved); }
    }

    private static ImageAttributes MaterialAttributes(int transparency, Color tint, int alpha)
    {
        float photo = (float)Math.Sqrt(transparency / 100d);
        float pigment = (1 - photo) / 255f;
        var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix {
            Matrix00 = photo, Matrix11 = photo, Matrix22 = photo, Matrix33 = alpha / 255f,
            Matrix40 = pigment * tint.R, Matrix41 = pigment * tint.G, Matrix42 = pigment * tint.B
        });
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        return attributes;
    }

    internal static void PaintSample(Graphics g, Rectangle bounds, Bitmap texture, AppearanceSettings settings, Color tint)
    {
        using (var attributes = MaterialAttributes(settings.Transparency, tint, 255))
            g.DrawImage(texture, bounds, 0, 0, texture.Width, texture.Height, GraphicsUnit.Pixel, attributes);
    }

    public void PaintWorkspace(Graphics graphics, Rectangle screenBounds, Color tint, bool rail, AppearanceSettings settings)
    {
        Paint(graphics, screenBounds, false, true, settings, BaseColor);
        using (var brush = new SolidBrush(Color.FromArgb(rail ? 215 : 231, tint)))
            graphics.FillRectangle(brush, 0, 0, screenBounds.Width, screenBounds.Height);
    }

    private static void Clear(Dictionary<Rectangle, Bitmap> bitmaps)
    {
        foreach (var bitmap in bitmaps.Values) if (bitmap != null) bitmap.Dispose();
        bitmaps.Clear();
    }

    public void Dispose()
    {
        disposed = true;
        if (primaryTexture != null)
        {
            primaryTexture.ContinueWith(task => {
                if (task.IsFaulted) System.Diagnostics.Trace.WriteLine(task.Exception);
                else if (!task.IsCanceled && task.Result != null) task.Result.Dispose();
            }, TaskScheduler.Default);
            primaryTexture = null;
        }
        Clear(surfaces);
        Clear(originals);
    }

    internal static Bitmap BlurWallpaper(Image image, Rectangle display, Rectangle canvas, int mode, Color outside,
        int blur = AppearanceSettings.DefaultBlur)
    {
        blur = Math.Max(0, Math.Min(100, blur));
        float scale = Math.Min(1f / (1 + blur * 0.18f), 4096f / Math.Max(display.Width, display.Height));
        int width = Math.Max(1, (int)Math.Ceiling(display.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(display.Height * scale));
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            using (var paint = Graphics.FromImage(bitmap))
            {
                paint.Clear(outside);
                paint.InterpolationMode = InterpolationMode.HighQualityBilinear;
                if (image != null && mode == 1)
                {
                    using (var tile = new Bitmap(Math.Max(1, (int)(image.Width * scale)),
                        Math.Max(1, (int)(image.Height * scale))))
                    using (var tilePaint = Graphics.FromImage(tile))
                    {
                        tilePaint.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        tilePaint.DrawImage(image, 0, 0, tile.Width, tile.Height);
                        using (var brush = new TextureBrush(tile))
                            paint.FillRectangle(brush, 0, 0, width, height);
                    }
                }
                else if (image != null)
                {
                    var coverage = PhotoBounds(image.Size, canvas, mode);
                    var overlap = RectangleF.Intersect(coverage, display);
                    if (overlap.Width > 0 && overlap.Height > 0)
                    {
                        var dest = new RectangleF((overlap.X - display.X) * width / display.Width,
                            (overlap.Y - display.Y) * height / display.Height,
                            overlap.Width * width / display.Width, overlap.Height * height / display.Height);
                        var source = new RectangleF((overlap.X - coverage.X) * image.Width / coverage.Width,
                            (overlap.Y - coverage.Y) * image.Height / coverage.Height,
                            overlap.Width * image.Width / coverage.Width, overlap.Height * image.Height / coverage.Height);
                        using (var attributes = new ImageAttributes())
                        {
                            attributes.SetWrapMode(WrapMode.TileFlipXY);
                            paint.DrawImage(image, Rectangle.Round(dest), source.X, source.Y, source.Width,
                                source.Height, GraphicsUnit.Pixel, attributes);
                        }
                    }
                }
            }

            if (blur == 0) return bitmap;
            int radius = Math.Max(1, (int)Math.Round((blur * 0.3 + blur * blur * 0.006) * scale));
            var pixels = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite,
                PixelFormat.Format32bppArgb);
            try
            {
                var source = new int[width * height];
                Marshal.Copy(pixels.Scan0, source, 0, source.Length);
                var scratch = new int[source.Length];
                Average(source, scratch, width, height, radius, true);
                Average(scratch, source, width, height, radius, false);
                Marshal.Copy(source, 0, pixels.Scan0, source.Length);
            }
            finally { bitmap.UnlockBits(pixels); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static RectangleF PhotoBounds(Size image, Rectangle canvas, int mode)
    {
        if (mode == 2) return canvas;
        float x = (float)canvas.Width / image.Width, y = (float)canvas.Height / image.Height;
        float crop = mode == 0 ? 1 : mode == 3 ? Math.Min(x, y) : Math.Max(x, y);
        float width = image.Width * crop, height = image.Height * crop;
        return new RectangleF(canvas.X + (canvas.Width - width) / 2,
            canvas.Y + (canvas.Height - height) / 2, width, height);
    }

    private static void Average(int[] input, int[] output, int width, int height, int radius, bool horizontal)
    {
        int stride = horizontal ? 1 : width;
        int length = horizontal ? width : height;
        int lines = horizontal ? height : width;
        int samples = 2 * radius + 1;
        for (int line = 0; line < lines; line++)
        {
            int first = horizontal ? line * width : line;
            int red = 0, green = 0, blue = 0;
            for (int offset = -radius; offset <= radius; offset++)
            {
                int pixel = input[first + Math.Min(length - 1, Math.Max(0, offset)) * stride];
                red += (pixel >> 16) & 255; green += (pixel >> 8) & 255; blue += pixel & 255;
            }
            for (int x = 0; x < length; x++)
            {
                output[first + x * stride] = unchecked((int)0xff000000) |
                    (red / samples << 16) | (green / samples << 8) | (blue / samples);
                int remove = input[first + Math.Max(0, x - radius) * stride];
                int add = input[first + Math.Min(length - 1, x + radius + 1) * stride];
                red += ((add >> 16) & 255) - ((remove >> 16) & 255);
                green += ((add >> 8) & 255) - ((remove >> 8) & 255);
                blue += (add & 255) - (remove & 255);
            }
        }
    }
}

internal static class Wallpaper
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor,
            [MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, out IntPtr path);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, out IntPtr monitor);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Rect area);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(int position);
        [PreserveSig] int GetPosition(out int position);
    }

    public static Bitmap ReadTexture(Rectangle display, Rectangle span)
    {
        IDesktopWallpaper wallpaper = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"));
            wallpaper = (IDesktopWallpaper)Activator.CreateInstance(type);
            uint background;
            if (wallpaper.GetBackgroundColor(out background) < 0) background = 0x2b1e16;
            var color = Color.FromArgb((int)(background & 255), (int)((background >> 8) & 255), (int)((background >> 16) & 255));
            int mode;
            if (wallpaper.GetPosition(out mode) < 0) mode = 4;
            IntPtr photo;
            int result = wallpaper.GetWallpaper(FindMonitor(wallpaper, display), out photo);
            var filename = TakeString(photo);
            if (result != 0 || string.IsNullOrWhiteSpace(filename) || filename.StartsWith(@"\\"))
                return SolidTexture(color);
            using (var image = OpenImage(filename))
                return image == null ? SolidTexture(color) :
                    Glass.BlurWallpaper(image, display, mode == 5 ? span : display, mode, color, 0);
        }
        catch (ExternalException) { return null; }
        catch (System.IO.IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        finally { if (wallpaper != null) Marshal.ReleaseComObject(wallpaper); }
    }

    internal static Image OpenImage(string filename)
    {
        try { return Image.FromFile(filename); }
        // GDI+ reports some unsupported or corrupt image formats as OutOfMemoryException.
        catch (OutOfMemoryException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static Bitmap SolidTexture(Color color)
    {
        var bitmap = new Bitmap(1, 1);
        bitmap.SetPixel(0, 0, color);
        return bitmap;
    }

    private static string FindMonitor(IDesktopWallpaper wallpaper, Rectangle display)
    {
        uint count;
        if (wallpaper.GetMonitorDevicePathCount(out count) < 0) return null;
        for (uint i = 0; i < count; i++)
        {
            IntPtr path;
            int result = wallpaper.GetMonitorDevicePathAt(i, out path);
            var name = TakeString(path);
            Rect area;
            if (result == 0 && name != null && wallpaper.GetMonitorRECT(name, out area) == 0 && area.Bounds == display)
                return name;
        }
        return null;
    }

    private static string TakeString(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(pointer); }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }
}



