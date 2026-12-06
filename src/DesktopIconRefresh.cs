using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Listen only to the current Explorer desktop list thread. Never enumerate shell items from a WinEvent callback.
internal sealed class DesktopIconRefresh : IDisposable
{
    private delegate void WinEvent(IntPtr hook, uint eventId, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
        WinEvent handler, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    private readonly WinEvent callback;
    private readonly Timer timer = new Timer { Interval = 35 };
    private IntPtr hook, list;
    private bool disposed;
    internal DesktopIconRefresh(Action reconcile)
    {
        callback = Changed;
        timer.Tick += delegate { timer.Stop(); if (!disposed) reconcile(); };
    }

    internal void Watch(IntPtr next)
    {
        if (disposed || list == next) return;
        timer.Stop();
        if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
        list = next;
        if (next == IntPtr.Zero) return;
        uint process;
        uint thread = GetWindowThreadProcessId(next, out process);
        if (thread != 0 && process != 0)
            hook = SetWinEventHook(0x8000, 0x800c, IntPtr.Zero, callback, process, thread, 0);
    }

    private void Changed(IntPtr sender, uint kind, IntPtr hwnd, int objectId, int child, uint thread, uint time)
    {
        if (disposed || hwnd != list || sender != hook || (objectId != -4 && objectId != 0)) return;
        if (kind <= 0x8004 || kind == 0x800b || kind == 0x800c) Schedule();
    }

    internal void Schedule() { if (!disposed && !timer.Enabled) timer.Start(); }

    public void Dispose()
    {
        Watch(IntPtr.Zero);
        disposed = true;
        timer.Dispose();
    }
}
