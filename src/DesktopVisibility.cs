internal sealed class DesktopVisibility
{
    private const long FocusGraceMilliseconds = 950;
    private long? unfocusedSince;
    public bool Visible { get; private set; }

    public bool Observe(long now, bool onDesktop, bool held, bool layoutChanging)
    {
        if (layoutChanging)
        {
            unfocusedSince = null;
        }
        else if (onDesktop || held)
        {
            unfocusedSince = null;
            Visible = true;
        }
        else if (Visible)
        {
            if (!unfocusedSince.HasValue) unfocusedSince = now;
            if (now - unfocusedSince.Value >= FocusGraceMilliseconds) Visible = false;
        }
        return Visible;
    }
}
