using System;

// UI timers sample display geometry. Event hints also hold a previously seen topology
// through the period in which Windows may briefly report the old configuration.
internal sealed class DisplayTransition
{
    private const long MinimumStableMilliseconds = 850;
    private const long EventQuietMilliseconds = 1100;
    private long quietUntil;
    private long candidateSince;
    private string candidate;
    public bool Pending { get; private set; }

    public void MarkChanged(long now)
    {
        quietUntil = now + EventQuietMilliseconds;
        candidate = null;
        Pending = true;
    }

    public bool Observe(Topology observed, Topology active, long now, bool dragging)
    {
        if (observed.Displays.Length == 0)
        {
            candidate = null;
            Pending = true;
            return false;
        }
        bool same = active != null && observed.GeometryKey == active.GeometryKey;
        if (same && !Pending) return false;
        if (candidate != observed.GeometryKey)
        {
            candidate = observed.GeometryKey;
            candidateSince = now;
        }
        Pending = true;
        if (dragging || now < quietUntil || now - candidateSince < MinimumStableMilliseconds) return false;

        Pending = false;
        candidate = null;
        return !same;
    }

    public bool CanSave(Topology observed, Topology active, bool eventWaiting)
    {
        return !Pending && !eventWaiting && active != null && observed.Displays.Length > 0 &&
            observed.GeometryKey == active.GeometryKey;
    }
}
