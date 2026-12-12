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

    [STAThread]
    private static int Main(string[] args)
    {
        string report = Path.Combine(args[0], args[1] + ".txt");
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            CheckWallpaperCopy();
            CheckLayer();
            CheckBadge(report + ".xml");
            var elapsed = CheckBatchLoading();
            File.WriteAllText(report, "PASS desktop, marquee, DPI, wallpaper, shell activation targets, Recycle Bin, multi-item menus, offscreen recovery, selection and focus, keyboard, group actions, persistent group selection, badge save/reset, corners, arrow cursor, icon retry. 55 fixture images in " + elapsed + " ms");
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

    private static void CheckLayer()
    {
        const string computer = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string recycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        using (var host = new Form {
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
            var selectionStyles = new IntPtr(0x4020);
            SendMessage(original.Handle, 0x1036, selectionStyles, selectionStyles);
            var sourceSpacing = new IntPtr(95 | (129 << 16));
            SendMessage(original.Handle, 0x1035, IntPtr.Zero, sourceSpacing);
            var areaOnScreen = host.RectangleToScreen(host.ClientRectangle);
            var desktop = new[] {
                new DesktopView.DesktopItem { Name = "Same", Path = @"C:\Desktop\Same.lnk", Position = new Point(25, 35) },
                new DesktopView.DesktopItem { Name = "Same", Path = @"C:\Users\Public\Desktop\Same.lnk", Position = new Point(140, 35) },
                new DesktopView.DesktopItem { Name = "Recycle Bin", ShellParsingName = recycleBin, Position = new Point(245, 35) }
            };
            var loose = DesktopLayerWindow.LooseItems(desktop, new[] { @"c:\desktop\SAME.lnk" });
            Require(DesktopLayerWindow.UseCommonMenu(desktop.Take(1).ToArray(), Keys.None) &&
                DesktopLayerWindow.UseCommonMenu(desktop.Take(2).ToArray(), Keys.None) &&
                !DesktopLayerWindow.UseCommonMenu(desktop.Take(1).ToArray(), Keys.Shift) &&
                !DesktopLayerWindow.UseCommonMenu(desktop.Skip(2).ToArray(), Keys.None) &&
                !DesktopLayerWindow.UseCommonMenu(desktop, Keys.None) &&
                !DesktopLayerWindow.UseCommonMenu(new DesktopView.DesktopItem[0], Keys.None),
                "File, extended, mixed or virtual menu routing changed.");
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
                contextRequest.SetValue(list, new Func<IntPtr, bool>(value => {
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
                }
                finally { contextRequest.SetValue(list, previousRequest); }
                list.SelectedItems.Clear();
                const long requiredStyles = 0x00010000 | 0x00400000 | 0x00800000 | 0x4020;
                Require(list.MultiSelect && (SendMessage(list.Handle, 0x1037, IntPtr.Zero, IntPtr.Zero).ToInt64() &
                    requiredStyles) == requiredStyles, "Native list-view marquee styles missing.");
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
                foreach (var p in new[] { new Point(cell.Left + 10, cell.Top + 10), new Point(35, 20) })
                {
                    typeof(GroupWindow).GetMethod("OnMouseUp", Private).Invoke(window,
                        new object[] { new MouseEventArgs(MouseButtons.Right, 1, p.X, p.Y, 0) });
                    var menu = (ContextMenuStrip)typeof(GroupWindow).GetField("menu", Private).GetValue(window);
                    Require((menu.Items[0].Text == "打开") == cell.Contains(p) &&
                        menu.Items.Cast<ToolStripItem>().Any(it => it.Text == "重命名分组…"), "Group menu used wrong target.");
                    menu.Close();
                }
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
