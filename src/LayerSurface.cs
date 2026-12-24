using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class LayerSurface : IDisposable
{
    public const int LayeredStyle = 0x00080000;
    private const int GwlExStyle = -20;
    private readonly IntPtr dc, dib, prior, pixels;
    private readonly Bitmap bitmap;
    private bool disposed;
    public Size Dimensions { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend
    {
        public byte Operation, Flags, ConstantAlpha, AlphaFormat;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr source);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo bitmap, uint usage,
        out IntPtr pixels, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr dest, IntPtr position, ref Size size,
        IntPtr source, ref Point origin, uint colorKey, ref Blend blend, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);

    internal static void MakeEditorOpaque(IntPtr editor)
    {
        // GDI on the glass desktop can leave alpha at zero even for solid text
        // and selection fills. Redirect only the temporary EDIT child, keeping
        // native theme colors, caret, selection and IME rendering.
        if (editor == IntPtr.Zero || (GetWindowLong(editor, GwlExStyle) & LayeredStyle) != 0) return;
        if (Enable(editor) && !SetLayeredWindowAttributes(editor, 0, 255, 2)) // LWA_ALPHA
            Disable(editor);
    }

    public LayerSurface(Size dimensions)
    {
        Dimensions = dimensions;
        var info = new BitmapInfo { Size = 40, Width = dimensions.Width, Height = -dimensions.Height,
            Planes = 1, Bits = 32 };
        dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        dib = CreateDIBSection(dc, ref info, 0, out pixels, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) return;
        prior = SelectObject(dc, dib);
        if (prior == IntPtr.Zero || prior == new IntPtr(-1)) return;
        try
        {
            bitmap = new Bitmap(dimensions.Width, dimensions.Height, 4 * dimensions.Width,
                PixelFormat.Format32bppPArgb, pixels);
        }
        catch (ArgumentException) { Dispose(); }
        catch (OutOfMemoryException) { Dispose(); }
        catch (ExternalException) { Dispose(); }
    }

    public bool Present(IntPtr window, Action<Graphics> draw, Func<bool> canPresent = null, int cornerRadius = 0)
    {
        if (bitmap == null) return false;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            draw(graphics);
            graphics.Flush();
        }
        if (canPresent != null && !canPresent()) return false;
        if (cornerRadius > 0) RoundCorners(cornerRadius);
        var size = Dimensions;
        var origin = Point.Empty;
        var blend = new Blend { ConstantAlpha = 255, AlphaFormat = 1 };
        return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2);
    }

    // Apply one coverage mask to the finished frame. A GDI+ clip has hard edges
    // and a second, inset antialiased stroke leaves two concentric contours.
    private void RoundCorners(int radius)
    {
        int width = Dimensions.Width, height = Dimensions.Height;
        radius = Math.Min(radius, Math.Min(width, height) / 2);
        for (int y = 0; y < radius; y++)
        {
            double dy = radius - y - .5;
            for (int x = 0; x < radius; x++)
            {
                double dx = radius - x - .5;
                double coverage = radius + .5 - Math.Sqrt(dx * dx + dy * dy);
                if (coverage >= 1) break;
                int weight = (int)(Math.Max(0, coverage) * 256);
                int top = y * width, bottom = (height - 1 - y) * width;
                MaskPixel(top + x, weight);
                MaskPixel(top + width - 1 - x, weight);
                MaskPixel(bottom + x, weight);
                MaskPixel(bottom + width - 1 - x, weight);
            }
        }
    }

    private void MaskPixel(int index, int weight)
    {
        int offset = index * 4;
        if (weight == 0) { Marshal.WriteInt32(pixels, offset, 0); return; }
        // PArgb requires the same coverage for alpha and all three color channels.
        for (int i = offset; i < offset + 4; i++)
            Marshal.WriteByte(pixels, i, (byte)((Marshal.ReadByte(pixels, i) * weight + 128) >> 8));
    }

    public static bool Enable(IntPtr window)
    {
        int style = GetWindowLong(window, GwlExStyle);
        if ((style & LayeredStyle) != 0) return true;
        SetWindowLong(window, GwlExStyle, style | LayeredStyle);
        return (GetWindowLong(window, GwlExStyle) & LayeredStyle) != 0;
    }

    public static void Disable(IntPtr window)
    {
        SetWindowLong(window, GwlExStyle, GetWindowLong(window, GwlExStyle) & ~LayeredStyle);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (bitmap != null) bitmap.Dispose();
        if (prior != IntPtr.Zero && prior != new IntPtr(-1)) SelectObject(dc, prior);
        if (dib != IntPtr.Zero) DeleteObject(dib);
        if (dc != IntPtr.Zero) DeleteDC(dc);
    }
}

