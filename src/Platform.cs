using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string caption);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    private static readonly int CurrentProcess = Process.GetCurrentProcess().Id;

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

    private static IntPtr DesktopViewWindow(IntPtr desktop)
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
        const uint previous = 3;
        const int exStyle = -20, topmost = 8;
        const uint noMove = 2, noSize = 1, noActivate = 16, noOwnerOrder = 512;
        if (windows.Count == 0) return true;
        if (!IsWindowVisible(desktop)) return false;
        var groups = new HashSet<IntPtr>(windows);
        if (HasVisibleAppBelow(desktop, groups)) return false;
        var after = GetWindow(desktop, previous);
        int alreadyPlaced = 0;
        while (alreadyPlaced < windows.Count && groups.Contains(after))
        {
            alreadyPlaced++;
            after = GetWindow(after, previous);
        }
        if (alreadyPlaced == windows.Count) return true;
        if (after != IntPtr.Zero && (GetWindowLong(after, exStyle) & topmost) != 0)
            after = IntPtr.Zero; // HWND_TOP in this case is the top of the non-topmost band.
        bool placed = true;
        foreach (var window in windows)
        {
            bool moved = SetWindowPos(window, after, 0, 0, 0, 0, noMove | noSize | noActivate | noOwnerOrder);
            if (moved) after = window;
            else placed = false;
        }
        if (!placed || DesktopHost() != desktop) return false;
        after = desktop;
        for (int index = 0; index < windows.Count; index++)
        {
            after = GetWindow(after, previous);
            if (!groups.Remove(after)) return false;
        }
        return true;
    }

    // A replacement WorkerW may already contain DefView before Explorer has lowered
    // it behind applications. Inserting grids there would put them above those apps.
    private static bool HasVisibleAppBelow(IntPtr desktop, HashSet<IntPtr> groups)
    {
        const uint next = 2; // GW_HWNDNEXT
        var window = GetWindow(desktop, next);
        if (window == IntPtr.Zero) return false;
        var name = new StringBuilder(80);
        for (int count = 0; window != IntPtr.Zero && count < 4096; count++, window = GetWindow(window, next))
        {
            if (groups.Contains(window) || !IsWindowVisible(window) || IsIconic(window)) continue;
            Rect rect;
            if (!GetWindowRect(window, out rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top ||
                MonitorFromWindow(window, 0) == IntPtr.Zero) continue;
            GetClassName(window, name, name.Capacity);
            switch (name.ToString())
            {
                case "WorkerW": case "Progman": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                    continue;
            }
            int cloaked;
            if (DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            return true;
        }
        return window != IntPtr.Zero;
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

    public static bool DesktopOrOrganizerIsForeground()
    {
        IntPtr foreground = GetForegroundWindow();
        IntPtr desktop = GetShellWindow();
        if (foreground == IntPtr.Zero || foreground == desktop) return true;
        uint process;
        uint thread = GetWindowThreadProcessId(foreground, out process);
        if (process == CurrentProcess) return true;
        var name = new StringBuilder(80);
        GetClassName(foreground, name, name.Capacity);
        var windowClass = name.ToString();
        if (windowClass == "Progman" || windowClass == "WorkerW" || windowClass == "SHELLDLL_DefView")
            return true;
        // The modern desktop context menu is an ownerless XAML popup on the desktop UI thread.
        if (windowClass != "XamlExplorerHostIslandWindow_WASDK" && windowClass != "#32768") return false;
        if (desktop == IntPtr.Zero || thread == 0) return false;
        uint desktopProcess;
        uint desktopThread = GetWindowThreadProcessId(desktop, out desktopProcess);
        return thread == desktopThread && process == desktopProcess;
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
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    public static Icon Read(string path)
    {
        FileInfo info;
        SHGetFileInfo(path, 0, out info, (uint)Marshal.SizeOf(typeof(FileInfo)), 0x100);
        if (info.Icon == IntPtr.Zero) return null;
        try { return (Icon)Icon.FromHandle(info.Icon).Clone(); }
        finally { DestroyIcon(info.Icon); }
    }
}
