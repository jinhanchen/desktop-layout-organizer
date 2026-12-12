using System.Drawing;
using System.Windows.Forms;

internal sealed partial class Organizer
{
    public AppearanceSettings Appearance { get { return data.Appearance.Copy(); } }
    internal int GroupTransparency { get { return data.Appearance.Transparency; } }

    internal Color GroupAccent(Group group)
    {
        return AppearanceStyle.EffectiveColor(data.Appearance, group);
    }

    public bool SetAppearance(AppearanceSettings value, IWin32Window owner)
    {
        if (value == null) return false;
        var previous = data.Appearance;
        if (value.Blur == previous.Blur && value.Transparency == previous.Transparency &&
            value.Tint == previous.Tint) return true;
        data.Appearance = value.Copy();
        if (!Write(() => data.Appearance = previous, owner)) return false;
        FrostRevision++;
        foreach (var window in windows.ToArray()) window.RefreshPanel();
        if (manager != null)
        {
            manager.SyncGroups();
            manager.Invalidate(true);
        }
        return true;
    }

    public bool SetGroupAppearance(Group group, string symbol, string tint, IWin32Window owner)
    {
        if (!data.Groups.Contains(group)) return false;
        string previousSymbol = group.Symbol, previousColor = group.AccentColor;
        group.Symbol = symbol;
        group.AccentColor = tint;
        if (group.Symbol == previousSymbol && group.AccentColor == previousColor) return true;
        if (!Write(delegate { group.Symbol = previousSymbol; group.AccentColor = previousColor; }, owner))
            return false;
        foreach (var window in windows.ToArray())
            if (window.Group == group) window.RefreshPanel();
        if (manager != null) manager.SyncGroups();
        return true;
    }
}
