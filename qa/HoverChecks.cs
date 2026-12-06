using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class HoverChecks
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint parameter, uint unused, out int value, uint flags);
    private static readonly List<string> checks = new List<string>();
    private static readonly PointerFilter pointer = new PointerFilter();

    internal static void Run(Form form, ScrollableControl gallery, OrganizerData data, List<string> launches, string output)
    {
        Application.AddMessageFilter(pointer);
        try
        {
            int launchesBefore = launches.Count;
            var group = data.Groups.Single(g => g.Name == "我的应用");
            int effects;
            bool animated = !SystemInformation.HighContrast && SystemParametersInfo(0x1042, 0, out effects, 0) && effects != 0;
            CheckPalette();
            int fallbackTicks = 0;
            using (var fade = new ItemHover(delegate { fallbackTicks++; }))
            {
                fade.Change(true, false);
                FrameQa.Pump(180);
                Check(fade.Strength == 1 && fallbackTicks == 0, "Static fallback gives immediate feedback without scheduling frames");
                fade.Change(false);
                Check(fade.Strength == 0, "Clearing the static hover restores its resting state");
                if (animated)
                {
                    fade.Change(true);
                    FrameQa.Pump(240);
                    int completed = fallbackTicks;
                    FrameQa.Pump(120);
                    Check(fade.Strength == 1 && completed > 0 && fallbackTicks == completed,
                        "A settled hover stops scheduling frames while the pointer is still");
                }
            }
            using (var g = form.CreateGraphics())
                checks.Add("Environment: DPI=" + g.DpiX + ", client animation=" + animated + ", collection entries=" + group.Paths.Count);
            var nodes = Children(gallery).Where(n => n.DefaultAction == "打开" && n.Description == group.Name).Take(2).ToArray();
            var first = gallery.RectangleToClient(nodes[0].Bounds);
            var second = gallery.RectangleToClient(nodes[1].Bounds);
            CheckGalleryIconArrival(form, gallery, nodes[0], first);
            CheckMotion("Gallery", gallery, first, second, Center(first), Center(second), animated,
                () => InteractionChecks.Capture(form, Path.Combine(output, "hover-gallery.png")));
            var galleryPoint = Center(gallery.RectangleToClient(Children(gallery).Where(n => n.DefaultAction == "打开").ElementAt(7).Bounds));
            Move(gallery, galleryPoint);
            FrameQa.SendMessage(gallery.Handle, 0x20a, new IntPtr(-120 << 16), Pack(gallery.PointToScreen(galleryPoint)));
            FrameQa.Pump(200);
            Check(gallery.AutoScrollPosition.Y < 0, "Gallery wheel changes the viewport");
            CheckCurrentTarget("gallery scroll", gallery, galleryPoint);
            gallery.AutoScrollPosition = Point.Empty;
            FrameQa.Pump(80);
            Move(gallery, Center(first));
            Button(form, "首页").PerformClick();
            Check(!gallery.Visible, "Navigation hides the gallery");
            FrameQa.Pump(80);
            Button(form, "格子管理").PerformClick();
            FrameQa.Pump(180);
            CheckCurrentTarget("gallery navigation", gallery, gallery.PointToClient(Control.MousePosition));

            // This organizer owns a disposable copy, so the actual view-mode buttons can write their preference.
            var copy = new Group { Name = group.Name, Paths = new List<string>(group.Paths),
                AccentColor = group.AccentColor, Symbol = group.Symbol };
            var clone = new OrganizerData { Groups = { copy } };
            using (var ctx = new Organizer(null, clone, null, true))
            using (var collection = FrameQa.Create(ctx, clone, () => new DesktopView.DesktopItem[0]))
            {
                collection.StartPosition = FormStartPosition.Manual;
                collection.Bounds = form.Bounds;
                collection.Show();
                collection.Activate();
                Button(collection, "格子管理").PerformClick();
                var canvas = FrameQa.Children(collection).Single(c => c.AccessibleName == "全部格子和项目");
                Children(canvas).Single(n => n.DefaultAction == "编辑").DoDefaultAction();
                var list = FrameQa.Children(collection).OfType<ListView>().Single(c => c.Visible);
                FrameQa.Pump(750);
                Check(list.Items.Count == group.Paths.Count && list.View == View.LargeIcon, "Collection opens the original icon inventory");
                CheckList(collection, list, animated, output);
                SelectTwo(collection, list);
                var selected = list.SelectedIndices.Cast<int>().OrderBy(i => i).ToArray();
                Check(selected.SequenceEqual(new[] { 2, 3 }), "Two native Ctrl-clicks select only their target items");
                Move(list, Center(list.Items[0].GetBounds(ItemBoundsPortion.Icon)));
                FrameQa.Pump(160);
                Leave(list);
                Check(selected.SequenceEqual(list.SelectedIndices.Cast<int>().OrderBy(i => i)), "Hover and leave preserve Ctrl-selection");

                var point = Center(list.Items[4].GetBounds(ItemBoundsPortion.Icon));
                var pointerOnScreen = list.PointToScreen(point);
                Move(list, point);
                var search = FrameQa.Children(collection).OfType<TextBox>().Single(t => t.Visible);
                search.Text = "Microsoft Edge";
                FrameQa.Pump(180);
                Check(list.Items.Count == 1, "Search leaves one visible result");
                CheckCurrentTarget("collection filter", list, list.PointToClient(pointerOnScreen));
                search.Clear();
                FrameQa.Pump(100);
                point = Center(list.Items[1].GetBounds(ItemBoundsPortion.Icon));
                pointerOnScreen = list.PointToScreen(point);
                Move(list, point);
                Button(collection, "列表显示模式").PerformClick();
                FrameQa.Pump(180);
                Check(list.View == View.Details, "Native mode button opens Details");
                CheckCurrentTarget("icon to list mode", list, list.PointToClient(pointerOnScreen));
                CheckList(collection, list, animated, output);

                point = Center(list.Items[2].GetBounds(ItemBoundsPortion.Icon));
                Move(list, point);
                FrameQa.SendMessage(list.Handle, 0x20a, new IntPtr(-120 << 16), Pack(list.PointToScreen(point)));
                FrameQa.Pump(240);
                Check(list.TopItem != null && list.TopItem.Index > 0, "Details wheel moves the first visible row");
                CheckCurrentTarget("collection wheel", list, point);
                list.EnsureVisible(0);
                FrameQa.Pump(100);
                Move(list, Center(list.Items[0].GetBounds(ItemBoundsPortion.Icon)));
                Button(collection, "首页").PerformClick();
                Check(!list.Visible, "Navigation hides the collection");
                FrameQa.Pump(80);
                Button(collection, "格子管理").PerformClick();
                Children(canvas).Single(n => n.DefaultAction == "编辑").DoDefaultAction();
                FrameQa.Pump(180);
                CheckCurrentTarget("collection navigation", list, list.PointToClient(Control.MousePosition));
                CheckDesktop(ctx, copy, animated, output);
            }
            Check(launches.Count == launchesBefore, "Hover, scroll, filter, mode switching and Ctrl-click do not launch any item");
        }
        finally
        {
            Application.RemoveMessageFilter(pointer);
            File.WriteAllLines(Path.Combine(output, "hover-results.txt"), checks);
        }
        if (checks.Any(s => s.StartsWith("FAIL "))) throw new InvalidOperationException("Hover regression: see hover-results.txt");
    }

    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void CheckGalleryIconArrival(Form form, Control gallery, AccessibleObject row, Rectangle bounds)
    {
        Leave(gallery);
        var entry = row.GetType().GetField("entry", PrivateInstance).GetValue(row);
        var icon = entry.GetType().GetField("Icon");
        int original = (int)icon.GetValue(entry);
        var before = Capture(gallery);
        var waiting = (System.Collections.IDictionary)form.GetType().GetField("waitingIcons", PrivateInstance).GetValue(form);
        var requests = (System.Collections.IList)Activator.CreateInstance(waiting.GetType().GetGenericArguments()[1]);
        requests.Add(entry);
        string key = "qa-icon-" + Guid.NewGuid().ToString("N");
        waiting.Add(key, requests);
        try
        {
            using (var bitmap = new Bitmap(24, 24))
            using (var bytes = new MemoryStream())
            {
                using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.Magenta);
                bitmap.Save(bytes, ImageFormat.Png);
                form.GetType().GetMethod("CompleteCatalogIcon", PrivateInstance).Invoke(form, new object[] { key, bytes.ToArray() });
            }
            var after = Capture(gallery);
            int pixel = (bounds.Top + bounds.Height / 2) * after.Width + bounds.Left + bounds.Height / 2;
            Check(before.Pixels[pixel] != after.Pixels[pixel] && (after.Pixels[pixel] & 0xffffff) == 0xff00ff,
                "A newly loaded icon reaches an already painted gallery row");
        }
        finally
        {
            icon.SetValue(entry, original);
            gallery.GetType().GetMethod("ChangedIcon", PrivateInstance).Invoke(gallery, new[] { entry });
        }
    }

    private static void CheckDesktop(Organizer ctx, Group group, bool animated, string output)
    {
        var display = Platform.ReadTopology().Displays[0];
        var placement = new PlacedGroup { Group = group, Display = display, Icon = 40,
            Bounds = new Rectangle(display.Work.Left + 40, display.Work.Top + 40, display.Pixels(380), display.Pixels(270)) };
        group.ListDisplay = false;
        using (var window = new GroupWindow(ctx, placement))
        {
            window.Show();
            window.RefreshPanel();
            FrameQa.Pump(220);
            Check(window.HasPresentedLayer, "Desktop group presented its native per-pixel layer");
            CheckIconAspect(window, group.Paths[0]);
            foreach (bool listMode in new[] { false, true })
            {
                group.ListDisplay = listMode;
                window.RefreshPanel();
                var viewport = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", PrivateInstance).Invoke(window, null);
                string label = listMode ? "Desktop-list" : "Desktop-icons";
                var first = viewport.Cell(0);
                var second = viewport.Cell(1);
                CheckMotion(label, window, first, second, Center(first), Center(second),
                    animated && (long)window.Width * window.Height <= 320000,
                    () => DesktopLayer(window).Save(Path.Combine(output, "hover-" + label + ".png"), ImageFormat.Png), !listMode);
            }
            var desktopFade = (ItemHover)typeof(GroupWindow).GetField("hoverFade", PrivateInstance).GetValue(window);
            var scrollView = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", PrivateInstance).Invoke(window, null);
            Move(window, Center(scrollView.Cell(0)));
            FrameQa.SendMessage(window.Handle, 0x20a, new IntPtr(-120 << 16), Pack(window.PointToScreen(Center(scrollView.Cell(0)))));
            Move(window, Center(scrollView.Cell(1)));
            Check(desktopFade.Strength == 1, "Desktop wheel scrolling paints the new hover without starting an extra fade");
            Move(window, new Point(display.Pixels(60), display.Pixels(65)));
            window.Hide();
            window.Show();
            FrameQa.Pump(200);
            CheckCurrentTarget("desktop hide/show", window, window.PointToClient(Control.MousePosition));
            window.Size = new Size(800, 510);
            window.RefreshPanel();
            var largeView = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", PrivateInstance).Invoke(window, null);
            Leave(window);
            Move(window, Center(largeView.Cell(0)));
            Check(desktopFade.Strength == 1, "Large desktop surfaces present the complete hover immediately");
        }
    }

    // UpdateLayeredWindow presents this DIB directly. PrintWindow cannot capture a layered window's client.
    private static Bitmap DesktopLayer(GroupWindow window)
    {
        var layer = typeof(GroupWindow).GetField("surface", PrivateInstance).GetValue(window);
        if (!window.HasPresentedLayer || layer == null) throw new InvalidOperationException("No presented desktop group layer");
        return (Bitmap)typeof(LayerSurface).GetField("bitmap", PrivateInstance).GetValue(layer);
    }

    private static void CheckIconAspect(GroupWindow window, string path)
    {
        var cache = (Dictionary<string, Bitmap>)typeof(GroupWindow).GetField("icons", PrivateInstance).GetValue(window);
        Bitmap original;
        bool cached = cache.TryGetValue(path, out original);
        using (var wide = new Bitmap(40, 20))
        using (var brush = Graphics.FromImage(wide))
        {
            brush.Clear(Color.Magenta);
            cache[path] = wide;
            try
            {
                window.RefreshPanel();
                var viewport = (GroupViewport)typeof(GroupWindow).GetMethod("ItemViewport", PrivateInstance).Invoke(window, null);
                var first = viewport.Cell(0);
                var pixels = DesktopLayer(window);
                int x0 = first.Right, x1 = first.Left, y0 = first.Bottom, y1 = first.Top;
                for (int y = first.Top; y < first.Bottom; y++)
                    for (int x = first.Left; x < first.Right; x++)
                    {
                        Color p = pixels.GetPixel(x, y);
                        if (p.R < 240 || p.G > 16 || p.B < 240) continue;
                        x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                        y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                    }
                int w = x1 - x0 + 1, h = y1 - y0 + 1;
                Check(w > 0 && h > 0 && Math.Abs(w - 2 * h) <= 3,
                    "Desktop artwork retains its 2:1 aspect inside the square slot (" + w + "x" + h + ")");
            }
            finally
            {
                if (cached) cache[path] = original; else cache.Remove(path);
                window.RefreshPanel();
            }
        }
    }

    private static void CheckList(Form form, ListView list, bool animated, string output)
    {
        var first = list.Items[0];
        var second = list.Items[1];
        var name = list.View.ToString();
        var selected = list.SelectedIndices.Cast<int>().ToArray();
        CheckMotion(name, list, first.Bounds, second.Bounds,
            Center(first.GetBounds(ItemBoundsPortion.Icon)), Center(second.GetBounds(ItemBoundsPortion.Icon)), animated,
            () => InteractionChecks.Capture(form, Path.Combine(output, "hover-" + name + ".png")), list.View == View.LargeIcon);
        Check(selected.SequenceEqual(list.SelectedIndices.Cast<int>()), name + " hovering does not select an item");
        if (list.View == View.LargeIcon)
        {
            string original = first.Text;
            try
            {
                first.Text = "一个需要换行的较长应用程序名称 Windows Application";
                FrameQa.Pump(90);
                Rectangle caption = first.GetBounds(ItemBoundsPortion.Label), icon = first.GetBounds(ItemBoundsPortion.Icon);
                Move(list, Center(icon));
                WaitForFade(list);
                var square = (Rectangle)list.GetType().GetMethod("HighlightBounds", PrivateInstance).Invoke(list, new object[] { first });
                var hoveredCaption = first.GetBounds(ItemBoundsPortion.Label);
                Check(caption.Height >= 2 * list.Font.Height && list.ClientRectangle.Contains(caption) &&
                    list.ClientRectangle.Contains(square) && caption == hoveredCaption &&
                    icon == first.GetBounds(ItemBoundsPortion.Icon), "First-row square " + square +
                    " preserves the wrapped native label (" + caption + " to " + hoveredCaption + ") and icon bounds");
            }
            finally { Leave(list); first.Text = original; }
        }
    }

    private static void SelectTwo(Form form, ListView list)
    {
        var original = form.Location;
        var fixedPointer = Control.MousePosition;
        foreach (int index in new[] { 2, 3 })
        {
            var target = list.PointToScreen(Center(list.Items[index].GetBounds(ItemBoundsPortion.Icon)));
            form.Location = new Point(form.Left + fixedPointer.X - target.X, form.Top + fixedPointer.Y - target.Y);
            FrameQa.Pump(60);
            InteractionChecks.LocalRowClick(list, fixedPointer, true);
        }
        form.Location = original;
        FrameQa.Pump(80);
        Leave(list);
    }

    // Accept a cleared hover, or a new hover over the item actually under the stationary pointer.
    private static void CheckCurrentTarget(string name, Control control, Point pointer)
    {
        WaitForFade(control);
        var observed = Capture(control);
        Leave(control);
        FrameQa.Pump(170);
        var neutral = Capture(control);
        Move(control, pointer);
        FrameQa.Pump(170);
        WaitForFade(control);
        var underPointer = Capture(control);
        var area = control.ClientRectangle;
        int fromNeutral = Changed(observed, neutral, area);
        int fromPointer = Changed(observed, underPointer, area);
        Check(Math.Min(fromNeutral, fromPointer) <= 8, name + " leaves no stale hover pixels; neutral=" + fromNeutral + ", re-hit=" + fromPointer);
        Leave(control);
    }

    private static void WaitForFade(Control control)
    {
        var fade = (ItemHover)control.GetType().GetField("hoverFade", PrivateInstance).GetValue(control);
        var elapsed = Stopwatch.StartNew();
        while (fade.Strength > 0 && fade.Strength < 1 && elapsed.ElapsedMilliseconds < 600) FrameQa.Pump(12);
    }

    private static void CheckMotion(string label, Control control, Rectangle first, Rectangle second,
        Point firstHit, Point secondHit, bool animated, Action screenshot, bool square = false)
    {
        Leave(control);
        FrameQa.Pump(200);
        var rest = Capture(control);
        Move(control, firstHit);
        var early = Capture(control);
        FrameQa.Pump(39);
        var middle = Capture(control);
        FrameQa.Pump(160);
        WaitForFade(control);
        var settled = Capture(control);
        screenshot();
        int pixels = Changed(rest, settled, first);
        Check(pixels >= 40, label + " first hover paints its target (" + pixels + " changed pixels)");
        Rectangle region = square && control is ListView ? control.ClientRectangle : first;
        var outline = ChangedBounds(rest, settled, region);
        Check(square ? Math.Abs(outline.Width - outline.Height) <= 2 && outline.Width >= 20 :
            outline.Width >= 2 * outline.Height, label + " painted hover shape " + outline.Size);
        Check(Changed(rest, early, first) >= 24, label + " gives feedback on the first mouse message");
        if (animated)
        {
            int distinct = Math.Max(Math.Min(Changed(rest, early, first), Changed(early, settled, first)),
                Math.Min(Changed(rest, middle, first), Changed(middle, settled, first)));
            Check(distinct >= 24, label + " paints intermediate and settled frames (" + distinct + " pixels)");
        }
        else Check(Changed(early, settled, first) <= 8, label + " applies the static hover in one frame");
        Move(control, secondHit);
        FrameQa.Pump(200);
        WaitForFade(control);
        var moved = Capture(control);
        int old = Changed(rest, moved, first), next = Changed(rest, moved, second);
        Check(old <= 8 && next >= 40, label + " transfers the highlight to the next item (old=" + old + ", new=" + next + ")");
        Leave(control);
        FrameQa.Pump(170);
        var left = Capture(control);
        int residue = Changed(rest, left, Rectangle.Union(first, second));
        Check(residue <= 8, label + " leave restores the resting pixels (residue=" + residue + ")");
    }

    private sealed class Frame
    {
        internal int Width, Height;
        internal int[] Pixels;
    }

    private static Rectangle ChangedBounds(Frame a, Frame b, Rectangle area)
    {
        area.Intersect(new Rectangle(0, 0, a.Width, a.Height));
        int left = area.Right, top = area.Bottom, right = area.Left, bottom = area.Top;
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                if (((a.Pixels[y * a.Width + x] ^ b.Pixels[y * a.Width + x]) & 0xffffff) != 0)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x + 1);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
                }
        return right <= left ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static void CheckPalette()
    {
        var box = new Rectangle(4, 4, 40, 40);
        foreach (bool glass in new[] { false, true })
        using (var bitmap = new Bitmap(48, 48))
        using (var g = Graphics.FromImage(bitmap))
        {
            var background = glass ? Color.FromArgb(48, 60, 75) : Color.FromArgb(239, 244, 249);
            g.Clear(background);
            ItemHover.Paint(g, box, 1, 1, glass, false, false);
            int border = Math.Abs(bitmap.GetPixel(box.Left + 1, 24).R - background.R);
            int fill = Math.Abs(bitmap.GetPixel(24, 24).R - background.R);
            Check(border >= 8 && border <= 65 && fill > 0 && fill <= 18,
                (glass ? "Glass" : "Paper") + " settled border and fill remain subdued (red deltas " + border + ", " + fill + ")");
            foreach (bool selected in new[] { false, true })
            {
                g.Clear(background);
                ItemHover.Paint(g, box, 1, 1, glass, selected, true);
                Color ink = selected ? SystemColors.HighlightText : SystemColors.Highlight;
                Check(bitmap.GetPixel(box.Left + 2, 24).ToArgb() == ink.ToArgb() &&
                    bitmap.GetPixel(24, 24).ToArgb() == background.ToArgb(),
                    "High-contrast outline uses the system " + (selected ? "selection text" : "highlight") + " color");
            }
        }
    }

    private static Frame Capture(Control control)
    {
        var desktop = control as GroupWindow;
        if (desktop != null) return ReadFrame(DesktopLayer(desktop));
        using (var bitmap = new Bitmap(control.ClientSize.Width, control.ClientSize.Height, PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(bitmap))
            {
                var dc = g.GetHdc();
                try { if (!PrintWindow(control.Handle, dc, 3)) throw new InvalidOperationException("PrintWindow failed"); }
                finally { g.ReleaseHdc(dc); }
            }
            return ReadFrame(bitmap);
        }
    }

    private static Frame ReadFrame(Bitmap bitmap)
    {
        var bounds = new Rectangle(Point.Empty, bitmap.Size);
        var bits = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var frame = new Frame { Width = bounds.Width, Height = bounds.Height, Pixels = new int[bounds.Width * bounds.Height] };
            Marshal.Copy(bits.Scan0, frame.Pixels, 0, frame.Pixels.Length);
            return frame;
        }
        finally { bitmap.UnlockBits(bits); }
    }

    private static int Changed(Frame a, Frame b, Rectangle area)
    {
        if (a.Width != b.Width || a.Height != b.Height) throw new InvalidOperationException("Viewport changed between snapshots");
        area.Intersect(new Rectangle(0, 0, a.Width, a.Height));
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
            {
                int i = y * a.Width + x;
                if ((a.Pixels[i] & 0xffffff) != (b.Pixels[i] & 0xffffff)) count++;
            }
        return count;
    }

    // TrackMouseEvent examines the OS cursor on its own schedule. With a synthetic pointer on
    // an inactive desktop it reports a false leave. Explicit Leave() still dispatches the real WM_MOUSELEAVE.
    private sealed class PointerFilter : IMessageFilter
    {
        internal IntPtr Target;
        public bool PreFilterMessage(ref Message m) { return m.Msg == 0x2a3 && m.HWnd == Target; }
    }
    private static void Move(Control c, Point p)
    {
        pointer.Target = c.Handle;
        FrameQa.SendMessage(c.Handle, 0x200, IntPtr.Zero, Pack(p));
    }
    private static void Leave(Control c)
    {
        pointer.Target = IntPtr.Zero;
        FrameQa.SendMessage(c.Handle, 0x2a3, IntPtr.Zero, IntPtr.Zero);
    }
    private static IntPtr Pack(Point p) { return new IntPtr((p.X & 0xffff) | (p.Y << 16)); }
    private static Point Center(Rectangle r) { return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2); }
    private static Button Button(Form f, string name) { return FrameQa.Children(f).OfType<Button>().Single(b => b.Visible && b.AccessibleName == name); }
    private static IEnumerable<AccessibleObject> Children(Control c)
    {
        return Enumerable.Range(0, c.AccessibilityObject.GetChildCount()).Select(c.AccessibilityObject.GetChild);
    }
    private static void Check(bool ok, string message) { checks.Add((ok ? "PASS " : "FAIL ") + message); }
}
