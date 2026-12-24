using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

internal static class Platform
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice result, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    internal static int WindowDpi(IntPtr window, float fallback)
    {
        uint dpi, vertical;
        var monitor = MonitorFromWindow(window, 2); // MONITOR_DEFAULTTONEAREST
        return monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out dpi, out vertical) == 0 &&
            dpi >= 48 && dpi <= 768 ? (int)dpi : (int)Math.Round(fallback);
    }
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    public static void EnsureWindowShown(IntPtr window)
    {
        if (!IsWindowVisible(window)) ShowWindow(window, 5);
    }

    internal static void RestoreWithoutActivation(IntPtr window)
    {
        ShowWindow(window, 4); // SW_SHOWNOACTIVATE
    }
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string caption);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    public static Topology ReadTopology()
    {
        var displays = new List<Display>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr handle, IntPtr dc, IntPtr rect, IntPtr data)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(handle, ref info)) return true;
            var bounds = info.Bounds.ToRectangle();
            var work = info.Work.ToRectangle();
            if (bounds.Width <= 0 || bounds.Height <= 0 || work.Width <= 0 || work.Height <= 0) return true;

            var device = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
            string identity = info.Device;
            if (EnumDisplayDevices(info.Device, 0, ref device, 1) && !string.IsNullOrWhiteSpace(device.Id))
                identity = device.Id;
            uint dpi, dpiY;
            if (GetDpiForMonitor(handle, 0, out dpi, out dpiY) != 0 || dpi < 48 || dpi > 768) dpi = 96;
            displays.Add(new Display { Id = identity, Bounds = bounds, Work = work,
                Dpi = (int)dpi, Primary = (info.Flags & 1) != 0 });
            return true;
        }, IntPtr.Zero);
        foreach (var display in displays)
        {
            if (displays.FindAll(other => other.Id == display.Id).Count > 1)
            {
                string duplicate = display.Id;
                foreach (var copy in displays.FindAll(other => other.Id == duplicate))
                    copy.Id += "|" + copy.Bounds.X + "," + copy.Bounds.Y;
            }
        }
        return new Topology(displays);
    }

    public static IntPtr DesktopHost()
    {
        var shell = GetShellWindow();
        if (shell != IntPtr.Zero && FindWindowEx(shell, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            return shell;
        for (var worker = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "WorkerW", null);
            worker != IntPtr.Zero; worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null))
        {
            if (FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return worker;
        }
        return IntPtr.Zero;
    }

    internal static IntPtr DesktopViewWindow(IntPtr desktop)
    {
        return desktop == IntPtr.Zero ? IntPtr.Zero :
            FindWindowEx(desktop, IntPtr.Zero, "SHELLDLL_DefView", null);
    }

    public static IntPtr DesktopIconWindow(IntPtr desktop)
    {
        var view = DesktopViewWindow(desktop);
        return view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    }

    public static bool HasTencentGridSurface(IntPtr desktop)
    {
        var view = DesktopViewWindow(desktop);
        if (view == IntPtr.Zero) return false;
        for (var panel = FindWindowEx(view, IntPtr.Zero, "TXMiniSkin", null);
            panel != IntPtr.Zero; panel = FindWindowEx(view, panel, "TXMiniSkin", null))
            if (IsWindowVisible(panel)) return true;
        return false;
    }

    public static bool KeepAboveDesktop(IntPtr desktop, IList<IntPtr> windows)
    {
        const uint noMove = 2, noSize = 1, noActivate = 16, noOwnerOrder = 512;
        if (windows.Count == 0) return true;
        if (!IsOnScreen(desktop)) return false;
        var groups = new HashSet<IntPtr>(windows);
        var foreground = GetForegroundWindow();
        if (HasVisibleAppBelow(desktop, groups, foreground)) return false;
        IntPtr after;
        int alreadyPlaced;
        if (!ScanDesktopBand(desktop, groups, out after, out alreadyPlaced)) return false;
        if (alreadyPlaced == groups.Count) return true;
        after = DesktopInsertionPoint(desktop, after, groups);
        bool placed = true;
        foreach (var window in windows)
        {
            bool moved = SetWindowPos(window, after, 0, 0, 0, 0, noMove | noSize | noActivate | noOwnerOrder);
            if (moved) after = window;
            else placed = false;
        }
        if (!placed || DesktopHost() != desktop) return false;
        foreground = GetForegroundWindow();
        return IsOnScreen(desktop) && !HasVisibleAppBelow(desktop, groups, foreground) &&
            ScanDesktopBand(desktop, groups, out after, out alreadyPlaced) && alreadyPlaced == groups.Count;
    }

    private static IntPtr DesktopInsertionPoint(IntPtr desktop, IntPtr boundary, HashSet<IntPtr> groups)
    {
        const int extendedStyle = -20, topmost = 8;
        if (boundary != IntPtr.Zero && (GetWindowLong(boundary, extendedStyle) & topmost) == 0)
            return boundary;

        // Show Desktop can raise Explorer above HWND_TOP for ordinary windows.
        // A non-topmost sibling owned by the same shell gives a precise insertion
        // point between the desktop and any visible windows ahead of it.
        uint shellProcess;
        GetWindowThreadProcessId(desktop, out shellProcess);
        const uint previous = 3;
        var candidate = GetWindow(desktop, previous);
        for (int count = 0; candidate != IntPtr.Zero && candidate != boundary && count < 4096;
            count++, candidate = GetWindow(candidate, previous))
        {
            if (groups.Contains(candidate) || (GetWindowLong(candidate, extendedStyle) & topmost) != 0) continue;
            uint process;
            if (GetWindowThreadProcessId(candidate, out process) != 0 && process == shellProcess) return candidate;
        }
        return IntPtr.Zero;
    }

    private static bool ScanDesktopBand(IntPtr desktop, HashSet<IntPtr> groups,
        out IntPtr anchor, out int placed)
    {
        // Skip hidden or offscreen windows, including inactive shell hosts.
        // Visible tools above the desktop still belong in front of the grids.
        const uint previous = 3;
        anchor = desktop;
        placed = 0;
        for (int count = 0; count < 4096; count++)
        {
            anchor = GetWindow(anchor, previous);
            if (anchor == IntPtr.Zero) return true;
            if (groups.Contains(anchor))
            {
                if (++placed == groups.Count) return true;
            }
            else if (IsOnScreen(anchor)) return true;
        }
        return false;
    }

    // A replacement WorkerW may already contain DefView before Explorer has lowered
    // it behind applications. Inserting grids there would put them above those apps.
    private static bool HasVisibleAppBelow(IntPtr desktop, HashSet<IntPtr> groups, IntPtr foreground)
    {
        // Show Desktop and the background menu can raise the shell over windows
        // that still have WS_VISIBLE. They are behind the desktop, not a reason
        // to send the grids to HWND_BOTTOM. ScanDesktopBand still protects every
        // visible window above the desktop, including the menu and Run dialog.
        if (desktop == foreground || desktop == GetShellWindow()) return false;

        const uint next = 2; // GW_HWNDNEXT
        var window = GetWindow(desktop, next);
        if (window == IntPtr.Zero) return false;
        var name = new StringBuilder(80);
        for (int count = 0; window != IntPtr.Zero && count < 4096; count++, window = GetWindow(window, next))
        {
            if (groups.Contains(window) || !IsApplicationLayer(window, foreground)) continue;
            GetClassName(window, name, name.Capacity);
            switch (name.ToString())
            {
                case "WorkerW": case "Progman": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                    continue;
            }
            return true;
        }
        return window != IntPtr.Zero;
    }

    private static bool IsApplicationLayer(IntPtr window, IntPtr foreground)
    {
        if (!IsOnScreen(window)) return false;
        // Background helpers need not be tool windows or click-through overlays.
        const int extendedStyle = -20, noActivate = 0x08000000;
        return window == foreground || (GetWindowLong(window, extendedStyle) & noActivate) == 0;
    }

    private static bool IsOnScreen(IntPtr window)
    {
        if (!IsWindowVisible(window) || IsIconic(window)) return false;
        Rect rect;
        if (!GetWindowRect(window, out rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top ||
            MonitorFromWindow(window, 0) == IntPtr.Zero) return false;
        int cloaked;
        return DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    internal static bool KeepAtBottom(IList<IntPtr> windows)
    {
        if (windows.Count == 0) return true;
        const uint last = 1, previous = 3;
        var groups = new HashSet<IntPtr>(windows);
        var next = GetWindow(windows[0], last);
        while (groups.Remove(next)) next = GetWindow(next, previous);
        if (groups.Count == 0) return true;
        var bottom = new IntPtr(1); // HWND_BOTTOM
        const uint flags = 0x0001 | 0x0002 | 0x0010 | 0x0200; // no size, move, activation or owner reordering
        foreach (var window in windows)
            if (!SetWindowPos(window, bottom, 0, 0, 0, 0, flags)) return false;
        return true;
    }

}

internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out FileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetPidlFileInfo(IntPtr pidl, uint attributes, out FileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private const uint FileIcon = 0x100, SystemIndex = 0x4000, AddOverlays = 0x20, OverlayIndex = 0x40;
    private const uint SmallIcon = 0x1, Transparent = 0x1;
    private const int ExtraLarge = 2, Jumbo = 4, JumboPixels = 256;
    [ComImport, Guid("46eb5926-582e-4017-9fdf-e8998daa0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        void _VtblGap1_7(); // IImageList::Add through Remove
        [PreserveSig] int GetIcon(int index, uint style, out IntPtr icon);
        void _VtblGap2_20(); // GetImageInfo through GetItemFlags
        [PreserveSig] int GetOverlayImage(int slot, out int index);
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetImageList(int kind, ref Guid iid, out IntPtr list);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string file, int index, uint flags, out IntPtr large, IntPtr small, uint sizes);

    internal const string RecycleBinName = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo
    {
        public int Size;
        public long Bytes, Items;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string root, ref RecycleBinInfo info);

    internal static bool? RecycleBinHasItems()
    {
        var info = new RecycleBinInfo { Size = Marshal.SizeOf(typeof(RecycleBinInfo)) };
        return SHQueryRecycleBin(null, ref info) < 0 ? (bool?)null : info.Items != 0;
    }

    private static Bitmap ReadRecycleBinBitmap(string state, int pixels)
    {
        const string key = @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon";
        using (var user = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\" + key))
        using (var system = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(key))
        {
            var location = (user == null ? null : user.GetValue(state) as string) ??
                (system == null ? null : system.GetValue(state) as string);
            if (string.IsNullOrEmpty(location))
                location = System.IO.Path.Combine(Environment.SystemDirectory, "imageres.dll") + (state == "full" ? ",-54" : ",-55");
            int comma = location.LastIndexOf(',');
            int index = 0;
            if (comma >= 0 && int.TryParse(location.Substring(comma + 1), out index))
                location = location.Substring(0, comma);
            location = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
            if (!IsLocalResource(location)) return null;
            IntPtr icon;
            SHDefExtractIcon(location, index, 0, out icon, IntPtr.Zero, (uint)pixels);
            using (var bitmap = TakeBitmap(icon)) return bitmap == null ? null : ScaleBitmap(bitmap, pixels);
        }
    }

    internal static Bitmap ReadDesktopBitmap(string key, int pixels)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (key.StartsWith(RecycleBinName + "|", StringComparison.OrdinalIgnoreCase))
            return ReadRecycleBinBitmap(key.Substring(RecycleBinName.Length + 1), pixels) ?? ReadDesktopBitmap(RecycleBinName, pixels);
        if (!key.StartsWith("::", StringComparison.Ordinal) && System.IO.Path.IsPathRooted(key))
            return ReadBitmap(key, pixels);
        IntPtr pidl;
        uint attributes;
        if (SHParseDisplayName(key, IntPtr.Zero, out pidl, 0, out attributes) < 0 || pidl == IntPtr.Zero)
            return null;
        try { return ReadBitmap(null, pixels, pidl); }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    public static Bitmap ReadBitmap(string path, int pixels)
    {
        return ReadBitmap(path, pixels, IntPtr.Zero);
    }

    private static Bitmap ReadBitmap(string path, int pixels, IntPtr pidl)
    {
        if (pidl == IntPtr.Zero && string.IsNullOrEmpty(path)) return null;
        pixels = Math.Max(1, Math.Min(JumboPixels, pixels));
        FileInfo info;
        uint flags = FileIcon | SystemIndex | AddOverlays | OverlayIndex | (pixels <= 16 ? SmallIcon : 0);
        uint infoSize = (uint)Marshal.SizeOf(typeof(FileInfo));
        IntPtr result = pidl == IntPtr.Zero ? SHGetFileInfo(path, 0, out info, infoSize, flags) :
            SHGetPidlFileInfo(pidl, 0, out info, infoSize, flags | 0x0008); // SHGFI_PIDL
        Bitmap best = TakeBitmap(info.Icon);
        try
        {
            if (result != IntPtr.Zero)
            {
                int index = info.Index & 0x00ffffff;
                int overlay = (int)((uint)info.Index >> 24);
                uint style = Transparent | (uint)(overlay << 8);
                // Compact grids can land between the 32 and 48 px shell frames.
                // Try the original first so we need only one image-list read.
                bool preferOriginal = pixels > 32 && pixels != 48;
                if (!preferOriginal && (best == null || best.Width < pixels))
                    Replace(ref best, FromList(ExtraLarge, index, style));
                if (preferOriginal || best == null || best.Width < pixels)
                {
                    var jumbo = FromList(Jumbo, index, style);
                    try
                    {
                        if (jumbo != null && !IsPaddedJumbo(jumbo))
                        { Replace(ref best, jumbo); jumbo = null; }
                    }
                    finally { if (jumbo != null) jumbo.Dispose(); }
                }
                if (preferOriginal && (best == null || best.Width < pixels))
                    Replace(ref best, FromList(ExtraLarge, index, style));
                if (pidl == IntPtr.Zero && (best == null || best.Width < pixels || (pixels > 48 && best.Width < JumboPixels)))
                    Replace(ref best, FromResource(path, pixels, overlay));
            }
            if (best == null) return null;
            if (best.Width != pixels || best.Height != pixels) return ScaleBitmap(best, pixels);
            // At 100% the native 48px frame often has pixel-aligned artwork
            // that is sharper than a reduced jumbo. Keep its exact silhouette.
            if (pixels == 48) EnhanceIconDetail(best);
            var exact = best;
            best = null;
            return exact;
        }
        finally { if (best != null) best.Dispose(); }
    }

    internal static void EnhanceIconDetail(Bitmap image)
    {
        var format = image.PixelFormat;
        if (format != System.Drawing.Imaging.PixelFormat.Format32bppArgb &&
            format != System.Drawing.Imaging.PixelFormat.Format32bppPArgb) return;
        int width = image.Width, height = image.Height;
        var bits = image.LockBits(new Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadWrite, format);
        try
        {
            var source = new int[width * height];
            for (int y = 0; y < height; y++)
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), source, y * width, width);
            var row = new int[width];
            for (int y = 1; y < height - 1; y++)
            {
                Array.Copy(source, y * width, row, 0, width);
                for (int x = 1; x < width - 1; x++)
                {
                    int i = y * width + x;
                    int c = source[i], l = source[i - 1], r = source[i + 1];
                    int u = source[i - width], d = source[i + width];
                    // Never sharpen across transparency or introduce bright/dark halos.
                    if (((c & l & r & u & d) >> 24) != -1 || (c == l && c == r && c == u && c == d)) continue;
                    for (int shift = 0; shift < 24; shift += 8)
                    {
                        int v = (c >> shift) & 255, a = (l >> shift) & 255, b = (r >> shift) & 255;
                        int above = (u >> shift) & 255, below = (d >> shift) & 255;
                        int delta = (4 * v - a - b - above - below) / 8;
                        if (delta == 0) continue;
                        int low = Math.Min(Math.Min(a, b), Math.Min(above, below));
                        int high = Math.Max(Math.Max(a, b), Math.Max(above, below));
                        int change = delta > 0 ? Math.Min(14, Math.Min(delta, Math.Max(0, high - v))) :
                            Math.Max(-14, Math.Max(delta, Math.Min(0, low - v)));
                        row[x] += change << shift;
                    }
                }
                Marshal.Copy(row, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), width);
            }
        }
        finally { image.UnlockBits(bits); }
    }

    private static void Replace(ref Bitmap previous, Bitmap next)
    {
        if (next == null) return;
        if (previous != null) previous.Dispose();
        previous = next;
    }

    private static Bitmap FromList(int kind, int index, uint style, bool overlayOnly = false)
    {
        var iid = typeof(IImageList).GUID;
        IntPtr pointer;
        if (SHGetImageList(kind, ref iid, out pointer) < 0 || pointer == IntPtr.Zero) return null;
        object instance = null;
        try
        {
            // Windows shares each system image list. An independent COM wrapper keeps
            // one icon worker from releasing the wrapper another worker is still using.
            instance = Marshal.GetUniqueObjectForIUnknown(pointer);
            var list = (IImageList)instance;
            if (overlayOnly && list.GetOverlayImage(index, out index) < 0) return null;
            IntPtr icon;
            list.GetIcon(index, style, out icon);
            return TakeBitmap(icon);
        }
        catch (InvalidCastException) { return null; }
        catch (COMException) { return null; }
        finally
        {
            if (instance != null) Marshal.ReleaseComObject(instance);
            Marshal.Release(pointer);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int chars, IntPtr data, uint flags);
        void _VtblGap1_12(); // GetIDList through SetShowCmd
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int chars, out int index);
    }

    private static string ResourcePath(string path, out int index)
    {
        index = 0;
        if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) return path;
        FileInfo info;
        const uint iconLocation = 0x1000;
        if (SHGetFileInfo(path, 0, out info, (uint)Marshal.SizeOf(typeof(FileInfo)), iconLocation) != IntPtr.Zero &&
            IsLocalResource(info.Name)) { index = info.Index; return info.Name; }
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return path;
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        IShellLinkW link = null;
        try
        {
            link = (IShellLinkW)new ShellLink();
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
            var file = new StringBuilder(32768);
            if (link.GetIconLocation(file, file.Capacity, out index) >= 0 && file.Length != 0) return file.ToString();
            file.Length = 0;
            index = 0;
            const uint rawPath = 4; // Read the stored target without resolving or launching it.
            if (link.GetPath(file, file.Capacity, IntPtr.Zero, rawPath) < 0) return null;
            string target = file.ToString();
            return target.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;
        }
        catch (COMException) { return null; }
        catch (System.IO.IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        finally { if (link != null) Marshal.ReleaseComObject(link); }
    }

    private static bool IsLocalResource(string path)
    {
        return !string.IsNullOrEmpty(path) && path.Length >= 3 && path[1] == ':' &&
            (path[2] == '\\' || path[2] == '/');
    }

    private static Bitmap FromResource(string path, int pixels, int overlay)
    {
        int index;
        string file = ResourcePath(path, out index);
        if (!IsLocalResource(file)) return null;
        // A 128-frame icon without a 256 frame can appear as 48 in the Windows image list.
        // Ask the resource extractor for its largest rendition before the final reduction.
        IntPtr handle;
        SHDefExtractIcon(file, index, 0, out handle, IntPtr.Zero, JumboPixels);
        using (var artwork = TakeBitmap(handle))
        {
            if (artwork == null) return null;
            if (overlay == 0) return ScaleBitmap(artwork, pixels);
            using (var shellOverlay = FromList(Jumbo, overlay, Transparent, true))
            {
                if (shellOverlay == null) return null;
                using (var graphics = Graphics.FromImage(artwork))
                    graphics.DrawImage(shellOverlay, new Rectangle(Point.Empty, artwork.Size));
                return ScaleBitmap(artwork, pixels);
            }
        }
    }

    private static Bitmap TakeBitmap(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        try { using (var icon = Icon.FromHandle(handle)) return icon.ToBitmap(); }
        finally { DestroyIcon(handle); }
    }

    internal static bool IsPaddedJumbo(Bitmap jumbo)
    {
        // Shell can paste a DPI-scaled entry (e.g. 72px at 150%), arrow included,
        // into a 256px canvas. Check for empty right and bottom halves, independent
        // of the size returned by SHGetFileInfo or the monitor drawing the icon.
        if (jumbo.Width != JumboPixels || jumbo.Height != JumboPixels) return false;
        var area = new Rectangle(Point.Empty, jumbo.Size);
        var bits = jumbo.LockBits(area, System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[jumbo.Width];
            for (int y = 0; y < jumbo.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                for (int x = y < JumboPixels / 2 ? JumboPixels / 2 : 0; x < row.Length; x++)
                    if ((row[x] & unchecked((int)0xff000000)) != 0) return false;
            }
            return true;
        }
        finally { jumbo.UnlockBits(bits); }
    }

    internal static Bitmap ScaleBitmap(Bitmap source, int side)
    {
        var output = new Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(output))
            using (var edges = new System.Drawing.Imaging.ImageAttributes())
            {
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                double ratio = (double)side / Math.Max(source.Width, source.Height);
                int width = Math.Max(1, (int)Math.Round(source.Width * ratio));
                int height = Math.Max(1, (int)Math.Round(source.Height * ratio));
                var dest = new Rectangle((side - width) / 2, (side - height) / 2, width, height);
                graphics.DrawImage(source, dest, 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
            }
            return output;
        }
        catch { output.Dispose(); throw; }
    }

}
