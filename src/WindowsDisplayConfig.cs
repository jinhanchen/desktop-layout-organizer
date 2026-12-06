using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

internal interface IWindowsDisplays
{
    List<SavedScreen> Read();
    void Validate(List<SavedScreen> desired);
    void Apply(List<SavedScreen> desired);
}

internal sealed class WindowsDisplayConfig : IWindowsDisplays
{
    internal const uint Supplied = 0x20, ValidateOnly = 0x40, ApplyNow = 0x80, Persist = 0x200;
    private const uint Active = 1, VirtualPath = 8;
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    private readonly IDriver driver;

    internal WindowsDisplayConfig() : this(new NativeDriver()) { }
    internal WindowsDisplayConfig(IDriver driver) { this.driver = driver; }

    public List<SavedScreen> Read() { return ReadScreens(driver.Query()); }
    public void Validate(List<SavedScreen> desired) { Configure(desired, false); }
    public void Apply(List<SavedScreen> desired) { Configure(desired, true); }

    private void Configure(List<SavedScreen> desired, bool apply)
    {
        // Never cache a driver LUID, target number or mode index across an unplug/restart.
        var state = driver.Query();
        var current = ReadScreens(state);
        if (desired == null || desired.Count != current.Count ||
            desired.Any(s => s == null || string.IsNullOrWhiteSpace(s.Id)) ||
            desired.Select(s => s.Id).Distinct(IdComparer).Count() != current.Count ||
            !new HashSet<string>(current.Select(s => s.Id), IdComparer).SetEquals(desired.Select(s => s.Id)))
            throw new InvalidOperationException("当前启用的显示器与保存布局不一致，请检查缺少或多出的屏幕。");
        if (desired.Count(s => s.Primary) != 1 || desired.Any(s => s.Primary != (s.X == 0 && s.Y == 0)))
            throw new InvalidOperationException("布局必须指定一块位于坐标原点的主屏。");
        var bounds = new List<Rectangle>();
        foreach (var screen in desired)
        {
            if (screen.Width <= 0 || screen.Height <= 0 || (long)screen.X + screen.Width > int.MaxValue ||
                (long)screen.Y + screen.Height > int.MaxValue || screen.Rotation < 0 || screen.Rotation > 270 || screen.Rotation % 90 != 0)
                throw new InvalidOperationException("布局中的分辨率、坐标或旋转角度无效。");
            var rectangle = new Rectangle(screen.X, screen.Y, screen.Width, screen.Height);
            if (bounds.Any(item => item.IntersectsWith(rectangle)))
                throw new InvalidOperationException("保存的扩展桌面有重叠的显示器，无法准确恢复。");
            bounds.Add(rectangle);
        }
        // GDI may silently move disconnected surfaces to make a contiguous desktop.
        // Accept only arrangements reachable through touching edges; a corner alone is ambiguous to GDI.
        var connected = new HashSet<Rectangle> { bounds[0] };
        int previous;
        do
        {
            previous = connected.Count;
            foreach (var screen in bounds)
                if (!connected.Contains(screen) && connected.Any(other =>
                    ((other.Right == screen.Left || screen.Right == other.Left) &&
                        Math.Min(other.Bottom, screen.Bottom) > Math.Max(other.Top, screen.Top)) ||
                    ((other.Bottom == screen.Top || screen.Bottom == other.Top) &&
                        Math.Min(other.Right, screen.Right) > Math.Max(other.Left, screen.Left))))
                    connected.Add(screen);
        } while (connected.Count != previous);
        if (connected.Count != bounds.Count) throw new InvalidOperationException("保存的屏幕之间存在空隙，Windows 无法保持这些位置。");
        var targets = desired.ToDictionary(screen => screen.Id, IdComparer);
        uint flags = Supplied | state.Awareness;
        bool quarterTurn = current.Any(s => (s.Rotation % 180) != (targets[s.Id].Rotation % 180));
        State proposed;
        int status;
        try
        {
            proposed = Prepare(state, current, targets, false);
            status = driver.Set(proposed, flags | ValidateOnly);
        }
        catch (SignalChangeException)
        {
            if (!quarterTurn) throw;
            proposed = null;
            status = 1610;
        }
        if ((status == 31 || status == 87 || status == 1610) && quarterTurn)
        {
            // Some drivers accept a quarter turn only when the CCD source surface is supplied in
            // the panel's previous scan orientation. Independently test the exact rotated desktop mode
            // using GDI before validating this second complete path set. No SDC_ALLOW_CHANGES.
            for (int i = 0; i < current.Count; i++)
                if ((current[i].Rotation % 180) != (targets[current[i].Id].Rotation % 180))
                    driver.TestDesktopMode(state, i, targets[current[i].Id]);
            proposed = Prepare(state, current, targets, true);
            status = driver.Set(proposed, flags | ValidateOnly);
        }
        Check(status, "Windows 无法使用这组屏幕模式");
        if (apply)
        {
            // SetDisplayConfig enables precisely the supplied paths. A monitor connected while the
            // driver was validating must never disappear merely because it was absent from our array.
            var latest = driver.Query();
            if (latest.Awareness != state.Awareness || !latest.Ids.SequenceEqual(state.Ids, IdComparer) ||
                !latest.Paths.SequenceEqual(state.Paths) || !latest.Modes.SequenceEqual(state.Modes))
                throw new InvalidOperationException("验证期间显示连接或模式发生变化，请重新恢复布局。");
            Check(driver.Set(proposed, flags | ApplyNow | Persist), "Windows 未能应用屏幕配置");
        }
    }

    private static State Prepare(State original, List<SavedScreen> current, Dictionary<string, SavedScreen> targets,
        bool previousOrientation)
    {
        var state = new State { Paths = (Path[])original.Paths.Clone(), Modes = (Mode[])original.Modes.Clone(),
            Awareness = original.Awareness, Displays = original.Displays, Names = original.Names, Ids = original.Ids };
        for (int i = 0; i < state.Paths.Length; i++)
            PreparePath(state, i, current[i], targets[current[i].Id], previousOrientation);
        return state;
    }

    private static void PreparePath(State state, int index, SavedScreen old, SavedScreen desired, bool previousOrientation)
    {
        var path = state.Paths[index];
        bool virt = (path.Flags & VirtualPath) != 0;
        int sourceIndex = SourceIndex(path);
        var source = state.Modes[sourceIndex];
        int oldWidth = source.Width, oldHeight = source.Height;
        bool swap = oldWidth != old.Width;
        if (previousOrientation && old.Rotation % 180 != desired.Rotation % 180) swap = !swap;
        source.X = desired.X;
        source.Y = desired.Y;
        source.Width = swap ? desired.Height : desired.Width;
        source.Height = swap ? desired.Width : desired.Height;
        state.Modes[sourceIndex] = source;
        path.Target.Rotation = (uint)(1 + desired.Rotation / 90);

        bool resize = oldWidth != source.Width || oldHeight != source.Height;
        if (virt && resize)
        {
            // Let CCD construct the desktop image from the exact supplied source for a resized extended screen.
            // Cropped/virtual-desktop projections cannot be represented by this snapshot.
            int desk = (int)(path.Target.ModeIndex & 0xffff);
            if (desk != 0xffff)
            {
                if (desk >= state.Modes.Length) throw new InvalidOperationException("显示驱动报告了无效的桌面图像模式。");
                var image = state.Modes[desk];
                if (image.Type != 3 || image.Width != oldWidth || image.Height != oldHeight ||
                    image.RegionLeft != 0 || image.RegionTop != 0 || image.ClipLeft != 0 || image.ClipTop != 0 ||
                    image.RegionRight != oldWidth || image.RegionBottom != oldHeight ||
                    image.ClipRight != oldWidth || image.ClipBottom != oldHeight)
                    throw new SignalChangeException("当前屏幕使用了裁剪或投影显示模式，无法准确恢复其分辨率。");
                path.Target.ModeIndex |= 0xffff;
            }
        }
        if (resize)
        {
            // Changing the source resolution can require a different target timing. Preserve the path's
            // refresh rate and scan order, leaving only the new signal timing for the driver to select.
            if (path.Target.RefreshNumerator == 0 || path.Target.RefreshDenominator == 0)
                throw new SignalChangeException("驱动未报告当前刷新率，无法保持该屏幕的刷新率。");
            if ((path.Flags & 0x10) != 0) // DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE: virtual and physical rates can differ.
                throw new SignalChangeException("此屏幕已启用动态刷新率，无法在更换扫描模式时保证物理刷新率。");
            path.Target.ModeIndex = virt ? path.Target.ModeIndex | 0xffff0000 : uint.MaxValue;
        }
        state.Paths[index] = path;
    }

    private static List<SavedScreen> ReadScreens(State state)
    {
        var result = new List<SavedScreen>();
        var ids = new HashSet<string>(IdComparer);
        var sources = new HashSet<Tuple<uint, int, uint>>();
        if (state.Paths.Length == 0 || state.Paths.Length != state.Displays.Length)
            throw new InvalidOperationException("当前不属于可唯一识别的独立屏幕配置，可能正在镜像或切换显示器。");
        for (int i = 0; i < state.Paths.Length; i++)
        {
            var path = state.Paths[i];
            int index = SourceIndex(path);
            if ((path.Flags & Active) == 0 || path.Target.Available == 0 || path.Target.Rotation < 1 || path.Target.Rotation > 4 ||
                index < 0 || index >= state.Modes.Length || state.Modes[index].Type != 1 ||
                !state.Modes[index].Adapter.Equals(path.Source.Adapter) || state.Modes[index].Id != path.Source.Id ||
                !sources.Add(Tuple.Create(path.Source.Adapter.Low, path.Source.Adapter.High, path.Source.Id)) ||
                string.IsNullOrWhiteSpace(state.Ids[i]) || !ids.Add(state.Ids[i]))
                throw new InvalidOperationException("无法唯一识别活动显示路径。请使用独立屏幕或扩展桌面后重试。");
            var mode = state.Modes[index];
            var matches = state.Displays.Where(display => IdComparer.Equals(display.Id, state.Ids[i])).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException("无法匹配屏幕与 Windows 桌面的设备标识。");
            var gdi = matches[0];
            var bounds = gdi.Bounds;
            bool dimensionsMatch = mode.Width == bounds.Width && mode.Height == bounds.Height;
            bool sideways = path.Target.Rotation == 2 || path.Target.Rotation == 4;
            if (mode.X != bounds.X || mode.Y != bounds.Y || gdi.Primary != (mode.X == 0 && mode.Y == 0) ||
                !(dimensionsMatch || (sideways && mode.Width == bounds.Height && mode.Height == bounds.Width)))
                throw new InvalidOperationException("Windows 报告的屏幕标识或坐标不一致，请等待显示配置稳定后重试。");
            result.Add(new SavedScreen { Id = gdi.Id, Name = state.Names[i], X = mode.X, Y = mode.Y,
                Width = bounds.Width, Height = bounds.Height, Rotation = ((int)path.Target.Rotation - 1) * 90,
                Primary = gdi.Primary, Dpi = gdi.Dpi, WorkX = gdi.Work.X, WorkY = gdi.Work.Y,
                WorkWidth = gdi.Work.Width, WorkHeight = gdi.Work.Height });
        }
        if (result.Count(s => s.Primary) != 1)
            throw new InvalidOperationException("无法确定当前主屏。");
        return result;
    }

    private static int SourceIndex(Path path)
    {
        return unchecked((int)((path.Flags & VirtualPath) != 0 ? path.Source.ModeIndex >> 16 : path.Source.ModeIndex));
    }

    private static void Check(int code, string operation)
    {
        if (code == 0) return;
        string detail = code == 1610 ? "显示驱动不支持这组模式" : new Win32Exception(code).Message;
        throw new InvalidOperationException(operation + "（" + code + "，" + detail + "）。");
    }

    private sealed class SignalChangeException : InvalidOperationException
    {
        internal SignalChangeException(string message) : base(message) { }
    }

    internal interface IDriver
    {
        State Query();
        void TestDesktopMode(State state, int index, SavedScreen desired);
        int Set(State state, uint flags);
    }

    internal sealed class State
    {
        public Path[] Paths;
        public Mode[] Modes;
        public string[] Ids, Names;
        public Display[] Displays;
        public uint Awareness;
    }

    // Win32 LUID has 4-byte alignment. Using a C# long here would misalign the path and device-info structures.
    [StructLayout(LayoutKind.Sequential)] internal struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] internal struct Source
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Status;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Target
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, Scan, Available, Status;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Path { public Source Source; public Target Target; public uint Flags; }
    // DISPLAYCONFIG_MODE_INFO contains a 48-byte union. The remainder of target signal timing is passed through verbatim.
    [StructLayout(LayoutKind.Explicit, Size = 64)] internal struct Mode
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public Luid Adapter;
        [FieldOffset(16)] public int Width;
        [FieldOffset(20)] public int Height;
        [FieldOffset(24)] public uint PixelFormat;
        [FieldOffset(28)] public int X;
        [FieldOffset(32)] public int Y;
        [FieldOffset(24)] public int RegionLeft;
        [FieldOffset(28)] public int RegionTop;
        [FieldOffset(32)] public int RegionRight;
        [FieldOffset(36)] public int RegionBottom;
        [FieldOffset(40)] public int ClipLeft;
        [FieldOffset(44)] public int ClipTop;
        [FieldOffset(48)] public int ClipRight;
        [FieldOffset(52)] public int ClipBottom;
        [FieldOffset(56)] public uint VideoStandard;
        [FieldOffset(60)] public uint ScanLineOrdering;
    }

    private sealed class NativeDriver : IDriver
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceName
        {
            public uint Type, Size;
            public Luid Adapter;
            public uint Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
        }
        // DEVMODEW; untouched fields are copied from the live GDI display mode.
        [StructLayout(LayoutKind.Explicit, Size = 220)]
        private struct DevMode
        {
            [FieldOffset(68)] public ushort Size;
            [FieldOffset(72)] public uint Fields;
            [FieldOffset(76)] public int X;
            [FieldOffset(80)] public int Y;
            [FieldOffset(84)] public uint Rotation;
            [FieldOffset(172)] public int Width;
            [FieldOffset(176)] public int Height;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TargetName
        {
            public uint Type, Size;
            public Luid Adapter;
            public uint Id, Flags, Technology;
            public ushort Manufacturer, Product;
            public uint Connector;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
        }
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount,
            [Out] Path[] paths, ref uint modeCount, [Out] Mode[] modes, IntPtr topology);
        [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName target);
        [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName source);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsEx(string name,
            int modeNumber, ref DevMode mode, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string name,
            ref DevMode mode, IntPtr window, uint flags, IntPtr param);
        [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint pathCount, [In] Path[] paths,
            uint modeCount, [In] Mode[] modes, uint flags);

        public State Query()
        {
            // QDC_ONLY_ACTIVE_PATHS, INCLUDE_HMD (to avoid dropping one), VIRTUAL_MODE_AWARE and virtual refresh on Win11.
            foreach (uint flags in new uint[] { 0x72, 0x32, 0x12, 2 })
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    uint pathCount, modeCount;
                    int status = GetDisplayConfigBufferSizes(flags, out pathCount, out modeCount);
                    if (status == 87 && flags != 2) break;
                    Check(status, "无法读取屏幕路径数量");
                    var paths = new Path[pathCount];
                    var modes = new Mode[modeCount];
                    status = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                    if (status == 122)
                    {
                        if (attempt == 4) throw new InvalidOperationException("显示连接正在变化，请稍后重试。");
                        continue;
                    }
                    if (status == 87 && flags != 2) break;
                    Check(status, "无法读取当前显示配置");
                    Array.Resize(ref paths, (int)pathCount);
                    Array.Resize(ref modes, (int)modeCount);
                    var state = new State { Paths = paths, Modes = modes, Ids = new string[pathCount],
                        Names = new string[pathCount], Displays = Platform.ReadTopology().Displays,
                        Awareness = ((flags & 0x10) != 0 ? 0x8000u : 0u) | ((flags & 0x40) != 0 ? 0x20000u : 0u) };
                    for (int i = 0; i < paths.Length; i++)
                    {
                        var name = new TargetName { Type = 2, Size = (uint)Marshal.SizeOf(typeof(TargetName)),
                            Adapter = paths[i].Target.Adapter, Id = paths[i].Target.Id };
                        Check(DisplayConfigGetDeviceInfo(ref name), "无法读取显示器的设备标识");
                        state.Ids[i] = name.DevicePath;
                        state.Names[i] = string.IsNullOrWhiteSpace(name.FriendlyName) ? "显示器 " + (i + 1) : name.FriendlyName;
                    }
                    return state;
                }
            }
            throw new InvalidOperationException("显示器正在连接或切换，请稍后重试。");
        }

        public int Set(State state, uint flags)
        {
            return SetDisplayConfig((uint)state.Paths.Length, state.Paths, (uint)state.Modes.Length, state.Modes, flags);
        }

        public void TestDesktopMode(State state, int index, SavedScreen desired)
        {
            var source = state.Paths[index].Source;
            var device = new SourceName { Type = 1, Size = (uint)Marshal.SizeOf(typeof(SourceName)),
                Adapter = source.Adapter, Id = source.Id };
            Check(DisplayConfigGetDeviceInfo(ref device), "无法确定显示器对应的 GDI 设备");
            var mode = new DevMode { Size = (ushort)Marshal.SizeOf(typeof(DevMode)) };
            if (!EnumDisplaySettingsEx(device.GdiName, -1, ref mode, 0))
                throw new InvalidOperationException("无法读取显示器当前的 GDI 模式。");
            mode.Fields = 0x20 | 0x80 | 0x40000 | 0x80000 | 0x100000 | 0x400000; // position, orientation, bpp, W/H, Hz
            mode.X = desired.X; mode.Y = desired.Y;
            mode.Width = desired.Width; mode.Height = desired.Height;
            mode.Rotation = (uint)(desired.Rotation / 90);
            int result = ChangeDisplaySettingsEx(device.GdiName, ref mode, IntPtr.Zero, 2, IntPtr.Zero); // CDS_TEST only
            if (result != 0) throw new InvalidOperationException("Windows 无法验证所选屏幕的旋转方向与分辨率（GDI " + result + "）。");
        }
    }
}
