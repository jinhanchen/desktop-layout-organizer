using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Serialization;

public sealed class Group
{
    public string Id = Guid.NewGuid().ToString("N");
    public string Name = "新分组";
    public List<string> Paths = new List<string>();
    public bool Locked;
    public bool Compact;
    public bool ListDisplay;
    private string symbol = "", accentColor = "";
    public string Symbol
    {
        get { return symbol; }
        set { symbol = AppearanceStyle.NormalizeSymbol(value); }
    }
    public string AccentColor
    {
        get { return accentColor; }
        set { accentColor = AppearanceStyle.NormalizeTint(value, ""); }
    }
}

public sealed class Position
{
    public string GroupId;
    public string MonitorId;
    public double X, Y, Width, Height;
    public int Page;
    public int Icon = 40;
    public bool Collapsed;

    public string GroupName;
    public int? PixelX, PixelY, PixelWidth, PixelHeight;
    public bool ShouldSerializePixelX() { return PixelX.HasValue; }
    public bool ShouldSerializePixelY() { return PixelY.HasValue; }
    public bool ShouldSerializePixelWidth() { return PixelWidth.HasValue; }
    public bool ShouldSerializePixelHeight() { return PixelHeight.HasValue; }

    internal Position Copy() { return (Position)MemberwiseClone(); }
}

public sealed class Profile
{
    public string Key;
    public string ActiveLayoutName, ActiveLayoutTopology;

    internal Profile Copy()
    {
        var copy = (Profile)MemberwiseClone();
        copy.Positions = Positions.Select(position => position.Copy()).ToList();
        return copy;
    }
    public int Page;
    public List<Position> Positions = new List<Position>();
}

public sealed class SavedScreen
{
    public string Id, Name;
    public int X, Y, Width, Height, Rotation, Dpi, WorkX, WorkY, WorkWidth, WorkHeight;
    public bool Primary;

    internal SavedScreen Copy() { return (SavedScreen)MemberwiseClone(); }
}

public sealed class NamedLayout
{
    public List<SavedScreen> Screens;
    [XmlAttribute] public int ScreenVersion;
    internal bool HasScreenSnapshot { get { return ScreenVersion != 0 || (Screens != null && Screens.Count != 0); } }
    public bool ShouldSerializeScreenVersion() { return ScreenVersion != 0; }
    public bool ShouldSerializeScreens() { return HasScreenSnapshot; }
    public string Name;
    public int Page;
    public List<Position> Positions = new List<Position>();
}

public sealed class OrganizerData
{
    public List<Group> Groups = new List<Group>();
    public List<string> UnassignedPaths = new List<string>();
    public List<Profile> Profiles = new List<Profile>();
    public List<NamedLayout> NamedLayouts = new List<NamedLayout>();
    public List<string> NamedLayoutOrder = new List<string>();
    public List<string> UsageDates = new List<string>();
    public bool LayoutLocked;
    public bool AdaptiveLayout = true;
    public bool AutoSaveLayout = true;
    public bool StartWithWindows = true;
    public bool HideGroupedIcons = true;
    public bool UseDesktopLayer;
    private AppearanceSettings appearance = new AppearanceSettings();
    public AppearanceSettings Appearance
    {
        get { return appearance; }
        set { appearance = value ?? new AppearanceSettings(); }
    }

    public Profile Find(string key)
    {
        return Profiles.FirstOrDefault(p => p.Key == key);
    }

    internal void ReplaceProfile(string key, Profile profile)
    {
        int index = Profiles.FindIndex(item => item.Key == key);
        if (index < 0) { if (profile != null) Profiles.Add(profile); }
        else if (profile == null) Profiles.RemoveAt(index);
        else Profiles[index] = profile;
    }

    private Profile GetOrCreate(string key)
    {
        var profile = Find(key);
        if (profile == null)
        {
            profile = new Profile { Key = key };
            Profiles.Add(profile);
        }
        return profile;
    }

    internal void SaveProfile(string key, IEnumerable<PlacedGroup> placements)
    {
        GetOrCreate(key).Positions = placements.Select(p => p.ToPosition()).ToList();
    }

    internal void SavePage(string key, int page)
    {
        GetOrCreate(key).Page = page;
    }

    internal NamedLayout FindNamedLayout(string name)
    {
        return NamedLayouts.FirstOrDefault(saved => string.Equals(saved.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    internal List<NamedLayout> OrderedNamedLayouts()
    {
        // Older files only have NamedLayouts, already in most-recently-saved order.
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in NamedLayoutOrder)
            if (!string.IsNullOrEmpty(name) && !ranks.ContainsKey(name)) ranks.Add(name, ranks.Count);
        return NamedLayouts.OrderBy(saved => {
            int rank;
            return saved.Name != null && ranks.TryGetValue(saved.Name, out rank) ? rank : int.MaxValue;
        }).ToList();
    }

    private void SetNamedLayoutOrder(IEnumerable<NamedLayout> ordered)
    {
        NamedLayoutOrder = ordered.Select(saved => saved.Name).ToList();
    }

    internal NamedLayout SaveNamedLayout(string name, int page, IEnumerable<PlacedGroup> placements,
        List<SavedScreen> screens = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        var existing = FindNamedLayout(name);
        var saved = new NamedLayout { Name = existing == null ? name : existing.Name, Page = page,
            Screens = screens == null ? null : screens.Select(s => s.Copy()).ToList(), ScreenVersion = screens == null ? 0 : 1,
            Positions = placements.Select(placement => screens == null ? placement.ToPosition() :
                ScreenSnapshots.CapturePosition(placement)).ToList() };
        var ordered = OrderedNamedLayouts();
        if (existing == null) ordered.Insert(0, saved);
        else ordered[ordered.IndexOf(existing)] = saved;
        NamedLayouts = new[] { saved }.Concat(NamedLayouts.Where(item => item != existing)).ToList();
        SetNamedLayoutOrder(ordered);
        return saved;
    }

    internal NamedLayout RenameNamedLayout(NamedLayout source, string name)
    {
        if (!NamedLayouts.Contains(source) || string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        var collision = FindNamedLayout(name);
        if (collision != null && collision != source) return null;
        if (name == source.Name) return source;
        var renamed = new NamedLayout { Name = name, Page = source.Page, Positions = source.Positions,
            Screens = source.Screens, ScreenVersion = source.ScreenVersion };
        var ordered = OrderedNamedLayouts();
        ordered[ordered.IndexOf(source)] = renamed;
        NamedLayouts = NamedLayouts.Select(item => item == source ? renamed : item).ToList();
        SetNamedLayoutOrder(ordered);
        return renamed;
    }

    internal NamedLayout DuplicateNamedLayout(NamedLayout source)
    {
        if (!NamedLayouts.Contains(source)) return null;
        string name;
        int number = 1;
        do
        {
            string suffix = number == 1 ? " 副本" : " 副本 " + number;
            int length = Math.Min(source.Name.Length, 64 - suffix.Length);
            if (length > 0 && char.IsHighSurrogate(source.Name[length - 1])) length--;
            name = source.Name.Substring(0, length) + suffix;
            number++;
        } while (FindNamedLayout(name) != null);
        var copy = new NamedLayout { Name = name, Page = source.Page, ScreenVersion = source.ScreenVersion,
            Screens = source.Screens == null ? null : source.Screens.Select(s => s == null ? null : s.Copy()).ToList(),
            Positions = source.Positions.Select(position => position.Copy()).ToList() };
        var ordered = OrderedNamedLayouts();
        ordered.Insert(ordered.IndexOf(source) + 1, copy);
        NamedLayouts = new[] { copy }.Concat(NamedLayouts).ToList();
        SetNamedLayoutOrder(ordered);
        return copy;
    }

    internal NamedLayout MoveNamedLayout(NamedLayout source, int direction)
    {
        var ordered = OrderedNamedLayouts();
        int index = ordered.IndexOf(source);
        if (index < 0 || (direction != -1 && direction != 1)) return null;
        int next = index + direction;
        if (next < 0 || next >= ordered.Count) return null;
        ordered.RemoveAt(index);
        ordered.Insert(next, source);
        SetNamedLayoutOrder(ordered);
        return source;
    }

    internal bool ApplyNamedLayout(string key, NamedLayout saved, Topology topology)
    {
        var groups = new HashSet<string>(Groups.Select(group => group.Id));
        var positions = saved.Positions.Where(p => p != null && groups.Contains(p.GroupId))
            .Select(p => p.Copy()).ToList();
        if (positions.Count == 0 || topology.Displays.Length == 0) return false;

        // An explicit restore keeps each saved screen's groups together. When that screen is
        // unplugged, keep its logical offsets on a free screen, then use the primary as needed.
        var recorded = new HashSet<string>(positions.Select(p => p.MonitorId));
        var connected = new HashSet<string>(topology.Displays.Select(d => d.Id));
        var free = new Queue<Display>(topology.Displays.Where(d => !recorded.Contains(d.Id)));
        var relocated = new HashSet<string>();
        foreach (var screen in positions.Where(p => !connected.Contains(p.MonitorId)).GroupBy(p => p.MonitorId))
        {
            var destination = free.Count > 0 ? free.Dequeue() : topology.Displays[0];
            foreach (var p in screen)
            {
                p.MonitorId = destination.Id;
                relocated.Add(p.GroupId);
            }
        }

        var placements = GroupLayout.Arrange(topology, this, new Profile { Positions = positions }, relocated);
        if (placements.Count == 0) return false;
        SaveProfile(key, placements);
        SavePage(key, placements.Any(p => p.Page == saved.Page) ? saved.Page : placements.Min(p => p.Page));
        return true;
    }

    internal void SavePosition(string key, Position position)
    {
        var positions = GetOrCreate(key).Positions;
        int index = positions.FindIndex(p => p.GroupId == position.GroupId);
        if (index >= 0) positions[index] = position;
        else positions.Add(position);
    }

    private Position GetPreference(string key, PlacedGroup item)
    {
        var positions = GetOrCreate(key).Positions;
        var saved = positions.FirstOrDefault(p => p.GroupId == item.Group.Id);
        if (saved != null) return saved;
        saved = item.ToPosition();
        positions.Add(saved);
        return saved;
    }

    internal void SaveIcon(string key, PlacedGroup item, int icon)
    {
        GetPreference(key, item).Icon = icon;
    }

    internal void SaveCollapsed(string key, PlacedGroup item, bool collapsed)
    {
        GetPreference(key, item).Collapsed = collapsed;
    }
}

internal sealed class DataFile
{
    private readonly string path;
    private readonly XmlSerializer serializer = new XmlSerializer(typeof(OrganizerData));

    public DataFile(string path) { this.path = path; }

    public bool Recovered { get; private set; }

    public DateTime? FirstKnownUse
    {
        get
        {
            string source = Recovered || !File.Exists(path) ? path + ".bak" : path;
            return File.Exists(source) ? (DateTime?)File.GetCreationTime(source).Date : null;
        }
    }

    public OrganizerData Load()
    {
        if (!File.Exists(path))
        {
            if (File.Exists(path + ".bak")) return Recover();
            return new OrganizerData { Groups = { new Group { Name = "常用" } } };
        }
        try { return Read(path); }
        catch (InvalidOperationException)
        {
            if (!File.Exists(path + ".bak")) throw;
            return Recover();
        }
    }

    private OrganizerData Recover()
    {
        var data = Read(path + ".bak");
        Recovered = true;
        return data;
    }

    private OrganizerData Read(string source)
    {
        using (var stream = File.OpenRead(source))
        using (var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings {
            XmlResolver = null, DtdProcessing = System.Xml.DtdProcessing.Prohibit }))
        {
            var data = (OrganizerData)serializer.Deserialize(reader);
            Validate(data);
            return data;
        }
    }

    private static void Validate(OrganizerData data)
    {
        if (data == null) throw new InvalidOperationException("配置内容为空。");
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        if (data.Groups == null || data.Groups.Any(group =>
            group == null || string.IsNullOrWhiteSpace(group.Id) || !groupIds.Add(group.Id)))
            throw new InvalidOperationException("配置包含无效或重复的格子标识。");
    }

    public void Save(OrganizerData data)
    {
        Validate(data);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + ".pending";
        try
        {
            using (var stream = File.Create(temp))
            {
                serializer.Serialize(stream, data);
                stream.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(temp, path, Recovered ? path + ".damaged-" + Guid.NewGuid().ToString("N") : path + ".bak", true);
            else
                File.Move(temp, path);
            Recovered = false;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

internal sealed class Display
{
    public string Id;
    public Rectangle Bounds, Work;
    public int Dpi = 96;
    public bool Primary;

    public int Pixels(double logical) { return (int)Math.Round(logical * Dpi / 96); }
    public double Logical(int pixels) { return (double)pixels * 96 / Dpi; }
}

internal sealed class Topology
{
    public readonly Display[] Displays;
    public readonly string ProfileKey;
    public readonly string GeometryKey;

    public Topology(IEnumerable<Display> displays)
    {
        Displays = displays.OrderByDescending(d => d.Primary).ThenBy(d => d.Id, StringComparer.Ordinal)
            .ThenBy(d => d.Bounds.X).ThenBy(d => d.Bounds.Y).ToArray();
        var key = new StringBuilder();
        var area = new StringBuilder();
        foreach (var display in Displays)
        {
            var bounds = display.Bounds;
            key.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1}|{2},{3},{4},{5},{6},{7};",
                display.Id.Length, display.Id, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                display.Dpi, display.Primary ? 1 : 0);
            var work = display.Work;
            area.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3};",
                work.X, work.Y, work.Width, work.Height);
        }
        using (var hash = SHA256.Create())
            ProfileKey = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(key.ToString())));
        GeometryKey = ProfileKey + "/" + area;
    }
}

internal sealed class PlacedGroup
{
    public Group Group;
    public Display Display;
    public Rectangle Bounds;
    public int Icon, Page;
    public bool Collapsed;

    public Position ToPosition()
    {
        return new Position { GroupId = Group.Id, MonitorId = Display.Id, Page = Page, Icon = Icon, Collapsed = Collapsed,
            X = Display.Logical(Bounds.X - Display.Work.X), Y = Display.Logical(Bounds.Y - Display.Work.Y),
            Width = Display.Logical(Bounds.Width), Height = Display.Logical(Bounds.Height) };
    }
}

internal static class GroupLayout
{
    public static IList<PlacedGroup> Arrange(Topology topology, OrganizerData data, Profile profile,
        ISet<string> relocated = null)
    {
        var result = new List<PlacedGroup>();
        if (topology.Displays.Length == 0) return result;
        var saved = profile == null ? new List<Position>() : profile.Positions;
        var groups = data.Groups.Select(group => new { Group = group,
            Position = saved.FirstOrDefault(p => p.GroupId == group.Id) })
            .OrderBy(entry => entry.Position == null)
            .ThenBy(entry => relocated != null && relocated.Contains(entry.Group.Id)).ToArray();

        var prepared = groups.Select(entry => new {
            entry.Position,
            Preferred = entry.Position == null ? null :
                topology.Displays.FirstOrDefault(display => display.Id == entry.Position.MonitorId),
            Item = new PlacedGroup { Group = entry.Group, Icon = entry.Position == null ?
                (entry.Group.Compact ? 48 : 40) : Math.Max(24, Math.Min(56, entry.Position.Icon)),
                Collapsed = entry.Position != null && entry.Position.Collapsed }
        }).ToArray();

        // Reserve saved positions before repairing collisions so a fallback cannot
        // claim a slot that another group can still use as saved.
        foreach (var entry in prepared)
            if (entry.Preferred != null)
                TryPlace(entry.Item, entry.Preferred, Math.Max(0, entry.Position.Page), entry.Position, result, true);

        foreach (var entry in prepared)
        {
            var item = entry.Item;
            var savedPosition = entry.Position;
            if (item.Display != null) continue;
            if (entry.Preferred != null &&
                TryPlace(item, entry.Preferred, Math.Max(0, savedPosition.Page), savedPosition, result))
                continue;

            bool placed = false;
            for (int page = 0; page <= result.Count && !placed; page++)
            {
                foreach (Display display in topology.Displays)
                {
                    if (!TryPlace(item, display, page, savedPosition, result)) continue;
                    placed = true;
                    break;
                }
            }
        }
        return prepared.Select(entry => entry.Item).Where(item => item.Display != null).ToList();
    }

    public static Position DragPosition(Topology topology, PlacedGroup group, Rectangle visibleBounds)
    {
        var destination = topology.Displays.OrderByDescending(display => {
            var overlap = Rectangle.Intersect(display.Bounds, visibleBounds);
            return (long)overlap.Width * overlap.Height;
        }).First();
        var position = group.ToPosition();
        position.MonitorId = destination.Id;
        position.X = destination.Logical(visibleBounds.X - destination.Work.X);
        position.Y = destination.Logical(visibleBounds.Y - destination.Work.Y);
        position.Width = group.Display.Logical(visibleBounds.Width);
        if (!group.Collapsed) position.Height = group.Display.Logical(visibleBounds.Height);
        return position;
    }

    public static bool TryDragPosition(Topology topology, IEnumerable<PlacedGroup> placements,
        PlacedGroup group, Rectangle visibleBounds, out Position position)
    {
        position = null;
        if (topology.Displays.Length == 0) return false;
        var requested = DragPosition(topology, group, visibleBounds);
        var destination = topology.Displays.First(display => display.Id == requested.MonitorId);
        var occupied = placements.Where(item => item.Group != group.Group).ToList();
        var candidate = new PlacedGroup { Group = group.Group, Icon = group.Icon, Collapsed = group.Collapsed };
        if (!TryPlace(candidate, destination, group.Page, requested, occupied)) return false;
        position = candidate.ToPosition();
        return true;
    }

    public static bool TryResizePosition(IEnumerable<PlacedGroup> placements, PlacedGroup group,
        Rectangle bounds, out Position position)
    {
        position = null;
        var display = group.Display;
        var requested = group.ToPosition();
        if (group.Collapsed) bounds.Height = group.Bounds.Height;
        requested.X = display.Logical(bounds.X - display.Work.X);
        requested.Y = display.Logical(bounds.Y - display.Work.Y);
        requested.Width = display.Logical(bounds.Width);
        requested.Height = display.Logical(bounds.Height);
        var candidate = new PlacedGroup { Group = group.Group, Icon = group.Icon, Collapsed = group.Collapsed };
        var occupied = placements.Where(item => item.Group != group.Group).ToList();
        if (!TryPlace(candidate, display, group.Page, requested, occupied, true) || candidate.Bounds != bounds) return false;
        position = requested;
        return true;
    }

    public static Rectangle ResizeArea(Display display, Group group)
    {
        int gap = display.Pixels(group.Compact ? 5 : 12);
        Rectangle available = display.Work;
        if (available.Width > gap * 2 && available.Height > gap * 2) available.Inflate(-gap, -gap);
        return available;
    }

    public static int MinimumHeight(int icon, bool compact = false) { return (compact ? 72 : 102) + icon; }

    private static bool TryPlace(PlacedGroup item, Display display, int page, Position saved,
        List<PlacedGroup> placed, bool exactOnly = false)
    {
        Rectangle available = ResizeArea(display, item.Group);
        if (available.Width <= 0 || available.Height <= 0) return false;
        int width = Math.Min(available.Width, display.Pixels(saved == null || !ValidDimension(saved.Width) ? 274 :
            Math.Max(144, Math.Min(1400, saved.Width))));
        int height = Math.Min(available.Height, display.Pixels(saved == null || !ValidDimension(saved.Height) ? 250 :
            Math.Max(MinimumHeight(item.Icon, item.Group.Compact), Math.Min(1000, saved.Height))));
        var occupied = placed.Where(p => p.Page == page && p.Display == display)
            .Select(p => {
                // A pair needs the same separation whichever group is placed first.
                int separation = display.Pixels(item.Group.Compact && p.Group.Compact ? 5 : 12);
                return Rectangle.Inflate(p.Bounds, separation, separation);
            }).ToArray();

        Rectangle? target = null;
        if (saved != null && display.Id == saved.MonitorId)
        {
            int x = display.Work.X + display.Pixels(ValidOffset(saved.X));
            int y = display.Work.Y + display.Pixels(ValidOffset(saved.Y));
            var requested = new Rectangle(Math.Max(available.Left, Math.Min(x, available.Right - width)),
                Math.Max(available.Top, Math.Min(y, available.Bottom - height)), width, height);
            target = requested;
            if (Fits(requested, available, occupied))
                return Commit(item, display, page, requested, placed);
        }

        if (exactOnly) return false;

        var rows = new[] { available.Top }.Concat(occupied.Select(r => r.Bottom));
        var columns = new[] { available.Right - width }.Concat(occupied.Select(r => r.Left - width));
        if (target.HasValue)
        {
            var desired = target.Value;
            rows = rows.Concat(new[] { desired.Y, available.Bottom - height }).Concat(occupied.Select(r => r.Top - height));
            columns = columns.Concat(new[] { desired.X, available.Left }).Concat(occupied.Select(r => r.Right));
            var closest = (from y in rows.Distinct()
                           from x in columns.Distinct()
                           let candidate = new Rectangle(x, y, width, height)
                           where Fits(candidate, available, occupied)
                           orderby Math.Abs((long)x - desired.X) + Math.Abs((long)y - desired.Y), y, x
                           select (Rectangle?)candidate).FirstOrDefault();
            if (closest.HasValue) return Commit(item, display, page, closest.Value, placed);
            return false;
        }

        foreach (int y in rows.Distinct().OrderBy(value => value))
            foreach (int x in columns.Distinct().OrderByDescending(value => value))
            {
                var candidate = new Rectangle(x, y, width, height);
                if (Fits(candidate, available, occupied))
                    return Commit(item, display, page, candidate, placed);
            }
        return false;
    }

    private static bool ValidDimension(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
    }

    private static double ValidOffset(double value)
    {
        return double.IsNaN(value) || double.IsInfinity(value) ? 0 : Math.Max(-16384, Math.Min(16384, value));
    }

    private static bool Fits(Rectangle candidate, Rectangle available, Rectangle[] occupied)
    {
        return available.Contains(candidate) && !occupied.Any(r => r.IntersectsWith(candidate));
    }

    private static bool Commit(PlacedGroup item, Display display, int page, Rectangle bounds,
        List<PlacedGroup> placed)
    {
        item.Display = display;
        item.Page = page;
        item.Bounds = bounds;
        placed.Add(item);
        return true;
    }
}






