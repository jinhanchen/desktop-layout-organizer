using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class LayerSurface : IDisposable
{
    public const int LayeredStyle = 0x00080000;
    private const int GwlExStyle = -20;
    private readonly IntPtr dc, dib, prior;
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

    public LayerSurface(Size dimensions)
    {
        Dimensions = dimensions;
        var info = new BitmapInfo { Size = 40, Width = dimensions.Width, Height = -dimensions.Height,
            Planes = 1, Bits = 32 };
        dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        IntPtr pixels;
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

    public bool Present(IntPtr window, Action<Graphics> draw, Func<bool> canPresent = null)
    {
        if (bitmap == null) return false;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            draw(graphics);
            graphics.Flush();
        }
        if (canPresent != null && !canPresent()) return false;
        var size = Dimensions;
        var origin = Point.Empty;
        var blend = new Blend { ConstantAlpha = 255, AlphaFormat = 1 };
        return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2);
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

