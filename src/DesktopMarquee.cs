using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class DesktopMarquee : IDisposable
{
    internal sealed class Target
    {
        public DesktopView.DesktopItem Item;
        public Rectangle Bounds;
    }

    internal sealed class Snapshot
    {
        public IntPtr Window;
        public Rectangle Desktop;
        public Target[] Targets;
        public Rectangle[] IconBounds;
        public int TotalItems;
    }

    private delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
    private readonly Hook callback;
    private readonly DesktopIconFilter filter;
    private readonly Timer timer;
    private Outline outline;
    private IntPtr handle;
    private Snapshot current;
    private Point beginning, endpoint;
    private bool held, released, moved, add, toggle, suppressUp, focusHandled;
    private IntPtr startingForeground;
    private long started;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    public bool IsTracking { get { return current != null; } }
    public bool IsAvailable { get { return handle != IntPtr.Zero; } }

    public DesktopMarquee(DesktopIconFilter filter)
    {
        this.filter = filter;
        callback = OnMouse;
        timer = new Timer { Interval = 16 };
        timer.Tick += delegate { PaintOrFinish(); };
        handle = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetWindowsHookEx(int type, Hook handler, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string module);
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder caption, int length);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int metric);

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code < 0) return CallNextHookEx(handle, code, message, data);
        int kind = message.ToInt32();
        if (kind != 0x0201 && kind != 0x0202 && kind != 0x0204 && kind != 0x0205)
            return CallNextHookEx(handle, code, message, data);
        bool swapped = GetSystemMetrics(23) != 0;
        int primaryDown = swapped ? 0x0204 : 0x0201, primaryUp = swapped ? 0x0205 : 0x0202;
        if (kind == primaryDown && current == null)
        {
            suppressUp = false;
            var snapshot = filter.SelectionSnapshot;
            if (snapshot != null)
            {
                var point = ReadPoint(data);
                if (snapshot.Desktop.Contains(point) && !snapshot.IconBounds.Any(bounds => bounds.Contains(point)) &&
                    HitsDesktop(WindowFromPoint(point), snapshot.Window))
                {
                    current = snapshot;
                    beginning = endpoint = point;
                    toggle = GetAsyncKeyState(0x11) < 0;
                    add = GetAsyncKeyState(0x10) < 0;
                    held = suppressUp = true;
                    released = moved = focusHandled = false;
                    startingForeground = GetForegroundWindow();
                    started = clock.ElapsedMilliseconds;
                    timer.Start();
                    return new IntPtr(1);
                }
            }
        }
        else if (kind == primaryUp && suppressUp)
        {
            suppressUp = false;
            if (current != null)
            {
                endpoint = ReadPoint(data);
                held = false;
                released = true;
            }
            return new IntPtr(1);
        }
        return CallNextHookEx(handle, code, message, data);
    }

    private static Point ReadPoint(IntPtr data) { return new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4)); }

    private static bool HitsDesktop(IntPtr hit, IntPtr list)
    {
        if (hit == IntPtr.Zero) return false;
        if (hit == list) return true;
        var name = new System.Text.StringBuilder(42);
        GetClassName(hit, name, name.Capacity);
        string windowClass = name.ToString();
        if (windowClass != "WorkerW" && windowClass != "Progman" && windowClass != "SHELLDLL_DefView")
            return false;
        uint actual, expected;
        GetWindowThreadProcessId(hit, out actual);
        GetWindowThreadProcessId(list, out expected);
        return actual != 0 && actual == expected;
    }

    private void PaintOrFinish()
    {
        if (current == null) return;
        IntPtr foreground = GetForegroundWindow();
        bool foregroundIsDesktop = HitsDesktop(foreground, current.Window);
        if (filter.SelectionSnapshot != current || GetAsyncKeyState(0x1b) < 0 ||
            (held && clock.ElapsedMilliseconds - started > 60000) ||
            (foreground != IntPtr.Zero && foreground != startingForeground && !foregroundIsDesktop))
        {
            Cancel();
            return;
        }
        if (!focusHandled)
        {
            focusHandled = true;
            if (!foregroundIsDesktop && foreground == startingForeground) SetForegroundWindow(GetShellWindow());
        }
        Point cursor;
        if (held && GetCursorPos(out cursor)) endpoint = cursor;
        if (!moved && (Math.Abs(endpoint.X - beginning.X) >= SystemInformation.DragSize.Width / 2 ||
            Math.Abs(endpoint.Y - beginning.Y) >= SystemInformation.DragSize.Height / 2)) moved = true;
        Rectangle bounds = Rectangle.FromLTRB(Math.Min(beginning.X, endpoint.X), Math.Min(beginning.Y, endpoint.Y),
            Math.Max(beginning.X, endpoint.X), Math.Max(beginning.Y, endpoint.Y));
        if (released)
        {
            var snapshot = current;
            current = null;
            timer.Stop();
            HideOutline();
            // Preserve the inclusive hit test even though the native frame excludes the far edge.
            bounds.Width++;
            bounds.Height++;
            filter.ApplyDesktopSelection(snapshot, moved ? bounds : Rectangle.Empty, add, toggle);
        }
        else if (moved)
        {
            if (outline == null) outline = new Outline(TranslucentSelection());
            outline.Show(bounds);
        }
    }

    private static bool TranslucentSelection()
    {
        if (SystemInformation.HighContrast) return false;
        try
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            return !object.Equals(Microsoft.Win32.Registry.GetValue(key, "ListviewAlphaSelect", 1), 0);
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Security.SecurityException) { return false; }
        catch (System.IO.IOException) { return false; }
    }

    // Only needed when masking icons in the old Explorer view. DesktopLayerWindow
    // already lets SysListView32 draw and track the selection rectangle itself.
    internal sealed class Outline : IDisposable
    {
        internal readonly GridGuideWindow[] Edges = new GridGuideWindow[4];
        internal readonly GridGuideWindow Fill;

        internal Outline(bool translucent)
        {
            if (translucent)
            {
                Fill = new GridGuideWindow(GridGuideWindow.Kind.SelectionFill);
                if (Fill.Handle == IntPtr.Zero) Fill = null;
            }
            var kind = Fill != null ? GridGuideWindow.Kind.SelectionEdge : GridGuideWindow.Kind.Dotted;
            for (int i = 0; i < Edges.Length; ++i) Edges[i] = new GridGuideWindow(kind);
        }

        internal void Show(Rectangle bounds)
        {
            bounds.Width = Math.Max(1, bounds.Width);
            bounds.Height = Math.Max(1, bounds.Height);
            if (Fill != null) Fill.SetLine(Rectangle.Inflate(bounds, -1, -1));
            Edges[0].SetLine(new Rectangle(bounds.Left, bounds.Top, bounds.Width, 1));
            Edges[1].SetLine(new Rectangle(bounds.Left, bounds.Bottom - 1, bounds.Width, 1));
            Edges[2].SetLine(new Rectangle(bounds.Left, bounds.Top, 1, bounds.Height));
            Edges[3].SetLine(new Rectangle(bounds.Right - 1, bounds.Top, 1, bounds.Height));
        }

        public void Dispose()
        {
            if (Fill != null) Fill.Dispose();
            foreach (var edge in Edges) edge.Dispose();
        }
    }

    private void HideOutline()
    {
        if (outline != null) outline.Dispose();
        outline = null;
    }

    public void Cancel()
    {
        HideOutline();
        current = null;
        held = released = false;
        timer.Stop();
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(handle);
            handle = IntPtr.Zero;
        }
        timer.Dispose();
        HideOutline();
    }
}
