using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

internal static class LayoutChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Display Screen(string id, int x, int width, int height, int dpi, bool primary)
    {
        return new Display { Id = id, Bounds = new Rectangle(x, 0, width, height),
            Work = new Rectangle(x, 0, width, height - 42), Dpi = dpi, Primary = primary };
    }

    public static int Main()
    {
        AppearanceChecks.Run();
        var laptop = Screen("internal", 0, 1600, 1000, 144, true);
        var external = Screen("external", -2560, 2560, 1440, 96, false);
        var single = new Topology(new[] { laptop });
        var dual = new Topology(new[] { laptop, external });
        var differentDpi = new Topology(new[] { Screen("internal", 0, 1600, 1000, 120, true) });
        Require(single.ProfileKey != dual.ProfileKey && single.ProfileKey != differentDpi.ProfileKey,
            "Screen count and DPI must identify separate profiles.");
        Require(dual.ProfileKey == new Topology(new[] { external, laptop }).ProfileKey,
            "Monitor enumeration order must not affect profiles.");
        var smallerWork = Screen("internal", 0, 1600, 1000, 144, true);
        smallerWork.Work.Height -= 35;
        var taskbarChanged = new Topology(new[] { smallerWork });
        Require(single.ProfileKey == taskbarChanged.ProfileKey && single.GeometryKey != taskbarChanged.GeometryKey,
            "Taskbar bounds should trigger reflow without creating another profile.");
        Require(single.ProfileKey != new Topology(new[] { Screen("other", 0, 1600, 1000, 144, true) }).ProfileKey,
            "Monitor identity must distinguish equal-sized screens.");
        var alternatePrimary = new Topology(new[] { Screen("internal", 2560, 1600, 1000, 144, false),
            Screen("external", 0, 2560, 1440, 96, true) });
        Require(dual.ProfileKey != alternatePrimary.ProfileKey, "Primary and physical placement must identify profiles.");

        var desktopIcons = new[] {
            new DesktopView.DesktopItem { Name = "A", Path = "A", Position = new Point(210, 2), Index = 0 },
            new DesktopView.DesktopItem { Name = "B", Path = "B", Position = new Point(110, 102), Index = 1 },
            new DesktopView.DesktopItem { Name = "C", Path = "C", Position = new Point(10, 102), Index = 2 },
            new DesktopView.DesktopItem { Name = "D", Path = "D", Position = new Point(210, 102), Index = 3 }
        };
        var hiddenDesktopIcons = new System.Collections.Generic.HashSet<string> { "A", "C" };
        var packedDesktop = DesktopIconLayout.Pack(desktopIcons, hiddenDesktopIcons,
            new[] { new Rectangle(0, 0, 300, 200) }, new Point(100, 100));
        Require(packedDesktop.First(move => move.Item.Name == "B").Position == new Point(10, 2) &&
            packedDesktop.First(move => move.Item.Name == "D").Position == new Point(10, 102),
            "Ungrouped desktop icons should fill the first column in their existing spatial order.");
        Require(packedDesktop.First(move => move.Item.Name == "C").Position == new Point(110, 2) &&
            packedDesktop.First(move => move.Item.Name == "A").Position == new Point(110, 102),
            "Grouped desktop icons should be placed after the visible slots without occupying them.");
        Require(DesktopIconLayout.Pack(desktopIcons, hiddenDesktopIcons,
            new[] { new Rectangle(0, 0, 100, 100) }, new Point(100, 100)) == null,
            "An undersized work area must not create duplicate native grid slots.");

        var workArea = new Rectangle(0, 0, 200, 200);
        var offGrid = new[] { new Point(80, 0), new Point(80, 58), new Point(80, 117), new Point(140, 0) }
            .Select((position, index) => new DesktopView.DesktopItem { Position = position, Index = index }).ToArray();
        var iconFootprint = new Size(32, 32);
        var edgeMoves = DesktopIconLayout.Pack(offGrid, hiddenDesktopIcons,
            new[] { workArea }, new Point(100, 100), iconFootprint);
        Require(edgeMoves != null && edgeMoves.Length > 0 &&
            edgeMoves.All(move => workArea.Contains(new Rectangle(move.Position, iconFootprint))),
            "Manually spaced icons must fit inside the right and bottom work-area edges.");

        var splitDesktop = new[] {
            new DesktopView.DesktopItem { Path = "left", Position = new Point(-90, 2), Index = 0 },
            new DesktopView.DesktopItem { Path = "main", Position = new Point(10, 2), Index = 1 }
        };
        var splitAreas = new[] { new Rectangle(0, 0, 100, 100), new Rectangle(-100, 0, 100, 100) };
        Require(DesktopIconLayout.Pack(splitDesktop, hiddenDesktopIcons, splitAreas, new Point(100, 100)).Length == 0,
            "Spillover to a monitor left of the primary screen must not continually swap the two icons.");

        var wideIcons = new[] {
            new DesktopView.DesktopItem { Path = "first", Position = new Point(0, 0), Index = 0 },
            new DesktopView.DesktopItem { Path = "last", Position = new Point(200, 0), Index = 1 }
        };
        Require(DesktopIconLayout.Pack(wideIcons, hiddenDesktopIcons, new[] { new Rectangle(0, 0, 340, 100) },
            new Point(100, 100), new Size(140, 30)).Length == 0,
            "An icon wider than the native pitch must not overlap the adjacent icon.");

        var blockedSlot = new[] { new Rectangle(0, 0, 100, 100) };
        var underGrid = new[] {
            new DesktopView.DesktopItem { Path = "visible", Position = new Point(10, 2), Index = 0 },
            new DesktopView.DesktopItem { Path = "A", Position = new Point(110, 2), Index = 1 }
        };
        var clearSlots = DesktopIconLayout.Pack(underGrid, hiddenDesktopIcons,
            new[] { new Rectangle(0, 0, 300, 100) }, new Point(100, 100), default(Size), blockedSlot);
        Require(clearSlots.Single(move => move.Item.Path == "visible").Position.X == 110,
            "Unclassified desktop icons must stay outside the overlying grid window.");
        var manyHidden = Enumerable.Range(0, 6).Select(index => new DesktopView.DesktopItem {
            Path = "hidden" + index, Position = new Point(410 + 100 * index, 2), Index = index + 2
        }).ToArray();
        var overflowNames = new System.Collections.Generic.HashSet<string>(manyHidden.Select(item => item.Path));
        var overflow = DesktopIconLayout.Pack(underGrid.Concat(manyHidden).ToArray(), overflowNames,
            new[] { new Rectangle(0, 0, 300, 200) }, new Point(100, 100));
        Require(overflow != null && overflow.All(move => !overflowNames.Contains(move.Item.Path)),
            "Too many hidden entries must not prevent a safe compact layout for visible desktop icons.");
        var expectedCell = new Rectangle(0, 0, 800, 600);
        var neighborGrid = new Rectangle(80, 250, 120, 100);
        var centerGuide = GridAlignment.Find(new Rectangle(92, 90, 90, 100), new[] { neighborGrid },
            expectedCell, 6, ResizeEdge.None, Size.Empty);
        Require(centerGuide.Bounds.X == 95 && centerGuide.Vertical.X == 140 && centerGuide.Vertical.Height > 200,
            "Moving slightly off center must snap to a neighboring grid's center and show a vertical guide.");
        var edgeGuide = GridAlignment.Find(new Rectangle(300, 247, 100, 90), new[] { neighborGrid },
            expectedCell, 6, ResizeEdge.None, Size.Empty);
        Require(edgeGuide.Bounds.Top == neighborGrid.Top && edgeGuide.Horizontal.Y == neighborGrid.Top,
            "Moving slightly off an edge must snap to the edge and show a horizontal guide.");

        var gripSize = new Size(280, 200);
        var gripPositions = new[] { new Point(2, 2), new Point(140, 2), new Point(277, 2),
            new Point(2, 100), new Point(277, 100), new Point(2, 197), new Point(140, 197), new Point(277, 197) };
        var expectedGrips = new[] { ResizeEdge.Left | ResizeEdge.Top, ResizeEdge.Top,
            ResizeEdge.Right | ResizeEdge.Top, ResizeEdge.Left, ResizeEdge.Right, ResizeEdge.Left | ResizeEdge.Bottom,
            ResizeEdge.Bottom, ResizeEdge.Right | ResizeEdge.Bottom };
        var originalGrid = new Rectangle(200, 200, 280, 200);
        var gridMinimum = new Size(144, 130);
        for (int i = 0; i < expectedGrips.Length; i++)
        {
            var grip = GridResize.Hit(gripPositions[i], gripSize, 7, 14, false);
            Require(grip == expectedGrips[i], "Every edge and corner must be independently draggable.");
            var adjusted = GridResize.Resize(originalGrid, new Size(22, 25), gridMinimum, grip);
            Require(adjusted.Left == originalGrid.Left + ((grip & ResizeEdge.Left) != 0 ? 22 : 0) &&
                adjusted.Right == originalGrid.Right + ((grip & ResizeEdge.Right) != 0 ? 22 : 0) &&
                adjusted.Top == originalGrid.Top + ((grip & ResizeEdge.Top) != 0 ? 25 : 0) &&
                adjusted.Bottom == originalGrid.Bottom + ((grip & ResizeEdge.Bottom) != 0 ? 25 : 0),
                "Resizing may move only the grabbed edges.");
        }
        var limited = GridResize.Resize(originalGrid, new Size(800, 800), gridMinimum, ResizeEdge.Left | ResizeEdge.Top);
        Require(limited.Size == gridMinimum && limited.Right == originalGrid.Right && limited.Bottom == originalGrid.Bottom,
            "The minimum clamp must keep the opposite corner fixed.");
        var constrained = GridResize.Constrain(new Rectangle(-50, 200, 530, 200),
            new Rectangle(12, 12, 780, 570), new Size(600, 400), ResizeEdge.Left);
        Require(constrained.Left == 12 && constrained.Right == 480,
            "Dragging past the screen must clamp the active edge without shifting the opposite edge.");
        var leftSnap = GridAlignment.Find(new Rectangle(83, 70, 200, 80), new[] { neighborGrid },
            expectedCell, 6, ResizeEdge.Left, new Size(150, 50));
        Require(leftSnap.Bounds.Left == 80 && leftSnap.Bounds.Right == 283 && leftSnap.Vertical.X == 80,
            "Snapping the left edge must not move the trailing edge.");
        Require(GridResize.Hit(new Point(120, 18), gripSize, 7, 14, false) == ResizeEdge.None &&
            GridResize.Hit(new Point(140, 2), gripSize, 7, 14, true) == ResizeEdge.None,
            "Title movement and folded height must remain independently accessible.");

        var visibility = new DesktopVisibility();
        Require(visibility.Observe(0, true, false, false), "Desktop should show grids immediately.");
        Require(visibility.Observe(180, false, false, false) && visibility.Observe(620, false, false, false) &&
            visibility.Observe(720, true, false, false), "A short focus interruption must not flicker.");
        Require(visibility.Observe(1200, false, false, true) && visibility.Observe(3200, false, false, true),
            "A pending display configuration should retain the last visible gridded layout.");
        Require(visibility.Observe(3300, false, false, false) && !visibility.Observe(4300, false, false, false),
            "Switching to another app should hide the desktop after the grace period.");
        Require(visibility.Observe(4310, false, true, false) && visibility.Observe(4330, true, false, false),
            "A drag or return to the desktop should show grids without waiting.");

        var transition = new DisplayTransition();
        Require(transition.CanSave(single, single, false), "Stable topology should be writable.");
        Require(!transition.CanSave(single, single, true), "Unprocessed Windows display notifications must block saves.");
        transition.MarkChanged(100);
        Require(!transition.Observe(single, single, 180, false) && transition.Pending &&
            !transition.CanSave(single, single, false), "Wake must hold stale geometry before accepting changes.");
        Require(!transition.Observe(new Topology(new Display[0]), single, 300, false) && transition.Pending,
            "A transient empty configuration must not become active.");
        Require(!transition.Observe(dual, single, 500, false) && !transition.Observe(dual, single, 1250, false),
            "A new configuration must be stable long enough.");
        Require(!transition.Observe(dual, single, 1400, true) && transition.Pending,
            "An active drag must hold layout changes.");
        Require(transition.Observe(dual, single, 1500, false) && transition.CanSave(dual, dual, false),
            "Returning from drag must apply stable geometry.");
        transition.MarkChanged(2000);
        Require(!transition.Observe(dual, dual, 2050, false) && !transition.Observe(dual, dual, 3090, false) &&
            transition.Pending, "Duplicate wake events must not clear the quiet period early.");
        Require(!transition.Observe(dual, dual, 3150, false) && !transition.Pending,
            "Same-profile wake should unblock saves without unnecessarily recreating windows.");

        var sourceGroup = new Group { Paths = { "A", "B", "C" } };
        var targetGroup = new Group { Paths = { "D", "c" } };
        Require(GroupItems.Move(sourceGroup, sourceGroup, "A", 2) &&
            sourceGroup.Paths.SequenceEqual(new[] { "B", "A", "C" }), "Reorder failed.");
        Require(!GroupItems.Move(sourceGroup, targetGroup, "C", 0) && sourceGroup.Paths.Contains("C"),
            "A duplicate target must not discard the source reference.");
        Require(GroupItems.Move(sourceGroup, targetGroup, "A", 1) &&
            sourceGroup.Paths.SequenceEqual(new[] { "B", "C" }) &&
            targetGroup.Paths.SequenceEqual(new[] { "D", "A", "c" }), "Cross-group move failed.");
        Require(GroupItems.Add(targetGroup, new [] { "absent", "E", "d", "F" }, 1, value => value != "absent") &&
            targetGroup.Paths.SequenceEqual(new[] { "D", "E", "F", "A", "c" }), "File-drop order or deduplication failed.");

        var data = new OrganizerData();
        for (int i = 0; i < 18; i++) data.Groups.Add(new Group { Name = "分组 " + i });

        var laptopLayout = GroupLayout.Arrange(single, data, null);
        var first = laptopLayout[0];
        first.Icon = 28;
        data.SaveProfile(single.ProfileKey, laptopLayout);

        var dualLayout = GroupLayout.Arrange(dual, data, null);
        var moved = dualLayout[0];
        moved.Display = external;
        moved.Bounds = new Rectangle(-2300, 160, 322, 240);
        moved.Icon = 54;
        data.SaveProfile(dual.ProfileKey, dualLayout);

        var restored = GroupLayout.Arrange(single, data, data.Find(single.ProfileKey));
        Require(restored.Select(p => p.Bounds).SequenceEqual(laptopLayout.Select(p => p.Bounds)) &&
            restored.Select(p => p.Page).SequenceEqual(laptopLayout.Select(p => p.Page)),
            "Physical placement must round-trip for every group at 150% scaling.");
        var firstAgain = restored.First();
        Require(firstAgain.Bounds == first.Bounds && firstAgain.Icon == 28, "Laptop did not recover its exact saved layout.");
        var dualAgain = GroupLayout.Arrange(dual, data, data.Find(dual.ProfileKey)).First();
        Require(dualAgain.Display == external && dualAgain.Icon == 54 && dualAgain.Bounds == moved.Bounds,
            "External monitor did not recover saved position and icon size.");
        Require(GroupLayout.Arrange(single, data, data.Find(single.ProfileKey)).First().Icon == 28,
            "Second switch back modified the laptop profile.");

        var originalSaved = data.Find(single.ProfileKey).Positions[0];
        var lastSaved = data.Find(single.ProfileKey).Positions.Last();
        double firstY = originalSaved.Y, lastY = lastSaved.Y;
        var temporarilyReflowed = GroupLayout.Arrange(taskbarChanged, data, data.Find(single.ProfileKey)).First();
        temporarilyReflowed.Bounds = new Rectangle(24, 24, 300, 200);
        data.SaveIcon(single.ProfileKey, temporarilyReflowed, 54);
        Require(originalSaved.Y == firstY && originalSaved.Icon == 54 && lastSaved.Y == lastY,
            "Changing an icon after work area changes must not replace preferred positions.");
        data.SavePosition(single.ProfileKey, temporarilyReflowed.ToPosition());
        Require(data.Find(single.ProfileKey).Positions.Last().Y == lastY,
            "Dragging one group must not override another group's saved position.");

        data.SaveCollapsed(dual.ProfileKey, dualAgain, true);
        Require(GroupLayout.Arrange(dual, data, data.Find(dual.ProfileKey)).First().Collapsed &&
            !GroupLayout.Arrange(single, data, data.Find(single.ProfileKey)).First().Collapsed,
            "Fold state should persist only on the active display configuration.");

        var top = Screen("upper", 0, 1600, 1000, 96, false);
        top.Bounds.Offset(0, -1000);
        top.Work.Offset(0, -1000);
        var viewport = new Topology(new[] { laptop, top });
        first.Collapsed = true;
        var dragPosition = GroupLayout.DragPosition(viewport, first, new Rectangle(200, -85, first.Bounds.Width, 66));
        Require(dragPosition.MonitorId == top.Id && dragPosition.Height == laptop.Logical(first.Bounds.Height),
            "A folded group must choose the monitor under its header while retaining expanded height.");

        var smallSaved = data.Find(single.ProfileKey).Positions[0];
        smallSaved.Height = 100;
        smallSaved.Icon = 54;
        var resized = GroupLayout.Arrange(single, data, data.Find(single.ProfileKey)).First();
        Require(resized.Bounds.Height >= laptop.Pixels(GroupLayout.MinimumHeight(54)),
            "A group must leave space for one large icon and its label.");

        var narrowDisplay = Screen("reserve", 0, 1000, 242, 96, true);
        var narrow = new Topology(new[] { narrowDisplay });
        var samples = new OrganizerData { Groups = { new Group(), new Group(), new Group() } };
        var preferred = new Profile { Positions = {
            new Position { GroupId = samples.Groups[0].Id, MonitorId = narrowDisplay.Id, X = 20, Y = 12, Width = 180, Height = 175 },
            new Position { GroupId = samples.Groups[1].Id, MonitorId = narrowDisplay.Id, X = 180, Y = 12, Width = 180, Height = 175 },
            new Position { GroupId = samples.Groups[2].Id, MonitorId = narrowDisplay.Id, X = 228, Y = 12, Width = 180, Height = 175 }
        } };
        var repaired = GroupLayout.Arrange(narrow, samples, preferred);
        Require(repaired[0].Bounds.X == 20 && repaired[2].Bounds.X == 228 && repaired[1].Bounds.X != 180,
            "Repairing one collision must leave other valid saved coordinates in place.");
        var mixedScreen = new Topology(new[] { Screen("pair", 0, 1000, 502, 96, true) });
        var mixedGroups = new OrganizerData { Groups = {
            new Group { Id = "compact", Compact = true }, new Group { Id = "normal" } } };
        mixedGroups.Profiles.Add(new Profile { Key = mixedScreen.ProfileKey, Positions = {
            new Position { GroupId = "normal", MonitorId = "pair", X = 714, Y = 12, Width = 274, Height = 250 }
        } });
        var mixedBefore = GroupLayout.Arrange(mixedScreen, mixedGroups, mixedGroups.Find(mixedScreen.ProfileKey));
        mixedGroups.SaveProfile(mixedScreen.ProfileKey, mixedBefore);
        var mixedAfter = GroupLayout.Arrange(mixedScreen, mixedGroups, mixedGroups.Find(mixedScreen.ProfileKey));
        Require(mixedBefore.OrderBy(item => item.Group.Id).Select(item => item.Bounds).SequenceEqual(
            mixedAfter.OrderBy(item => item.Group.Id).Select(item => item.Bounds)),
            "Mixed compact and standard layouts must be stable across saving and restoring.");
        var neighbor = mixedAfter[1];
        Position safeDrag;
        Require(GroupLayout.TryDragPosition(mixedScreen, mixedAfter, mixedAfter[0], neighbor.Bounds, out safeDrag),
            "A drag collision should find a nearby unoccupied slot when one is available.");
        mixedGroups.SavePosition(mixedScreen.ProfileKey, safeDrag);
        var dragged = GroupLayout.Arrange(mixedScreen, mixedGroups, mixedGroups.Find(mixedScreen.ProfileKey));
        Require(dragged[1].Bounds == neighbor.Bounds && !dragged[0].Bounds.IntersectsWith(neighbor.Bounds),
            "Dragging one grid must not move or cover the neighboring grid.");

        Position rejectedResize;
        Require(!GroupLayout.TryResizePosition(mixedAfter, neighbor,
            new Rectangle(-100, neighbor.Bounds.Top, neighbor.Bounds.Right + 100, neighbor.Bounds.Height),
            out rejectedResize), "An exact resize must not silently move a grid to a different position.");
        var compactGroup = new OrganizerData { Groups = { new Group { Compact = true } } };
        Require(GroupLayout.Arrange(single, compactGroup, null).First().Icon == 48,
            "Compact imports need a supported default size on a new display.");

        var crowded = new Topology(new[] { Screen("internal", 0, 430, 350, 96, true) });
        var adversarial = new Profile();
        foreach (Group group in data.Groups)
            adversarial.Positions.Add(new Position { GroupId = group.Id, MonitorId = "internal",
                X = int.MaxValue, Y = int.MinValue, Width = 4400, Height = 5200, Icon = 80 });
        var packed = GroupLayout.Arrange(crowded, data, adversarial);
        Require(packed.Count == data.Groups.Count && packed.Select(p => p.Page).Distinct().Count() > 1,
            "Every group should remain reachable on a crowded screen.");
        for (int i = 0; i < packed.Count; i++)
        {
            var item = packed[i];
            Require(item.Display.Work.Contains(item.Bounds), "Group outside work area.");
            Require(!packed.Take(i).Any(p => p.Page == item.Page && p.Display == item.Display &&
                p.Bounds.IntersectsWith(item.Bounds)), "Two groups overlap.");
        }

        var maskBefore = new[] {
            new DesktopView.DesktopItem { Path = "first", Name = "Item", Position = new Point(0, 0) },
            new DesktopView.DesktopItem { Path = "second", Name = "Item", Position = new Point(1, 0) }
        };
        var maskAfter = new[] {
            new DesktopView.DesktopItem { Path = "first", Name = "Item", Position = new Point(1, 0) },
            new DesktopView.DesktopItem { Path = "second", Name = "Item", Position = new Point(0, 0) }
        };
        Require(DesktopIconFilter.SameIconPositions(maskBefore, maskBefore) &&
            !DesktopIconFilter.SameIconPositions(maskBefore, maskAfter) &&
            !DesktopIconFilter.SameIconPositions(maskBefore, maskAfter.Take(1).ToArray()),
            "A stale icon mask is only eligible when the positions and identities are unchanged.");

        Require(Glass.BackgroundAlpha(true, false, false) == 215 &&
            Glass.BackgroundAlpha(true, true, false) == 255 &&
            Glass.BackgroundAlpha(true, false, true) == 255,
            "Only the competing desktop panel or accessibility mode should suppress live backdrop bleed-through.");

        using (var wallpaper = new Bitmap(400, 240))
        {
            using (var paint = Graphics.FromImage(wallpaper))
            {
                paint.Clear(Color.Navy);
                paint.FillRectangle(Brushes.HotPink, 200, 0, 200, 240);
            }
            var bounds = new Rectangle(0, 0, wallpaper.Width, wallpaper.Height);
            using (var texture = Glass.BlurWallpaper(wallpaper, bounds, bounds, 2, Color.Black))
            {
                int row = texture.Height / 2, edge = texture.Width / 2;
                int dark = texture.GetPixel(2, row).R, light = texture.GetPixel(texture.Width - 3, row).R;
                Require(texture.GetPixel(edge - 1, row).R > dark && texture.GetPixel(edge + 1, row).R < light,
                    "Wallpaper texture must visibly blur the boundary, not just place a solid tint.");
            }
        }

        var temp = Path.Combine(Path.GetTempPath(), "DesktopLayoutOrganizer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var source = Path.Combine(temp, "原文件.txt");
            File.WriteAllText(source, "内容");
            using (var undecodable = Wallpaper.OpenImage(source))
                Require(undecodable == null, "Invalid wallpaper bytes must fall back without throwing.");
            data.Groups[0].Locked = true;
            data.Groups[0].ListDisplay = true;
            data.UsageDates.AddRange(new[] { "2026-12-04", "2026-12-05" });
            string layoutPath = Path.Combine(temp, "layout.xml");
            CheckManualLayoutOrder(temp, packed);
            var config = new DataFile(layoutPath);
            data.Groups[0].Paths.Add(source);
            for (int i = 1; i <= 5; i++) data.SaveNamedLayout("工作布局 " + i, i, packed);
            data.SaveNamedLayout("工作布局 2", 1, packed);
            Require(data.NamedLayouts.Select(saved => saved.Name).SequenceEqual(
                new[] { "工作布局 2", "工作布局 5", "工作布局 4", "工作布局 3", "工作布局 1" }),
                "Named layouts must be ordered by save time, without dropping older snapshots.");
            config.Save(data);
            var reload = config.Load();
            Require(reload.Groups[0].Paths[0] == source && reload.Profiles.Count == 2 && reload.Groups[0].Locked &&
                reload.Groups[0].ListDisplay && !reload.Groups[1].ListDisplay && reload.UsageDates.SequenceEqual(data.UsageDates),
                "Data, per-group display mode, and usage dates must round-trip. New groups default to icon mode.");
            var named = reload.FindNamedLayout("工作布局 2");
            Require(named != null && named.Page == 1 && named.Positions.Count == packed.Count,
                "Named layout did not persist with positions and active page.");
            reload.ApplyNamedLayout(dual.ProfileKey, named, dual);
            var editable = reload.Find(dual.ProfileKey).Positions[0];
            string originalMonitor = named.Positions[0].MonitorId;
            editable.MonitorId = "changed";
            Require(named.Positions[0].MonitorId == originalMonitor && reload.Groups[0].Paths[0] == source,
                "Restoring or editing the active layout must not modify the snapshot or group membership.");
            reload.Profiles = config.Load().Profiles;
            reload.Groups[0].Paths.Clear();
            config.Save(reload);
            Require(File.ReadAllText(source) == "内容", "Removing reference changed the original file.");
            Require(config.Load().Groups[0].Paths.Count == 0, "Removal failed to persist.");
            string invalidIdPath = Path.Combine(temp, "duplicate-ids.xml");
            var invalidIdFile = new DataFile(invalidIdPath);
            invalidIdFile.Save(data);
            invalidIdFile.Save(data);
            var malformed = new OrganizerData { Groups = { new Group { Id = "" }, new Group { Id = "" } } };
            using (var malformedFile = File.Create(invalidIdPath))
                new System.Xml.Serialization.XmlSerializer(typeof(OrganizerData)).Serialize(malformedFile, malformed);
            Require(invalidIdFile.Load().Groups.Count == data.Groups.Count && invalidIdFile.Recovered,
                "A parseable file with invalid group IDs must recover from an intact backup.");

            string backup = File.ReadAllText(layoutPath + ".bak");
            const string corrupt = "<OrganizerData><unfinished>";
            File.WriteAllText(layoutPath, corrupt);
            var fallback = new DataFile(layoutPath);
            var recovered = fallback.Load();
            Require(fallback.Recovered && recovered.Groups[0].Paths[0] == source &&
                recovered.Find(dual.ProfileKey).Positions[0].Collapsed, "Corrupt data should recover the intact backup.");
            fallback.Save(recovered);
            Require(!fallback.Recovered && File.ReadAllText(layoutPath + ".bak") == backup &&
                File.ReadAllText(Directory.GetFiles(temp, "layout.xml.damaged-*").Single()) == corrupt &&
                fallback.Load().Groups[0].Paths[0] == source, "Repair should preserve original backup and damaged file.");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(temp)) File.Delete(file);
            Directory.Delete(temp);
        }
        Console.WriteLine("PASS: topology and DPI; A → B → A restore; no overlap; overflow paging; wake settling; drag/reorder; folding and locks; glass blur; named layout round-trip and isolation; backup recovery and original file preservation");
        return 0;
    }

    private static void CheckManualLayoutOrder(string temp, IList<PlacedGroup> placements)
    {
        string path = Path.Combine(temp, "legacy-named-layouts.xml");
        File.WriteAllText(path, "<OrganizerData><NamedLayouts><NamedLayout><Name>Alpha</Name></NamedLayout>" +
            "<NamedLayout><Name>Beta</Name></NamedLayout></NamedLayouts></OrganizerData>");
        var file = new DataFile(path);
        var data = file.Load();
        var alpha = data.FindNamedLayout("alpha");
        var beta = data.FindNamedLayout("BETA");
        Require(data.OrderedNamedLayouts().SequenceEqual(new[] { alpha, beta }),
            "An existing XML file without manual order must keep its original sequence.");
        data.MoveNamedLayout(beta, -1);
        Require(data.NamedLayouts.SequenceEqual(new[] {alpha, beta}) &&
            data.MoveNamedLayout(beta, -1) == null && data.MoveNamedLayout(alpha, 1) == null,
            "Moving a row must respect list boundaries and preserve chronological order.");
        alpha = data.SaveNamedLayout(" aLPHA ", 3, placements);
        var renamed = data.RenameNamedLayout(alpha, " alpha ");
        Require(renamed.Name == "alpha" && data.RenameNamedLayout(renamed, " bETA ") == null &&
            data.RenameNamedLayout(renamed, "  ") == null && data.DuplicateNamedLayout(alpha) == null,
            "Layout names must trim whitespace, accept case-only renames, and reject duplicates or stale targets.");
        var copy = data.DuplicateNamedLayout(renamed);
        var copy2 = data.DuplicateNamedLayout(renamed);
        Require(copy.Page == renamed.Page && copy.Name == "alpha 副本" && copy2.Name == "alpha 副本 2" &&
            copy.Positions.Count == placements.Count && copy.Positions.Count > 0 &&
            copy.Positions.Zip(renamed.Positions, (first, second) => first != second &&
                first.GroupId == second.GroupId && first.X == second.X && first.Collapsed == second.Collapsed).All(match => match),
            "Each duplicate needs a unique name and independent copies of its saved positions.");
        int oldIcon = renamed.Positions[0].Icon;
        copy.Positions[0].Icon++;
        Require(renamed.Positions[0].Icon == oldIcon, "Mutating a duplicate changed the source snapshot.");
        file.Save(data);
        var loaded = file.Load();
        Require(loaded.OrderedNamedLayouts().Select(item => item.Name).SequenceEqual(
            new[] { "Beta", "alpha", "alpha 副本 2", "alpha 副本" }) &&
            loaded.NamedLayouts.Select(item => item.Name).SequenceEqual(new[] { "alpha 副本 2", "alpha 副本", "alpha", "Beta" }),
            "Saving, renaming, copying and reloading must preserve the independent manual and recent orders.");
    }
}








