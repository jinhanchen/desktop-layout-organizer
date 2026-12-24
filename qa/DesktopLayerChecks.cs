using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class DesktopLayerChecks
{
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint relation);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern bool EndMenu();
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(IntPtr menu, int index);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr window,
        out uint colorKey, out byte alpha, out uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        string report = Path.Combine(args[0], args[1] + ".txt");
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            CheckWallpaperCopy();
            CheckLooseColumns();
            CheckLayer();
            CheckMenuTargets();
            CheckMaskedMarquee();
            CheckBadge(report + ".xml");
            CheckRename(report + ".items");
            CheckGroupIconRecovery();
            CheckIconRefreshDuringRead();
            CheckMissingShortcut(report + ".items");
            var elapsed = CheckBatchLoading();
            File.WriteAllText(report, "PASS desktop, marquee, DPI, wallpaper, shell activation targets, Recycle Bin, multi-item menus, menu targets and mouse chords across groups/gallery/collection, offscreen recovery, selection and focus, keyboard, group actions, persistent group selection, badge save/reset, corners, arrow cursor, icon retry. 55 fixture images in " + elapsed + " ms");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(report, error.ToString());
            return 1;
        }
    }

    private static void CheckWallpaperCopy()
    {
        if (SystemInformation.HighContrast) return;
        var displays = new[] { new Display { Bounds = new Rectangle(-64, 10, 64, 48) },
            new Display { Bounds = new Rectangle(0, 10, 64, 48) } };
        using (var glass = new Glass(displays, (area, span) => {
            var image = new Bitmap(area.Width, area.Height);
            using (var g = Graphics.FromImage(image)) g.Clear(area.X < 0 ? Color.RoyalBlue : Color.PeachPuff);
            image.SetPixel(31, 11, Color.MediumSpringGreen);
            return image;
        }))
        using (var frame = new Bitmap(128, 48))
        {
            var blur = glass.Texture(displays[0].Bounds, 35);
            using (var g = Graphics.FromImage(frame))
                glass.Paint(g, new Rectangle(-64, 10, 128, 48), false, true,
                    new AppearanceSettings { Transparency = 100, Blur = 0 }, Glass.BaseColor);
            foreach (var screen in displays)
            {
                var source = glass.Texture(screen.Bounds, 0);
                for (int y = 0; y < source.Height; y++)
                    for (int x = 0; x < source.Width; x++)
                        Require(source.GetPixel(x, y) == frame.GetPixel(x + screen.Bounds.X + 64, y),
                            "Native size wallpaper changed pixels or monitor offset.");
            }
            Require(ReferenceEquals(blur, glass.Texture(displays[0].Bounds, 35)),
                "The desktop background discarded the cached group blur.");
        }
    }

    private static void CheckLooseColumns()
    {
        var work = new[] { new Rectangle(0, 0, 2560, 1528), new Rectangle(-1920, -140, 1920, 1030) };
        var origin = new Point(-1920, -140);
        var inventory = Enumerable.Range(0, 162).Select(i => new DesktopView.DesktopItem {
            Index = i, Name = "Icon " + i, Path = @"C:\Desktop\item" + i + ".lnk",
            Position = new Point(1920 + 21 + 115 * (i / 10), 140 + 2 + 147 * (i % 10))
        }).ToArray();
        var grouped = inventory.Skip(55).Take(100).Select(item => item.Path).ToArray();
        Point[] hidden;
        var loose = DesktopLayerWindow.LooseItems(inventory, grouped, out hidden);
        var slots = DesktopLayerWindow.VisiblePositions(loose, hidden, work, origin);
        Require(slots.Length == 62 && slots.Select((p, i) => p == inventory[i].Position).All(ok => ok),
            "New shortcuts did not fill column six and wrap to seven after filtering 100 grouped files.");
        Require(loose[56].Position == new Point(3666, 1024), "Native shortcut position was overwritten.");
        var reversed = DesktopLayerWindow.VisiblePositions(loose.Reverse().ToArray(),
            hidden.Reverse().ToArray(), work, origin);
        Require(reversed.Reverse().SequenceEqual(slots), "A reordered shell scan shifted the visible icons.");
        var otherScreen = new Point(30, 50);
        var extra = new DesktopView.DesktopItem { Name = "Other screen", Path = @"C:\Desktop\other.lnk",
            Position = otherScreen };
        var split = DesktopLayerWindow.VisiblePositions(loose.Concat(new[] { extra }).ToArray(),
            hidden, work, origin);
        Require(split.Last() == otherScreen && split.Take(slots.Length).SequenceEqual(slots),
            "Compacting one screen moved an icon on a different monitor.");
        Require(DesktopLayerWindow.VisiblePositions(loose, new Point[0], work, origin)
            .SequenceEqual(loose.Select(item => item.Position)), "No grouped items should preserve native positions.");
    }

    private sealed class MenuHost : Form
    {
        internal int Requests;
        internal IntPtr Source, Coordinates;
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x007b)
            {
                Requests++;
                Source = message.WParam;
                Coordinates = message.LParam;
                return;
            }
            base.WndProc(ref message);
        }
    }

    private static IntPtr Packed(Point point)
    {
        return new IntPtr(unchecked((int)((uint)(ushort)point.X | ((uint)(ushort)point.Y << 16))));
    }

    // Use the native message queue: the list consumes the second press inside its drag loop.
    private static void TwoButtons(Control target, Point point, bool leftUpFirst, Point? moveTo = null)
    {
        var xy = Packed(point);
        var release = moveTo.HasValue ? Packed(moveTo.Value) : xy;
        Require(PostMessage(target.Handle, 0x201, (IntPtr)1, xy) &&
            PostMessage(target.Handle, 0x204, (IntPtr)3, xy) &&
            (!moveTo.HasValue || PostMessage(target.Handle, 0x200, (IntPtr)3, release)) &&
            PostMessage(target.Handle, leftUpFirst ? 0x202u : 0x205u, (IntPtr)(leftUpFirst ? 2 : 1), release) &&
            PostMessage(target.Handle, leftUpFirst ? 0x205u : 0x202u, IntPtr.Zero, release), "Could not queue mouse chord.");
        Pump();
    }

    private static void CheckPopup(Control target, Point icon, bool? leftUpFirst)
    {
        if (target is ListView) target.Focus();
        int count = CountPopups(delegate {
            if (leftUpFirst.HasValue) TwoButtons(target, icon, leftUpFirst.Value);
            else RightClick(target, icon, icon);
        });
        Require(count == 1 && !target.Capture, "Expected exactly one Shell menu on " +
            target.GetType().Name + ", left up first=" + leftUpFirst + ", opened=" + count + ", capture=" + target.Capture);
    }

    private static void RightClick(Control target, Point down, Point up)
    {
        PostMessage(target.Handle, 0x204, (IntPtr)2, Packed(down));
        if (down != up) PostMessage(target.Handle, 0x200, (IntPtr)2, Packed(up));
        PostMessage(target.Handle, 0x205, IntPtr.Zero, Packed(up));
        Pump();
    }

    private static int CountPopups(Action input)
    {
        // Let the native popup process both releases, then dismiss it without choosing a command.
        using (var timer = new Timer { Interval = 130 })
        {
            int opened = 0;
            Form dismissed = null;
            timer.Tick += delegate {
                var popup = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().DeclaringType == typeof(ShellItemMenu));
                if (popup == null) return;
                var shell = popup.GetType().GetField("menu", Private).GetValue(popup) as ShellItemMenu;
                if (EndMenu() && popup != dismissed && shell != null && shell.ItemCount > 0)
                {
                    dismissed = popup;
                    opened++;
                }
            };
            timer.Start();
            input();
            return opened;
        }
    }

    private static void CheckMenuTargets()
    {
        var errors = new System.Collections.Generic.List<string>();
        var data = new OrganizerData();
        var group = new Group { Id = "menu", Name = "Menu fixture" };
        group.Paths.Add(Application.ExecutablePath);
        group.Paths.Add(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
        data.Groups.Add(group);
        using (var app = new Organizer(null, data, null, true))
        using (var host = new Form())
        using (var layer = new DesktopLayerWindow(host.Handle, 48))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            var window = ((System.Collections.Generic.List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app)).Single();
            var viewport = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", Private).Invoke(window, null);
            var a = new Point(viewport.Cell(0).Left + 20, viewport.Cell(0).Top + 20);
            var b = new Point(viewport.Cell(1).Left + 20, viewport.Cell(1).Top + 20);
            Require(viewport.Hit(a) == 0 && viewport.Hit(b) == 1, "Invalid group menu fixture.");
            var field = typeof(GroupWindow).GetField("menu", Private);
            int formCount = Application.OpenForms.Count;
            if (CountPopups(() => RightClick(window, a, b)) != 0 || window.SelectedPath == group.Paths[1])
                errors.Add("right drag opened the release target");
            ClickGroup(window, a);
            var empty = new Point(viewport.Area.Right - 15, viewport.Area.Bottom - 15);
            Require(viewport.Hit(empty) < 0, "No blank cell in menu fixture.");
            RightClick(window, empty, empty);
            var menu = (ContextMenuStrip)field.GetValue(window);
            if (menu == null || !menu.Visible || window.SelectedPath != null || menu.Items[0].Text.Contains("移除"))
                errors.Add("empty cell offered an old item's command");
            if (menu != null) menu.Close();
            var header = new Point(window.Width / 2, viewport.Area.Top / 2);
            TwoButtons(window, header, false);
            menu = (ContextMenuStrip)field.GetValue(window);
            if (menu == null || !menu.Visible || window.Capture) errors.Add("title chord lost its menu or capture");
            if (menu != null) menu.Close();
            if (Application.OpenForms.Count != formCount) errors.Add("group menu left a hidden focus owner behind");
            host.Show();
            layer.Size = host.ClientSize;
            Require(layer.Handle != IntPtr.Zero && layer.Controls[0].Handle != IntPtr.Zero, "No keyboard host.");
            layer.Show();
            layer.GroupKey = window.HandleItemKey;
            var list = (ListView)layer.Controls[0];
            window.SetSelection(group.Paths[0]);
            if (CountPopups(() => SendMessage(list.Handle, 0x7b, list.Handle, new IntPtr(-1))) != 1)
                errors.Add("keyboard context request missed selected group item");
            window.SetSelection(null);
            layer.SetItems(group.Paths.Select(path => new DesktopView.DesktopItem { Name = Path.GetFileName(path), Path = path }).ToArray(), Point.Empty);
            list.Items[0].Selected = true;
            list.Items[1].Focused = true;
            if (CountPopups(() => SendMessage(list.Handle, 0x7b, list.Handle, new IntPtr(-1))) != 1 || !list.Items[0].Selected)
                errors.Add("keyboard menu ignored selected desktop item when focus differed");

            int opens = 0;
            using (var panel = new SettingsWindow(app, data.Groups, () => new DesktopView.DesktopItem[0], null, true, true, path => opens++))
            {
                panel.Show();
                var page = typeof(SettingsWindow).GetNestedType("ManagementPage", BindingFlags.NonPublic);
                typeof(SettingsWindow).GetMethod("ClickNavigation", Private).Invoke(panel, new[] { Enum.Parse(page, "Gallery") });
                Pump(150);
                var gallery = (Control)typeof(SettingsWindow).GetField("galleryCards", Private).GetValue(panel);
                var catalog = gallery.AccessibilityObject;
                var entry = Enumerable.Range(0, catalog.GetChildCount()).Select(catalog.GetChild)
                    .Single(node => node.Name == Organizer.ItemName(group.Paths[0]));
                var p = gallery.PointToClient(new Point(entry.Bounds.Left + 20, entry.Bounds.Top + 20));
                Require(gallery.Visible && gallery.ClientRectangle.Contains(p), "Gallery target not visible.");
                if (CountPopups(() => RightClick(gallery, p, p)) != 1) errors.Add("gallery shortcut lacked Shell menu");
                var keyboardMenu = gallery.GetType().GetMethod("ProcessCmdKey", Private);
                foreach (Keys keys in new[] { Keys.Apps, Keys.Shift | Keys.F10 })
                {
                    if (CountPopups(() => keyboardMenu.Invoke(gallery, new object[] { new Message(), keys })) != 1)
                        errors.Add("gallery keyboard menu failed: " + keys);
                }
                if (CountPopups(() => TwoButtons(gallery, p, true)) != 1 || opens != 0)
                    errors.Add("gallery chord: opened applications=" + opens);
                if (CountPopups(() => TwoButtons(gallery, p, false)) != 1 || opens != 0)
                    errors.Add("gallery right released first: opened applications=" + opens);
                if (CountPopups(() => RightClick(gallery, p, new Point(p.X + 15, p.Y))) != 0)
                    errors.Add("gallery right drag opened a menu");
                ClickControl(gallery, p);
                if (opens != 1) errors.Add("gallery single-click count after cancelling menus=" + opens);
                typeof(SettingsWindow).GetMethod("OpenGalleryGroup", Private).Invoke(panel, new object[] { group });
                Pump(100);
                var items = (ListView)typeof(SettingsWindow).GetField("items", Private).GetValue(panel);
                var rect = items.GetItemRect(0, ItemBoundsPortion.Icon);
                var icon = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
                Require(items.Visible && items.GetItemAt(icon.X, icon.Y) == items.Items[0], "Invalid collection menu target.");
                foreach (bool leftUp in new[] { true, false })
                {
                    opens = 0;
                    TwoButtons(items, icon, leftUp);
                    Pump(100);
                    if (opens != 0 || !items.ContextMenuStrip.Visible || !items.Items[0].Selected)
                        errors.Add("collection chord leftUp=" + leftUp + " launches=" + opens + " menu=" + items.ContextMenuStrip.Visible);
                    items.ContextMenuStrip.Close();
                    Pump();
                }
                items.SelectedItems.Clear();
                items.Items[0].Selected = true;
                items.Items[1].Selected = true;
                SendMessage(items.Handle, 0x7b, items.Handle, Packed(items.PointToScreen(icon)));
                if (!items.ContextMenuStrip.Visible || items.SelectedItems.Count != 2)
                    errors.Add("collection right click dropped multi-selection");
                items.ContextMenuStrip.Close();
                panel.Close();
            }
            // Opening a menu after closing the manager used to immediately dismiss it (AppFocusChange).
            RightClick(window, header, header);
            menu = (ContextMenuStrip)field.GetValue(window);
            if (menu == null || !menu.Visible) errors.Add("group menu closed after manager exit");
            if (menu != null) menu.Close();
        }
        Require(errors.Count == 0, string.Join(" / ", errors));
    }

    private static void ClickControl(Control target, Point point)
    {
        SendMessage(target.Handle, 0x201, (IntPtr)1, Packed(point));
        SendMessage(target.Handle, 0x202, IntPtr.Zero, Packed(point));
        Pump();
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string application, string classes);
    [DllImport("uxtheme.dll")] private static extern IntPtr GetWindowTheme(IntPtr window);
    [DllImport("uxtheme.dll")] private static extern int DrawThemeBackground(IntPtr theme, IntPtr dc,
        int part, int state, ref Rectangle bounds, IntPtr clip);

    private static int[] SelectionPixels(ListView list, int state)
    {
        var theme = GetWindowTheme(list.Handle);
        Require(theme != IntPtr.Zero, "List view has no visual style.");
        using (var bitmap = new Bitmap(64, 80, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.SlateGray);
            var dc = graphics.GetHdc();
            try
            {
                var bounds = new Rectangle(Point.Empty, bitmap.Size);
                Require(DrawThemeBackground(theme, dc, 1, state, ref bounds, IntPtr.Zero) == 0,
                    "Could not render LVP_LISTITEM.");
            }
            finally { graphics.ReleaseHdc(dc); }
            // Sample the rounded corner, border and fill without assuming a system accent color.
            return (from y in Enumerable.Range(0, 10) from x in Enumerable.Range(0, 10)
                select bitmap.GetPixel(x, y).ToArgb()).ToArray();
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetPixel(IntPtr dc, int x, int y);

    private static void CheckMarqueePart(GridGuideWindow part, Rectangle bounds, Color color, byte opacity)
    {
        uint key, flags;
        byte alpha;
        Require(part.Visible && part.Bounds == bounds &&
            GetLayeredWindowAttributes(part.Handle, out key, out alpha, out flags) && flags == 2 && alpha == opacity,
            "Incorrect marquee geometry or opacity at " + bounds);
        var dc = GetDC(part.Handle);
        try
        {
            int expected = ColorTranslator.ToWin32(color);
            Require(GetPixel(dc, 0, 0) == expected && GetPixel(dc, bounds.Width / 2, bounds.Height / 2) == expected &&
                GetPixel(dc, bounds.Width - 1, bounds.Height - 1) == expected, "Wrong marquee system color.");
        }
        finally { ReleaseDC(part.Handle, dc); }
    }

    private static void CheckMaskedMarquee()
    {
        var frame = new DesktopMarquee.Outline(true);
        using (frame)
        {
            Require(frame.Fill != null, "Translucent marquee unavailable.");
            foreach (var r in new[] { new Rectangle(80, 100, 125, 90), new Rectangle(20, 35, 185, 155) })
            {
                frame.Show(r);
                Pump();
                CheckMarqueePart(frame.Fill, Rectangle.Inflate(r, -1, -1), SystemColors.HotTrack, 70);
                CheckMarqueePart(frame.Edges[0], new Rectangle(r.X, r.Y, r.Width, 1), SystemColors.Highlight, 255);
                CheckMarqueePart(frame.Edges[1], new Rectangle(r.X, r.Bottom - 1, r.Width, 1), SystemColors.Highlight, 255);
                CheckMarqueePart(frame.Edges[2], new Rectangle(r.X, r.Y, 1, r.Height), SystemColors.Highlight, 255);
                CheckMarqueePart(frame.Edges[3], new Rectangle(r.Right - 1, r.Y, 1, r.Height), SystemColors.Highlight, 255);
                frame.Show(new Rectangle(r.X, r.Y, 0, r.Height));
                Require(!frame.Fill.Visible && frame.Edges[0].Bounds.Width == 1, "Thin marquee left a stale fill.");
            }
        }
        Require(frame.Fill.Handle == IntPtr.Zero && frame.Edges.All(e => e.Handle == IntPtr.Zero),
            "Marquee windows survived dismissal.");
        using (var opaque = new DesktopMarquee.Outline(false))
        {
            opaque.Show(new Rectangle(20, 20, 100, 100));
            Require(opaque.Fill == null && opaque.Edges.All(e => e.Visible), "Outline-only mode drew a fill.");
        }
    }

    private static void CheckLayer()
    {
        const string computer = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string recycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        using (var host = new MenuHost {
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(20, 30, 600, 420),
            FormBorderStyle = FormBorderStyle.None
        })
        using (var sourceFont = new Font("Segoe UI", 14f))
        using (var original = new ListView { Dock = DockStyle.Fill, Font = sourceFont })
        using (var wallpaper = new Glass(new[] { new Display { Bounds = host.Bounds } },
            (area, span) => new Bitmap(1, 1)))
        {
            host.Controls.Add(original);
            original.Items.Add("original");
            host.Show();
            if (Application.RenderWithVisualStyles)
                Require(SetWindowTheme(original.Handle, "Desktop", null) == 0, "Desktop theme unavailable.");
            var selectionStyles = new IntPtr(0x4020);
            SendMessage(original.Handle, 0x1036, selectionStyles, selectionStyles);
            var sourceSpacing = new IntPtr(95 | (129 << 16));
            SendMessage(original.Handle, 0x1035, IntPtr.Zero, sourceSpacing);
            var areaOnScreen = host.RectangleToScreen(host.ClientRectangle);
            var desktop = new[] {
                new DesktopView.DesktopItem { Name = "Same", Path = @"C:\Desktop\Same.lnk", Position = new Point(25, 35) },
                new DesktopView.DesktopItem { Name = "Same", Path = Application.ExecutablePath, Position = new Point(140, 35) },
                new DesktopView.DesktopItem { Name = "Recycle Bin", ShellParsingName = recycleBin, Position = new Point(245, 35) }
            };
            var loose = DesktopLayerWindow.LooseItems(desktop, new[] { @"c:\desktop\SAME.lnk" });
            Require(ItemLauncher.DesktopTarget(desktop[2]) == "shell:" + recycleBin &&
                ItemLauncher.DesktopTarget(new DesktopView.DesktopItem { ShellParsingName = computer }) == "shell:" + computer &&
                ItemLauncher.DesktopTarget(desktop[1]) == desktop[1].Path, "Shell or regular activation target changed.");
            IntPtr preview;
            using (var layer = new DesktopLayerWindow(host.Handle, 48))
            {
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, loose), "Layer did not attach.");
                preview = layer.Handle;
                Require(GetParent(preview) == host.Handle && GetWindow(preview, 2) == original.Handle,
                    "Layer is not hosted directly above the original list.");
                Require(layer.RectangleToScreen(layer.ClientRectangle) == areaOnScreen,
                    "Hosted layer did not cover the source view.");
                var list = (ListView)layer.Controls[0];
                var contextRequest = list.GetType().GetField("ContextRequest", Private);
                var previousRequest = contextRequest.GetValue(list);
                var click = new Point(list.GetItemRect(1).Left + 25, list.GetItemRect(1).Top + 20);
                var received = Point.Empty;
                int requests = 0;
                contextRequest.SetValue(list, new Func<IntPtr, bool>(value => {
                    requests++;
                    int packed = unchecked((int)value.ToInt64());
                    received = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                    return true;
                }));
                try
                {
                    var xy = new IntPtr(click.X | (click.Y << 16));
                    Require(PostMessage(list.Handle, 0x0204, new IntPtr(2), xy) &&
                        PostMessage(list.Handle, 0x0205, IntPtr.Zero, xy), "Could not send mouse events.");
                    Application.DoEvents();
                    Require(received == list.PointToScreen(click), "Right click followed the live cursor: " + received +
                        " instead of " + list.PointToScreen(click));
                    Require(requests == 1, "Single right click opened multiple menus.");
                    foreach (bool leftUpFirst in new[] { true, false })
                    {
                        requests = 0;
                        TwoButtons(list, click, leftUpFirst);
                        Require(requests == 1 && received == list.PointToScreen(click) && !list.Capture,
                            "Expected one icon menu, left up first=" + leftUpFirst + " requests=" + requests);
                    }
                }
                finally { contextRequest.SetValue(list, previousRequest); }
                var fileIcon = list.GetItemRect(0, ItemBoundsPortion.Icon);
                var target = new Point(fileIcon.Left + fileIcon.Width / 2, fileIcon.Top + 15);
                CheckPopup(list, target, null);
                CheckPopup(list, target, true);
                CheckPopup(list, target, false);
                Require(!layer.MenuOpen, "Desktop stayed busy after menu dismissal.");
                var blank = new Point(520, 325);
                foreach (bool leftUpFirst in new[] { false, true })
                {
                    host.Requests = 0;
                    TwoButtons(list, blank, leftUpFirst);
                    Require(host.Requests == 1 && host.Source == list.Handle &&
                        host.Coordinates == Packed(list.PointToScreen(blank)) && !list.Capture,
                        "Blank desktop chord did not reach Explorer once, left up first=" + leftUpFirst);
                }
                host.Requests = 0;
                TwoButtons(list, blank, true, new Point(blank.X - 60, blank.Y));
                Require(host.Requests == 0, "Dragging with both buttons opened a desktop menu.");
                list.SelectedItems.Clear();
                const long requiredStyles = 0x00010000 | 0x00400000 | 0x00800000 | 0x4020;
                Require(list.MultiSelect && (SendMessage(list.Handle, 0x1037, IntPtr.Zero, IntPtr.Zero).ToInt64() &
                    requiredStyles) == requiredStyles, "Native list-view marquee styles missing.");
                if (Application.RenderWithVisualStyles)
                    foreach (int state in new[] { 2, 3, 5, 6 }) // Hot, selected, inactive selection, hot selection
                        Require(SelectionPixels(list, state).SequenceEqual(SelectionPixels(original, state)),
                            "Desktop selection theme mismatch in state " + state);
                Require(SendMessage(list.Handle, 0x1033, IntPtr.Zero, IntPtr.Zero) == sourceSpacing,
                    "The selection geometry did not inherit the source icon spacing.");
                using (var previewFont = Font.FromHfont(SendMessage(list.Handle, 0x31, IntPtr.Zero, IntPtr.Zero)))
                    Require(previewFont.Name == sourceFont.Name && list.Font.Name == sourceFont.Name &&
                        Math.Abs(previewFont.SizeInPoints - list.Font.SizeInPoints) < 0.1f,
                        "The native and managed label fonts did not follow the source view.");
                Require(list.Items.Count == 2 && list.Items[0].Tag == desktop[1] && list.Items[1].Tag == desktop[2],
                    "Grouped path leaked or an unrelated icon with the same name disappeared.");
                Require(list.PointToScreen(list.Items[0].Position) == original.PointToScreen(desktop[1].Position.Value), "List did not preserve shell coordinates. Position was " + list.Items[0].Position);
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop), "Updating the layer failed.");
                Require(list.Items.Count == 3 && list.Items[1].Selected && !list.Items[0].Selected,
                    "Ungrouping lost selection or redirected it to a same-name item.");
                Require(list.FocusedItem == list.Items[1], "Refreshing lost the keyboard focus or moved it to a namesake.");
                var emptyRead = new DesktopView.DesktopItem[0];
                var shuffled = desktop.Reverse().ToArray();
                var originalRow = list.Items[1];
                Require(layer.AwaitStableLayout(shuffled, 0) && layer.AwaitStableLayout(emptyRead, 30) &&
                    layer.AwaitStableLayout(emptyRead, 50) && layer.AwaitStableLayout(emptyRead, 175) &&
                    !layer.AwaitStableLayout(desktop, 190) && list.Items[1] == originalRow && originalRow.Selected,
                    "A burst of partial Explorer snapshots replaced the last good frame.");
                Require(layer.AwaitStableLayout(emptyRead, 200) && !layer.AwaitStableLayout(emptyRead, 600) &&
                    layer.AwaitStableLayout(shuffled, 700) && !layer.AwaitStableLayout(shuffled, 890) &&
                    !layer.AwaitStableLayout(loose, 900) &&
                    !layer.AwaitStableLayout(desktop.Concat(new[] { desktop[1] }).ToArray(), 920),
                    "Confirmed changes, single removals or newly added items were delayed indefinitely.");
                var displaced = new[] {
                    new DesktopView.DesktopItem { Name = "Offscreen", Path = @"C:\Desktop\Off.txt", Position = new Point(-910, 90) },
                    new DesktopView.DesktopItem { Name = "Collision", Path = @"C:\Desktop\Overlap.txt", Position = desktop[1].Position }
                };
                var stable = list.Items[1].Position;
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop.Concat(displaced).ToArray()),
                    "Could not update after the monitor changed.");
                var rects = Enumerable.Range(0, list.Items.Count).Select(i => list.RectangleToScreen(list.GetItemRect(i))).ToArray();
                Require(rects.All(areaOnScreen.Contains) && rects.Select((r, i) => !rects.Take(i).Any(r.IntersectsWith)).All(ok => ok)
                    && list.Items[1].Position == stable, "Offscreen or overlapping icons remained after the monitor changed: " +
                        string.Join(", ", rects.Select(r => r.ToString())));
                layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop);
                using (var changedWallpaper = new Glass(new[] { new Display { Bounds = areaOnScreen } },
                    (area, span) => SolidBitmap(Color.CadetBlue)))
                {
                    Require(PaintBackground(layer) != Color.CadetBlue.ToArgb(), "Unexpected fixture color.");
                    Require(layer.UpdateDesktop(areaOnScreen, changedWallpaper, original.Handle, desktop),
                        "Changing wallpaper could not update the layer.");
                    Require(PaintBackground(layer) == Color.CadetBlue.ToArgb(),
                        "A new wallpaper did not invalidate the cached backdrop.");
                }
                Require(layer.MissingImages().Contains(recycleBin), "Shell items without a file path must request artwork.");
                using (var bin = ShellIcons.ReadDesktopBitmap(recycleBin, 72))
                using (var pc = ShellIcons.ReadDesktopBitmap(computer, 72))
                {
                    Require(bin != null && pc != null && bin.Size == new Size(72, 72) && pc.Size == bin.Size,
                        "Windows did not return both system icons at the requested size.");
                    Require(Enumerable.Range(0, 72).Any(y => Enumerable.Range(0, 72)
                        .Any(x => bin.GetPixel(x, y) != pc.GetPixel(x, y))),
                        "This PC and Recycle Bin returned identical artwork.");
                    layer.SetImage(recycleBin, bin);
                    Require(list.Items[2].ImageIndex > 0 && !layer.MissingImages().Contains(recycleBin),
                        "The system artwork was not assigned to its row.");
                }
                var covered = list.RectangleToScreen(list.GetItemRect(2));
                var unaffected = list.Items[0].Position;
                var outside = list.Items[1].Position;
                var groups = new[] { covered };
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop.Take(2).ToArray(), groups),
                    "Could not set up the registered group area.");
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop, groups),
                    "Desktop refresh failed after an item appeared behind the group.");
                var moved = list.Items[2].Position;
                var visible = list.RectangleToScreen(list.GetItemRect(2));
                Require(areaOnScreen.Contains(visible) && !covered.IntersectsWith(visible) &&
                    !list.RectangleToScreen(list.GetItemRect(0)).IntersectsWith(visible) &&
                    !list.RectangleToScreen(list.GetItemRect(1)).IntersectsWith(visible),
                    "The new desktop item still overlaps a group or another icon.");
                Require(list.Items[0].Position == unaffected && list.Items[1].Position == outside,
                    "A previously visible item moved while placing the new icon.");
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop, groups) &&
                    list.Items[2].Position == moved && list.Items[1].Selected, "Refreshing moved the icon or lost selection.");
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop) &&
                    list.PointToScreen(list.Items[2].Position) == original.PointToScreen(desktop[2].Position.Value),
                    "Removing the group did not restore the item's native position.");
                Require(ShellIcons.RecycleBinHasItems().HasValue, "Windows did not report Recycle Bin state.");
                using (var empty = ShellIcons.ReadDesktopBitmap(recycleBin + "|empty", 72))
                using (var full = ShellIcons.ReadDesktopBitmap(recycleBin + "|full", 72))
                {
                    Require(empty != null && full != null && Enumerable.Range(0, 72).Any(y => Enumerable.Range(0, 72)
                        .Any(x => empty.GetPixel(x, y) != full.GetPixel(x, y))), "Recycle Bin state artwork was identical.");
                    var stableRow = list.Items[1];
                    foreach (bool hasItems in new[] { true, false, true })
                    {
                        var changed = desktop.Take(2).Concat(new[] { new DesktopView.DesktopItem {
                            Name = desktop[2].Name, ShellParsingName = recycleBin, Position = desktop[2].Position,
                            RecycleBinFull = hasItems
                        }}).ToArray();
                        Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, changed), "Could not apply Recycle Bin state.");
                        Require(list.Items[1] == stableRow && list.FocusedItem == stableRow,
                            "Recycle Bin changes recreated unrelated rows or stole keyboard focus.");
                        var key = recycleBin + (hasItems ? "|full" : "|empty");
                        if (layer.MissingImages().Contains(key)) layer.SetImage(key, hasItems ? full : empty);
                        Require(list.Items[2].ImageIndex > 0 &&
                            list.LargeImageList.Images[list.Items[2].ImageIndex].Size == new Size(48,48),
                            "The Recycle Bin row lost its state artwork.");
                    }
                    layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop);
                }
                string temp = Path.GetTempFileName();
                string other = Path.GetTempFileName();
                try
                {
                    using (var fileMenu = ShellItemMenu.Create(layer.Handle, temp))
                    using (var binMenu = ShellItemMenu.Create(layer.Handle, recycleBin))
                    using (var multiple = ShellItemMenu.CreateSelection(layer.Handle, new[] { temp, other }))
                    {
                        Require(multiple != null && multiple.ItemCount > 0, "Two files did not provide a joint menu.");
                        Require(ShellItemMenu.CreateSelection(layer.Handle, new[] { temp, null }) == null,
                            "A missing selection member did not cancel the menu.");
                        Require(fileMenu != null && fileMenu.ItemCount > 0, "A file did not provide a Shell menu.");
                        Require(binMenu != null && binMenu.ItemCount > 0, "Recycle Bin did not provide its Shell menu.");
                        Require(ShellItemMenu.Create(layer.Handle, null) == null, "Blank desktop built an item menu.");
                    }
                }
                finally { File.Delete(temp); File.Delete(other); }
                layer.SetImage(desktop[1].Path, null);
                Require(!layer.MissingImages().Contains(desktop[1].Path), "An unavailable icon is retried on every refresh.");
                var keyDown = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic);
                Action<Keys> press = key => keyDown.Invoke(list, new object[] { new KeyEventArgs(key) });
                press(Keys.Control | Keys.A);
                Require(list.SelectedItems.Count == desktop.Length, "Ctrl+A did not select all loose icons.");
                press(Keys.Escape);
                Require(list.SelectedItems.Count == 0, "Escape did not clear the selection.");
                bool requested = false;
                layer.RefreshRequested += delegate { requested = true; };
                press(Keys.F5);
                Require(requested && layer.MissingImages().Contains(desktop[1].Path), "F5 did not retry missing artwork.");
                requested = false;
                SendMessage(list.Handle, 0x0100, new IntPtr((int)Keys.F5), new IntPtr(1 << 30));
                Require(!requested, "Holding F5 queued a second refresh.");
                list.Items[1].Selected = true;
                list.Items[1].Focused = true;
                foreach (int logical in new[] { 48, 32, 96, 48 })
                {
                    int pixels = DesktopLayerWindow.ImagePixels(logical, 144);
                    Require(pixels == logical * 3 / 2 && layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle,
                        desktop, pixels: pixels) && layer.IconSize == pixels && list.Items[1].Selected &&
                        list.FocusedItem == list.Items[1], "Changing icon size lost selection or focus.");
                    using (var pc = ShellIcons.ReadDesktopBitmap(computer, pixels))
                    {
                        layer.SetImage(desktop[1].Path, pc);
                        int invalidations = 0;
                        InvalidateEventHandler changed = delegate { invalidations++; };
                        list.Invalidated += changed;
                        press(Keys.F5);
                        using (var copy = (Bitmap)pc.Clone())
                        {
                            layer.SetImage(desktop[1].Path, copy);
                            Require(invalidations == 0 && !layer.MissingImages().Contains(desktop[1].Path),
                                "Unchanged artwork caused repaint or repeated reads.");
                            copy.SetPixel(0, 0, copy.GetPixel(0, 0).A == 0 ? Color.Red : Color.Transparent);
                            layer.SetImage(desktop[1].Path, copy);
                            Require(invalidations != 0 && list.Items[1].Selected && list.FocusedItem == list.Items[1],
                                "Changed artwork did not repaint in place.");
                        }
                        list.Invalidated -= changed;
                        Require(list.LargeImageList.Images.Count == 2 && list.Items[1].ImageIndex == 1,
                            "Replacing a refreshed image leaked image slots at " + pixels + "px: " + list.LargeImageList.Images.Count);
                    }
                }
                foreach (var entry in desktop) entry.VisualTopInset = 3;
                layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, desktop, pixels: 48);
                Require(list.RectangleToScreen(list.GetItemRect(0)).Top == original.PointToScreen(desktop[0].Position.Value).Y + 3,
                    "Explorer top inset not honored: " +
                    list.GetItemRect(0) + " position " + list.Items[0].Position + " spacing " +
                    SendMessage(list.Handle, 0x1033, IntPtr.Zero, IntPtr.Zero));
                var tail = new DesktopView.DesktopItem { Name = "New", Path = @"C:\Desktop\New.lnk",
                    Position = new Point(460, 164), VisualTopInset = 3 };
                var appended = new[] { desktop[0], tail };
                var available = new[] { new Point(25, 164), new Point(25, 293) };
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, appended,
                    hiddenSlots: available), "Could not display the new shortcut.");
                var first = list.GetItemRect(0);
                var second = list.GetItemRect(1);
                Require(first.Left == second.Left && second.Top == first.Top + 129 &&
                    list.HitTest(second.Left + second.Width / 2, second.Top + 20).Item.Tag == tail,
                    "New shortcut did not follow the last loose icon or received the wrong hit target.");
                list.Items[1].Selected = true;
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, appended,
                    hiddenSlots: available) && list.GetItemRect(1) == second && list.Items[1].Selected,
                    "Refreshing lost the appended shortcut or selection.");
                var obstacle = list.RectangleToScreen(second);
                Require(layer.UpdateDesktop(areaOnScreen, wallpaper, original.Handle, appended,
                    groups: new[] { obstacle }, hiddenSlots: available) &&
                    list.GetItemRect(1).Left == first.Left && list.GetItemRect(1).Top == first.Top + 2 * 129,
                    "The new shortcut should skip the covered cell and continue down this column.");
            }
            Require(GetWindow(original.Handle, 3) != preview && original.Visible && original.Items.Count == 1,
                "Disposing the preview did not reveal the untouched source view.");
        }
    }

    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void CheckBadge(string path)
    {
        var group = new Group { Name = "AI", Compact = true, AccentColor = "#338899" };
        var other = new Group { Name = "Other", Symbol = "code" };
        var data = new OrganizerData { Groups = { group, other } };
        var file = new DataFile(path);
        using (var app = new Organizer(null, data, null, true))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            typeof(Organizer).GetField("file", Private).SetValue(app, file);
            var windows = (System.Collections.Generic.List<GroupWindow>)
                typeof(Organizer).GetField("windows", Private).GetValue(app);
            var window = windows.Single(w => w.Group == group);
            var surface = typeof(GroupWindow).GetField("surface", Private).GetValue(window);
            var bitmap = (Bitmap)typeof(LayerSurface).GetField("bitmap", Private).GetValue(surface);
            bitmap.Save(path + ".png", System.Drawing.Imaging.ImageFormat.Png);
            Require(bitmap.GetPixel(0, 0).A == 0 && bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A == 0,
                "Corner pixels should be transparent.");
            if (!SystemInformation.HighContrast)
            {
                int mid = bitmap.Height / 2;
                int alpha = bitmap.GetPixel(4, mid).A;
                Require(alpha > 0 && Enumerable.Range(0, 4).All(col =>
                    bitmap.GetPixel(col, mid).A == alpha && bitmap.GetPixel(bitmap.Width - 1 - col, mid).A == alpha),
                    "Unwanted second outline or empty border.");
                int line = Enumerable.Range(0, bitmap.Width / 2).First(col => bitmap.GetPixel(col, 0).A > 0);
                Require(bitmap.GetPixel(line, 0).A < bitmap.GetPixel(line + 2, 0).A,
                    "Rounded corner lacks antialiasing.");
            }
            var bounds = window.Bounds;
            var badge = (Rectangle)typeof(GroupWindow).GetMethod("BadgeBounds", Private).Invoke(window, null);
            int x = badge.Left + badge.Width / 2, y = badge.Top + badge.Height / 2;
            var xy = new IntPtr(x | (y << 16));
            var menuField = typeof(GroupWindow).GetField("menu", Private);
            SendMessage(window.Handle, 0x201, new IntPtr(1), xy);
            typeof(GroupWindow).GetMethod("OnMouseMove", Private).Invoke(window,
                new object[] { new MouseEventArgs(MouseButtons.Left, 1, x + 40, y, 0) });
            Require((bool)typeof(GroupWindow).GetField("moving", Private).GetValue(window), "Badge drag did not move.");
            window.Capture = false;
            SendMessage(window.Handle, 0x202, IntPtr.Zero, xy);
            Require(window.Bounds == bounds && menuField.GetValue(window) == null && !File.Exists(path),
                "Cancelled drag opened a menu or changed placement.");
            foreach (string choice in new[] { "星标", "自动" })
            {
                group.Locked = choice == "自动";
                SendMessage(window.Handle, 0x201, new IntPtr(1), xy);
                SendMessage(window.Handle, 0x202, IntPtr.Zero, xy);
                Application.DoEvents();
                var menu = (ContextMenuStrip)menuField.GetValue(window);
                Require(menu != null && menu.Visible && menu.Items.Count == 15, "Badge menu did not open.");
                var items = menu.Items.Cast<ToolStripMenuItem>().ToArray();
                Require(items.All(it => it.Image != null) && items.Single(it => it.Checked).Text ==
                    (group.Locked ? "星标" : "自动"), "Wrong icon previews or selection.");
                items.Single(it => it.Text == choice).PerformClick();
                menu.Close();
                var saved = file.Load();
                Require(saved.Groups[0].Symbol == (group.Locked ? "" : "star") &&
                    saved.Groups[0].AccentColor == "#338899" && saved.Groups[1].Symbol == "code" &&
                    window.Bounds == bounds, "Symbol did not persist independently.");
            }
            CheckGroupSelection(app, window, windows.Single(w => w.Group == other));
            var calls = new System.Collections.Generic.List<string>();
            using (var gate = new System.Threading.ManualResetEvent(false))
            using (var loader = new GroupIconLoader(delegate(string name, int pixels) {
                gate.WaitOne(2000);
                calls.Add(name);
                return name == "retry" && calls.Count == 1 ? null : new Bitmap(1, 1);
            }, 2))
            {
                loader.TryRequest(new WeakReference<GroupWindow>(window), "retry", 16);
                loader.TryRequest(new WeakReference<GroupWindow>(window), "next", 16);
                gate.Set();
                var watch = Stopwatch.StartNew();
                while ((int)typeof(GroupIconLoader).GetField("outstanding", Private).GetValue(loader) != 0 &&
                    watch.ElapsedMilliseconds < 3000) Application.DoEvents();
                Require(calls.SequenceEqual(new[] { "retry", "next", "retry" }) &&
                    (int)typeof(GroupIconLoader).GetField("outstanding", Private).GetValue(loader) == 0,
                    "Null Shell image should retry once behind other work without leaking a slot.");
            }
        }
    }

    private static void ClickGroup(GroupWindow window, Point point)
    {
        var packed = new IntPtr(point.X | (point.Y << 16));
        SendMessage(window.Handle, 0x201, new IntPtr(1), packed);
        SendMessage(window.Handle, 0x202, IntPtr.Zero, packed);
        typeof(GroupWindow).GetMethod("OnMouseLeave", Private).Invoke(window, new object[] { EventArgs.Empty });
    }

    private static void CheckGroupSelection(Organizer app, GroupWindow window, GroupWindow other)
    {
        window.Group.Paths.AddRange(new[] { @"\first", @"\second" });
        other.Group.Paths.Add(@"\third");
        var viewport = typeof(GroupWindow).GetMethod("ItemViewport", Private);
        var surface = typeof(GroupWindow).GetField("surface", Private).GetValue(window);
        var frame = (Bitmap)typeof(LayerSurface).GetField("bitmap", Private).GetValue(surface);
        foreach (bool list in new[] { false, true })
        {
            window.Group.ListDisplay = list;
            window.RefreshPanel();
            var view = (GroupViewport)viewport.Invoke(window, null);
            var first = view.Cell(0);
            var point = new Point(first.Right - 12, first.Top + first.Height / 2);
            var before = frame.GetPixel(point.X, point.Y);
            ClickGroup(window, point);
            var selected = frame.GetPixel(point.X, point.Y);
            Require(window.SelectedPath == @"\first" && before != selected, "Selection after mouse leave: " +
                window.SelectedPath + " list=" + list + " colors=" + before + " / " + selected);
            var next = view.Cell(1);
            var second = new Point(next.Left + 12, next.Top + next.Height / 2);
            typeof(GroupWindow).GetMethod("UpdateHover", Private).Invoke(window, new object[] { second });
            window.RefreshPanel();
            Require(window.SelectedPath == @"\first" && selected == frame.GetPixel(point.X, point.Y),
                "Hover or repaint replaced a clicked selection.");
            ClickGroup(window, second);
            Require(window.SelectedPath == @"\second" && frame.GetPixel(point.X, point.Y) == before,
                "Clicking another item did not move the selection.");
            window.Group.Paths.Reverse();
            window.RefreshPanel();
            Require(window.SelectedPath == @"\second" && selected == frame.GetPixel(point.X, point.Y),
                "Selection followed the old slot instead of the path.");
            window.Group.Paths.Reverse();
            window.Group.Paths[0] = Application.ExecutablePath;
            CheckPopup(window, point, null);
            CheckPopup(window, point, true);
            CheckPopup(window, point, false);
            Require(window.SelectedPath == Application.ExecutablePath, "Group selection lost on right click.");
            window.Group.Paths[0] = @"\first";
            ClickGroup(window, new Point(view.Area.Left + 15, view.Area.Bottom - 15));
            Require(window.SelectedPath == null, "Empty group space did not clear selection.");
        }
        var one = ((GroupViewport)viewport.Invoke(window, null)).Cell(0);
        var two = ((GroupViewport)viewport.Invoke(other, null)).Cell(0);
        ClickGroup(window, new Point(one.Left + 12, one.Top + 12));
        ClickGroup(other, new Point(two.Left + 12, two.Top + 12));
        Require(window.SelectedPath == null && other.SelectedPath == @"\third", "Selection remained in both groups.");
        using (var host = new Form())
        using (var layer = new DesktopLayerWindow(host.Handle, 48))
        {
            host.Show();
            layer.Show();
            layer.DesktopInput += delegate { app.ClearGroupSelection(); };
            var field = typeof(Organizer).GetField("desktopLayer", Private);
            field.SetValue(app, layer);
            var list = (ListView)layer.Controls[0];
            list.Items.Add("sample").Selected = true;
            Require(list.LabelEdit, "A second click on a selected desktop label cannot start a native edit.");
            ClickGroup(window, new Point(one.Left + 12, one.Top + 12));
            Require(list.SelectedItems.Count == 0 && window.SelectedPath != null, "Desktop selection remained active.");
            typeof(Control).GetMethod("OnMouseDown", Private).Invoke(list,
                new object[] { new MouseEventArgs(MouseButtons.Left, 1, 20, 20, 0) });
            Require(window.SelectedPath == null, "Desktop click did not clear the group selection.");
            field.SetValue(app, null);
        }
        ClickGroup(window, new Point(one.Left + 12, one.Top + 12));
        window.Group.Paths.RemoveAt(0);
        window.RefreshPanel();
        Require(window.SelectedPath == null, "Removed reference left a stale selection.");
    }

    private static void Pump(int milliseconds = 50)
    {
        var clock = Stopwatch.StartNew();
        do { Application.DoEvents(); System.Threading.Thread.Sleep(5); } while (clock.ElapsedMilliseconds < milliseconds);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowText(IntPtr window, string text);

    private static void CheckEditorContrast(IntPtr editor)
    {
        uint key, flags;
        byte alpha;
        Require(GetLayeredWindowAttributes(editor, out key, out alpha, out flags) && flags == 2 && alpha == 255,
            "Desktop wallpaper can bleed through the native rename control.");
        // The native selection and unselected text should keep their system colors.
        using (var image = new Bitmap(240, 100))
        {
            foreach (bool selected in new[] { true, false })
            {
                SendMessage(editor, 0xb1, IntPtr.Zero, selected ? new IntPtr(-1) : IntPtr.Zero);
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(Color.Magenta);
                    var dc = graphics.GetHdc();
                    try { SendMessage(editor, 0x0318, dc, new IntPtr(12)); } // WM_PRINTCLIENT
                    finally { graphics.ReleaseHdc(dc); }
                }
                int expected = (selected ? SystemColors.Highlight : SystemColors.WindowText).ToArgb();
                int pixels = 0;
                for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++)
                        if (image.GetPixel(x, y).ToArgb() == expected) pixels++;
                Require(pixels > (selected ? 20 : 0), "System edit colors missing, selected=" + selected);
            }
        }
    }

    private static void CheckRename(string folder)
    {
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, "one.v1.txt"), second = Path.Combine(folder, "two.txt");
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");
        var group = new Group { Name = "Rename" };
        group.Paths.AddRange(new[] { first, second });
        var data = new OrganizerData { Groups = { group } };
        var file = new DataFile(Path.Combine(folder, "layout.xml"));
        var rename = new ItemRename(first, "one.v1.txt");
        Require(rename.SelectionLength == 6 && rename.ChangesType(rename.Destination("one.pdf")), "Visible extension was selected.");
        Require(new ItemRename(first, "one.v1").Destination("new") == Path.Combine(folder, "new.txt"), "Hidden extension lost.");
        try { rename.Destination(@"..\escape"); throw new Exception("Accepted traversal."); } catch (IOException) { }
        try { rename.Commit(second, data, delegate { }); throw new Exception("Overwrote an existing item."); } catch (IOException) { }
        try { rename.Commit(rename.Destination("rollback.txt"), data, delegate { throw new IOException("full disk"); }); }
        catch (IOException error) { Require(error.Message == "full disk", "Unexpected save error."); }
        Require(File.ReadAllText(first) == "one" && File.ReadAllText(second) == "two" && group.Paths[0] == first,
            "Conflict or save failure did not restore the file and group.");
        string directory = Directory.CreateDirectory(Path.Combine(folder, "folder.v1")).FullName;
        var dir = new ItemRename(directory, "folder.v1");
        data.UnassignedPaths.Add(Path.Combine(directory, "child.txt"));
        dir.Commit(dir.Destination("folder2"), data, delegate { file.Save(data); });
        Require(dir.SelectionLength == 9 && file.Load().UnassignedPaths[0] == Path.Combine(folder, "folder2", "child.txt"),
            "Folder extension or child reference mismatch.");

        using (var app = new Organizer(null, data, null, true))
        using (var host = new Form { ClientSize = new Size(500, 360) })
        using (var layer = new DesktopLayerWindow(host.Handle, 48))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            typeof(Organizer).GetField("file", Private).SetValue(app, file);
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, layer);
            var window = ((System.Collections.Generic.List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app)).Single();
            layer.RenameItem = app.RenameItem;
            layer.GroupKey = keys => window.SelectedPath != null && window.HandleItemKey(keys);
            layer.DesktopInput += delegate { app.ClearGroupSelection(); };
            host.Show();
            layer.Size = host.ClientSize;
            Require(layer.Handle != IntPtr.Zero && layer.Controls[0].Handle != IntPtr.Zero,
                "Create the native desktop handles before the first group click.");
            layer.Show();
            host.Activate();
            Pump(120);
            var list = (ListView)layer.Controls[0];
            var view = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", Private).Invoke(window, null);
            var rect = (Rectangle)typeof(GroupWindow).GetMethod("LabelBounds", Private).Invoke(window, new object[] { view.Cell(0) });
            var label = new Point(rect.Left + rect.Width / 2, rect.Top + 3);
            var popup = typeof(GroupWindow).GetField("namePopup", Private);
            ClickGroup(window, label);
            Pump(SystemInformation.DoubleClickTime + 120);
            Require(window.SelectedPath == first && popup.GetValue(window) == null, "First click should only select.");
            Require(list.Focused, "Group selection did not focus the desktop keyboard target. Host=" + host.CanFocus +
                " layer=" + layer.CanFocus + " list=" + list.CanFocus + " parent=" + (GetParent(layer.Handle) == host.Handle));
            ClickGroup(window, label);
            Pump(SystemInformation.DoubleClickTime + 120);
            var form = (Form)popup.GetValue(window);
            Require(form != null, "Second group label click did not start editing.");
            var box = (TextBox)form.Controls[0];
            Require(box.SelectedText == "one.v1", "Group editor selected extension.");
            box.Text = "discard.txt";
            PostMessage(box.Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
            Pump();
            Require(popup.GetValue(window) == null && File.Exists(first), "Escape changed a group file.");
            SendMessage(list.Handle, 0x100, (IntPtr)Keys.Right, IntPtr.Zero);
            Require(window.SelectedPath == second, "Arrow key missed selected group.");
            SendMessage(list.Handle, 0x100, (IntPtr)Keys.F2, IntPtr.Zero);
            form = (Form)popup.GetValue(window);
            Require(form != null, "Group F2 did not start editing.");
            box = (TextBox)form.Controls[0];
            box.Text = "renamed.txt";
            PostMessage(box.Handle, 0x100, (IntPtr)Keys.Enter, IntPtr.Zero);
            Pump();
            string moved = Path.Combine(folder, "renamed.txt");
            Require(File.ReadAllText(moved) == "two" && window.SelectedPath == moved &&
                file.Load().Groups.Single().Paths.SequenceEqual(new[] { first, moved }), "Group reference or selection lost.");
            app.ClearGroupSelection();
            string loose = Path.Combine(folder, "loose.lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic link = shell.CreateShortcut(loose);
            link.TargetPath = first;
            link.Save();
            Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
            byte[] shortcutBytes = File.ReadAllBytes(loose);
            using (var shortcutMenu = ShellItemMenu.CreateSelection(layer.Handle, new[] { loose }, true))
            {
                Require(shortcutMenu != null, "No Shell shortcut menu.");
                var handle = (IntPtr)typeof(ShellItemMenu).GetField("popup", Private).GetValue(shortcutMenu);
                var isRename = typeof(ShellItemMenu).GetMethod("IsRename", Private);
                Require(Enumerable.Range(0, shortcutMenu.ItemCount).Select(i => GetMenuItemID(handle, i))
                    .Any(id => id > 0 && id <= 0x7fff && (bool)isRename.Invoke(shortcutMenu, new object[] { id })),
                    "The Shell rename command cannot reach inline editing.");
            }
            layer.SetItems(new[] { new DesktopView.DesktopItem { Name = "loose", Path = loose, Position = new Point(60, 40) } }, Point.Empty);
            host.Activate();
            Pump(100);
            list.Focus();
            Require(list.Focused, "Desktop list could not receive keyboard focus.");
            list.Items[0].Selected = list.Items[0].Focused = true;
            SendMessage(list.Handle, 0x100, (IntPtr)Keys.F2, IntPtr.Zero);
            Pump();
            var editor = SendMessage(list.Handle, 0x1018, IntPtr.Zero, IntPtr.Zero);
            Require(editor != IntPtr.Zero && layer.InputBusy, "F2 did not create the native label editor.");
            CheckEditorContrast(editor);
            SetWindowText(editor, "unused");
            PostMessage(editor, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
            Pump();
            Require(!layer.InputBusy && File.Exists(loose), "Native Escape changed the file.");
            var bounds = list.GetItemRect(0, ItemBoundsPortion.Label);
            CheckPopup(list, new Point(bounds.Left + bounds.Width / 2, bounds.Top + 4), false);
            Pump(SystemInformation.DoubleClickTime + 80);
            Require(!layer.InputBusy, "A two-button click started a delayed rename.");
            var pt = new IntPtr((bounds.Left + bounds.Width / 2) | ((bounds.Top + 4) << 16));
            PostMessage(list.Handle, 0x201, (IntPtr)1, pt);
            PostMessage(list.Handle, 0x202, IntPtr.Zero, pt);
            Pump(SystemInformation.DoubleClickTime + 220);
            editor = SendMessage(list.Handle, 0x1018, IntPtr.Zero, IntPtr.Zero);
            Require(editor != IntPtr.Zero && layer.InputBusy, "Selected desktop caption did not start native editing.");
            CheckEditorContrast(editor);
            SetWindowText(editor, "桌面改名");
            PostMessage(editor, 0x100, (IntPtr)Keys.Enter, IntPtr.Zero);
            Pump(140);
            Require(!layer.InputBusy && shortcutBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "桌面改名.lnk"))) &&
                File.ReadAllText(first) == "one" && list.Items[0].Text == "桌面改名",
                "Native label edit did not preserve shortcut contents, suffix and target.");
            string renamedLink = Path.Combine(folder, "桌面改名.lnk");
            app.AddPaths(group, new[] { renamedLink });
            Require(group.Paths.Contains(renamedLink) && list.Items.Count == 0,
                "Grouping immediately after rename left the shortcut on the desktop.");
            window.QueueVisibleIcons();
            var cache = (System.Collections.IDictionary)typeof(GroupWindow).GetField("icons", Private).GetValue(window);
            var wait = Stopwatch.StartNew();
            while (!cache.Contains(renamedLink) && wait.ElapsedMilliseconds < 3000) Pump();
            Require(cache.Contains(renamedLink), "Missing grouped shortcut fixture.");
            app.RemovePath(group, renamedLink);
            Require(!group.Paths.Contains(renamedLink) && !cache.Contains(renamedLink) && File.Exists(renamedLink),
                "Removed shortcut retained stale artwork in its former group.");
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, null);
        }
    }

    private static void CheckGroupIconRecovery()
    {
        using (var oldRead = new System.Threading.ManualResetEvent(false))
        using (var newRead = new System.Threading.ManualResetEvent(false))
        using (var app = new Organizer(null, new OrganizerData(), null, true))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            int reads = 0;
            app.GroupIcons.Dispose();
            typeof(Organizer).GetField("GroupIcons", Private).SetValue(app, new GroupIconLoader((path, pixels) => {
                int read = System.Threading.Interlocked.Increment(ref reads);
                if (read == 1) return null;
                if (read == 3) oldRead.WaitOne(4000);
                if (read == 4) newRead.WaitOne(4000);
                return new Bitmap(pixels, pixels);
            }));
            var group = new Group { Id = "retry", Name = "Retry" };
            group.Paths.Add(Application.ExecutablePath);
            using (var window = new GroupWindow(app, new PlacedGroup { Group = group, Icon = 32,
                Display = new Display { Dpi = 96 }, Bounds = new Rectangle(0, 0, 360, 250) }))
            {
                window.Show();
                window.QueueVisibleIcons();
                Pump(300);
                for (int i = 0; i < 10; i++) window.RefreshPanel();
                Pump(100);
                Require(reads == 1, "Repainting retried a failed Shell read without delay.");
                Pump(2200);
                var cache = (System.Collections.IDictionary)typeof(GroupWindow).GetField("icons", Private).GetValue(window);
                Require(reads == 2 && cache.Contains(Application.ExecutablePath),
                    "Visible group icon did not recover after a transient Shell failure.");
                string samePath = Application.ExecutablePath + ".lnk";
                group.Paths.Add(samePath);
                window.QueueVisibleIcons();
                group.Paths.Remove(samePath);
                window.DiscardRemovedIcons();
                group.Paths.Add(samePath);
                window.QueueVisibleIcons();
                oldRead.Set();
                var outstanding = typeof(GroupIconLoader).GetField("outstanding", Private);
                var wait = Stopwatch.StartNew();
                while ((int)outstanding.GetValue(app.GroupIcons) > 1 && wait.ElapsedMilliseconds < 2000) Pump();
                bool rejected = (int)outstanding.GetValue(app.GroupIcons) == 1 && !cache.Contains(samePath);
                newRead.Set();
                while (!cache.Contains(samePath) && wait.ElapsedMilliseconds < 3500) Pump();
                Require(rejected && reads == 4 && cache.Contains(samePath),
                    "Removing and re-adding the same path accepted an obsolete icon request.");
            }
        }
    }

    private static void CheckIconRefreshDuringRead()
    {
        using (var release = new System.Threading.ManualResetEvent(false))
        using (var app = new Organizer(null, new OrganizerData(), null, true))
        using (var host = new Form())
        using (var layer = new DesktopLayerWindow(host.Handle, 48))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            int reads = 0;
            var loader = typeof(Organizer).GetField("desktopIcons", Private);
            ((GroupIconLoader)loader.GetValue(app)).Dispose();
            loader.SetValue(app, new GroupIconLoader((path, pixels) => {
                int number = System.Threading.Interlocked.Increment(ref reads);
                if (number == 1) release.WaitOne(3000);
                return number == 1 ? null : new Bitmap(pixels, pixels);
            }));
            host.Show();
            layer.Size = host.ClientSize;
            Require(layer.Handle != IntPtr.Zero && layer.Controls[0].Handle != IntPtr.Zero, "Missing desktop test handles.");
            layer.Show();
            string shortcut = Application.ExecutablePath + ".lnk";
            layer.SetItems(new[] { new DesktopView.DesktopItem { Name = "Test", Path = shortcut } }, Point.Empty);
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, layer);
            Action load = () => typeof(Organizer).GetMethod("LoadDesktopLayerImages", Private).Invoke(app, new object[] { layer });
            layer.RefreshRequested += load;
            load();
            var list = (ListView)layer.Controls[0];
            typeof(Control).GetMethod("OnKeyDown", Private).Invoke(list, new object[] { new KeyEventArgs(Keys.F5) });
            release.Set();
            var wait = Stopwatch.StartNew();
            while (list.Items[0].ImageIndex == 0 && wait.ElapsedMilliseconds < 1500) Pump();
            Require(reads == 2 && list.Items[0].ImageIndex > 0,
                "An older failed icon read swallowed an F5 refresh for the same desktop path.");
            var row = list.Items[0];
            row.Selected = true;
            app.RefreshShortcutImages(new[] { shortcut });
            Pump(250);
            Require(reads == 3 && row == list.Items[0] && row.Selected && row.ImageIndex > 0,
                "Refreshing desktop artwork rebuilt the row, lost selection or skipped the read.");
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, null);
        }
    }

    private static void CheckMissingShortcut(string folder)
    {
        Directory.CreateDirectory(folder);
        string link = Path.Combine(folder, "missing.lnk");
        using (var app = new Organizer(null, new OrganizerData(), null, true))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            int reads = 0;
            app.GroupIcons.Dispose();
            typeof(Organizer).GetField("GroupIcons", Private).SetValue(app, new GroupIconLoader((path, pixels) => {
                System.Threading.Interlocked.Increment(ref reads);
                return File.Exists(path) ? new Bitmap(pixels, pixels) : null;
            }));
            var group = new Group { Id = "missing", Name = "Missing" };
            group.Paths.Add(link);
            using (var window = new GroupWindow(app, new PlacedGroup { Group = group, Icon = 32,
                Display = new Display { Dpi = 96 }, Bounds = new Rectangle(0, 0, 360, 250) }))
            {
                window.Show();
                window.QueueVisibleIcons();
                Pump(2200);
                var retry = (Timer)typeof(GroupWindow).GetField("iconRetry", Private).GetValue(window);
                Require(reads == 2 && !retry.Enabled, "A permanently missing shortcut keeps scheduling Shell reads.");
                window.RetryFailedIcons();
                Pump(200);
                Require(reads == 3 && !retry.Enabled, "F5 should retry a missing item without restarting a polling loop.");
                var windows = (System.Collections.Generic.List<GroupWindow>)typeof(Organizer).GetField("windows", Private).GetValue(app);
                windows.Add(window);
                var cache = (System.Collections.IDictionary)typeof(GroupWindow).GetField("icons", Private).GetValue(window);
                using (var changes = new DesktopShortcutChanges(new[] { folder, Path.Combine(folder, "not-a-directory") }))
                {
                    File.WriteAllText(link, "restored");
                    WaitForShortcutChange(app, changes, link);
                    Require(reads == 4 && cache.Contains(link), "A restored desktop shortcut did not load automatically.");
                    object original = cache[link];
                    File.WriteAllText(link, "changed");
                    File.AppendAllText(link, " twice");
                    File.WriteAllText(Path.Combine(folder, "ignored.txt"), "no icon change");
                    WaitForShortcutChange(app, changes, link);
                    Require(reads == 5 && cache[link] != original && changes.TakeReady() == null,
                        "An in-place shortcut change kept old artwork or caused duplicate reads.");
                    string staging = Path.Combine(folder, "install.tmp");
                    File.WriteAllText(staging, "replaced");
                    File.Replace(staging, link, null);
                    WaitForShortcutChange(app, changes, link);
                    Require(reads == 6, "Atomic shortcut replacement never refreshed its artwork.");
                }
                windows.Remove(window);
            }
        }
    }

    private static void WaitForShortcutChange(Organizer app, DesktopShortcutChanges changes, string expected)
    {
        var wait = Stopwatch.StartNew();
        string[] paths;
        while ((paths = changes.TakeReady()) == null && wait.ElapsedMilliseconds < 3000) Pump();
        Require(paths != null && paths.SequenceEqual(new[] { expected }), "Incorrect desktop shortcut change batch.");
        app.RefreshShortcutImages(paths);
        Pump(300);
    }

    private static long CheckBatchLoading()
    {
        using (var app = new Organizer(null, new OrganizerData(), null, true))
        using (var host = new Form())
        using (var layer = new DesktopLayerWindow(host.Handle, 48))
        {
            ((Timer)typeof(Organizer).GetField("timer", Private).GetValue(app)).Stop();
            var group = new Group { Id = "test", Name = "Test" };
            group.Paths.Add(Application.ExecutablePath);
            using (var window = new GroupWindow(app, new PlacedGroup { Group = group, Icon = 32,
                Display = new Display { Dpi = 96 }, Bounds = new Rectangle(0, 0, 360, 250) }))
            {
                window.Show();
                foreach (bool list in new[] { true, false })
                {
                    group.ListDisplay = list;
                    window.RefreshPanel();
                    var layout = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", Private).Invoke(window, null);
                    var icon = layout.Cell(0);
                    var point = new Point(icon.Left + icon.Width / 2, icon.Top + icon.Height / 2);
                    var hover = typeof(GroupWindow).GetMethod("UpdateHover", Private);
                    hover.Invoke(window, new object[] { new Point(22, 20) });
                    Require(window.Cursor == Cursors.Hand, "Badge should keep its button cursor.");
                    hover.Invoke(window, new object[] { point });
                    Require(layout.Hit(point) == 0 && window.Cursor == Cursors.Default, "Item should use Explorer arrow.");
                }
                var viewport = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", Private).Invoke(window, null);
                var cell = viewport.Cell(0);
                CheckPopup(window, new Point(cell.Left + 10, cell.Top + 10), null);
                RightClick(window, new Point(35, 20), new Point(35, 20));
                var menu = (ContextMenuStrip)typeof(GroupWindow).GetField("menu", Private).GetValue(window);
                Require(menu.Visible && menu.Items[0].Text.Contains("移除") &&
                    menu.Items.Cast<ToolStripItem>().Any(it => it.Text == "重命名分组…"), "Group management menu missing.");
                menu.Close();
            }
            host.Show();
            layer.Show();
            var files = Directory.GetFiles(Environment.SystemDirectory, "*.txt").Concat(
                Directory.GetFiles(Environment.SystemDirectory, "*.dll")).Take(55).ToArray();
            Require(files.Length == 55, "Missing icon fixture files.");
            layer.SetItems(files.Select(path => new DesktopView.DesktopItem { Path = path, Name = Path.GetFileName(path) }).ToArray(),
                Point.Empty);
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, layer);
            var timer = Stopwatch.StartNew();
            typeof(Organizer).GetMethod("LoadDesktopLayerImages", Private).Invoke(app, new object[] { layer });
            while (layer.MissingImages().Length > 0 && timer.ElapsedMilliseconds < 10000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            Require(layer.MissingImages().Length == 0 && ((ListView)layer.Controls[0]).Items.Cast<ListViewItem>()
                .All(item => item.ImageIndex > 0), "Image loading stalled without another desktop scan.");
            typeof(Organizer).GetField("desktopLayer", Private).SetValue(app, null);
            return timer.ElapsedMilliseconds;
        }
    }

    private static Bitmap SolidBitmap(Color color)
    {
        var bitmap = new Bitmap(1, 1);
        bitmap.SetPixel(0, 0, color);
        return bitmap;
    }

    private static int PaintBackground(DesktopLayerWindow layer)
    {
        using (var bitmap = new Bitmap(layer.Width, layer.Height))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var dc = graphics.GetHdc();
            try { SendMessage(layer.Handle, 0x0318, dc, IntPtr.Zero); }
            finally { graphics.ReleaseHdc(dc); }
            return bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).ToArgb();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
