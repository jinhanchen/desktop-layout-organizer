using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class ShellItemMenu : IDisposable
{
    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out Menu menu);
    }

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] items, out ShellItemArray array);

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Folder
    {
        void _VtblGap1_7();
        [PreserveSig] int GetUIObjectOf(IntPtr owner, uint count, ref IntPtr child, ref Guid iid, IntPtr reserved,
            [MarshalAs(UnmanagedType.Interface)] out Menu menu);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Menu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Menu2
    {
        void _VtblGap1_3();
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wparam, IntPtr lparam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Menu3
    {
        void _VtblGap1_4();
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wparam, IntPtr lparam, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo
    {
        public int Size, Mask;
        public IntPtr Owner, Verb, Parameters, Directory;
        public int Show, Hotkey;
        public IntPtr Icon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attrs);
    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out Folder parent, out IntPtr child);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool SHObjectProperties(IntPtr owner, uint type, string path, string page);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags,
        int x, int y, IntPtr owner, IntPtr options);

    private const uint FirstCommand = 1, LastCommand = 0x7fff;
    private IntPtr pidl, popup;
    private Folder folder;
    private ShellItemArray selection;
    private Menu menu;
    private Menu2 menu2;
    private Menu3 menu3;

    internal static ShellItemMenu Create(IntPtr owner, string name)
    {
        return CreateSelection(owner, new[] { name });
    }

    private bool BindSelection(IntPtr owner, string[] names)
    {
        var menuId = typeof(Menu).GUID;
        uint attrs;
        if (names.Length == 1)
        {
            if (SHParseDisplayName(names[0], IntPtr.Zero, out pidl, 0, out attrs) < 0 || pidl == IntPtr.Zero)
                return false;
            var folderId = typeof(Folder).GUID;
            IntPtr child;
            return SHBindToParent(pidl, ref folderId, out folder, out child) >= 0 &&
                folder != null && child != IntPtr.Zero &&
                folder.GetUIObjectOf(owner, 1, ref child, ref menuId, IntPtr.Zero, out menu) >= 0 && menu != null;
        }

        // Desktop items can have different parents (public and personal desktops).
        // Never silently narrow a multi-item command to just the item under the mouse.
        var ids = new IntPtr[names.Length];
        try
        {
            for (int i = 0; i < ids.Length; i++)
                if (SHParseDisplayName(names[i], IntPtr.Zero, out ids[i], 0, out attrs) < 0 || ids[i] == IntPtr.Zero)
                    return false;
            if (SHCreateShellItemArrayFromIDLists((uint)ids.Length, ids, out selection) < 0 || selection == null)
                return false;
            var uiObject = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
            return selection.BindToHandler(IntPtr.Zero, ref uiObject, ref menuId, out menu) >= 0 && menu != null;
        }
        finally { foreach (var id in ids) if (id != IntPtr.Zero) Marshal.FreeCoTaskMem(id); }
    }

    internal static ShellItemMenu CreateSelection(IntPtr owner, string[] names)
    {
        if (names.Length == 0 || Array.Exists(names, string.IsNullOrEmpty)) return null;
        var result = new ShellItemMenu();
        bool created = false;
        try
        {
            if (!result.BindSelection(owner, names)) return null;
            result.popup = CreatePopupMenu();
            uint flags = (Control.ModifierKeys & Keys.Shift) != 0 ? 0x100u : 0; // CMF_EXTENDEDVERBS
            if (result.popup == IntPtr.Zero ||
                result.menu.QueryContextMenu(result.popup, 0, FirstCommand, LastCommand, flags) < 0 ||
                result.ItemCount <= 0) return null;
            result.menu3 = result.menu as Menu3;
            if (result.menu3 == null) result.menu2 = result.menu as Menu2;
            created = true;
            return result;
        }
        finally { if (!created) result.Dispose(); }
    }

    internal int ItemCount { get { return GetMenuItemCount(popup); } }

    internal enum ActionId : uint { Cancel, Open, Copy, CopyPath, Properties, More }

    // Do not enumerate third-party shell extensions until the user asks for them.
    // Keep the same native popup owner, keyboard handling and monitor placement.
    internal static ActionId ShowCommon(Point location, bool single)
    {
        var handle = CreatePopupMenu();
        if (handle == IntPtr.Zero) return ActionId.More;
        try
        {
            if ((single && !AppendMenu(handle, 0, (UIntPtr)(uint)ActionId.Open, "打开(&O)")) ||
                !AppendMenu(handle, 0, (UIntPtr)(uint)ActionId.Copy, "复制(&C)\tCtrl+C") ||
                !AppendMenu(handle, 0, (UIntPtr)(uint)ActionId.CopyPath, "复制为路径(&A)\tCtrl+Shift+C") ||
                (single && !AppendMenu(handle, 0, (UIntPtr)(uint)ActionId.Properties, "属性(&R)")) ||
                !AppendMenu(handle, 0x800, UIntPtr.Zero, null) ||
                !AppendMenu(handle, 0, (UIntPtr)(uint)ActionId.More, "显示更多选项(&M)\tShift+右键"))
                return ActionId.More;
            return (ActionId)Track(handle, null, location);
        }
        finally { DestroyMenu(handle); }
    }

    private static uint Track(IntPtr handle, ShellItemMenu context, Point location)
    {
        // The icon list is a child of Explorer. A top-level window on this thread
        // keeps the native popup active and receives its owner-draw messages.
        using (var host = new PopupHost(context, location))
        {
            host.Show();
            host.Activate();
            return TrackPopupMenuEx(handle, 0x0102, location.X, location.Y, host.Handle, IntPtr.Zero);
        }
    }

    internal void Show(IntPtr owner, Point location)
    {
        uint command = Track(popup, this, location);
        if (command < FirstCommand || command > LastCommand) return;
        var target = new InvokeInfo {
            Size = Marshal.SizeOf(typeof(InvokeInfo)), Owner = owner, Show = 1,
            Verb = new IntPtr(command - FirstCommand)
        };
        Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref target));
    }

    private sealed class PopupHost : Form
    {
        private readonly ShellItemMenu menu;
        internal PopupHost(ShellItemMenu menu, Point location)
        {
            this.menu = menu;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(location, new Size(1, 1));
            Opacity = 0;
        }

        protected override void WndProc(ref Message message)
        {
            if (menu != null && menu.Forward(ref message)) return;
            base.WndProc(ref message);
        }
    }

    private bool Forward(ref Message message)
    {
        uint id = (uint)message.Msg;
        if (id != 0x0117 && id != 0x002b && id != 0x002c && id != 0x0120) return false;
        IntPtr result;
        if (menu3 != null && menu3.HandleMenuMsg2(id, message.WParam, message.LParam, out result) == 0)
        {
            message.Result = result;
            return true;
        }
        return menu2 != null && id != 0x0120 && menu2.HandleMenuMsg(id, message.WParam, message.LParam) == 0;
    }

    public void Dispose()
    {
        if (popup != IntPtr.Zero) DestroyMenu(popup);
        if (menu != null) Marshal.ReleaseComObject(menu);
        if (folder != null) Marshal.ReleaseComObject(folder);
        if (selection != null) Marshal.ReleaseComObject(selection);
        selection = null;
        if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        popup = pidl = IntPtr.Zero;
        menu = null;
        folder = null;
        menu2 = null;
        menu3 = null;
    }
}
