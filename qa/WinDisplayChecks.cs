using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using Backend = WindowsDisplayConfig;

internal static class WinDisplayChecks
{
    private static int Main()
    {
        try
        {
            Check(Marshal.SizeOf(typeof(Backend.Path)) == 72 && Marshal.SizeOf(typeof(Backend.Mode)) == 64,
                "Win32 path and mode ABI sizes");
            SimulatedDriverChecks();
            // These two operations are read-only. Any APPLY case above is exclusively on FakeDriver.
            var live = new Backend();
            var before = live.Read();
            Check(before.Count > 0 && before.Count(s => s.Primary) == 1 && before.All(s =>
                !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.Id) && s.Dpi > 0 &&
                s.WorkWidth > 0 && s.WorkHeight > 0), "live monitor identity, desktop geometry and work areas");
            live.Validate(before);
            Console.WriteLine("PASS Windows validated the live configuration without applying it (" + before.Count + " displays)");
            if (before.Count == 2)
            {
                var shifted = before.Select(s => s.Copy()).ToList();
                var main = shifted.Single(s => s.Primary);
                var other = shifted.Single(s => !s.Primary);
                other.X = main.Width;
                other.Y = 0;
                live.Validate(shifted);
                Console.WriteLine("PASS Windows validated an extended layout without applying it");
                var changedPrimary = before.Select(s => s.Copy()).ToList();
                var formerlyPrimary = changedPrimary.Single(s => s.Primary);
                var nextPrimary = changedPrimary.Single(s => !s.Primary);
                formerlyPrimary.Primary = false;
                nextPrimary.Primary = true;
                nextPrimary.X = nextPrimary.Y = formerlyPrimary.Y = 0;
                formerlyPrimary.X = nextPrimary.Width;
                live.Validate(changedPrimary);
                Console.WriteLine("PASS Windows validated an exchange of the primary display without applying it");
                foreach (bool primary in new[] { true, false })
                foreach (int degrees in new[] { 90, 180, 270 })
                {
                    var rotated = before.Select(s => s.Copy()).ToList();
                    var target = rotated.Single(s => s.Primary == primary);
                    target.Rotation = (target.Rotation + degrees) % 360;
                    if (degrees != 180)
                    {
                        int width = target.Width;
                        target.Width = target.Height;
                        target.Height = width;
                    }
                    var secondary = rotated.Single(s => !s.Primary);
                    secondary.X = rotated.Single(s => s.Primary).Width;
                    secondary.Y = 0;
                    live.Validate(rotated);
                    Console.WriteLine("PASS Windows validated " + (primary ? "primary" : "secondary") +
                        " screen rotated " + degrees + " degrees without applying it");
                }
                other.Width = 1280;
                other.Height = 720;
                CheckOptionalMode(live, shifted, "1280x720");
                other.Width = 720;
                other.Height = 1280;
                other.Rotation = (other.Rotation + 90) % 360;
                CheckOptionalMode(live, shifted, "720x1280 portrait");
            }
            Check(ScreenSnapshots.SameModes(before, live.Read(), true), "live screens retain the original configuration after all validation");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void CheckOptionalMode(Backend live, List<SavedScreen> desired, string kind)
    {
        try { live.Validate(desired); Console.WriteLine("INFO Windows validated " + kind + " without applying it"); }
        catch (InvalidOperationException error) { Console.WriteLine("INFO unsupported " + kind + ": " + error.Message); }
    }

    private static void SimulatedDriverChecks()
    {
        var fake = new FakeDriver();
        var backend = new Backend(fake);
        var initial = backend.Read();
        var desired = initial.Select(s => s.Copy()).Reverse().ToList();
        var a = desired.Single(s => s.Id == "panel-A");
        var b = desired.Single(s => s.Id == "panel-B");
        a.Primary = false; a.X = -1080; a.Y = 32; a.Rotation = 90; a.Width = 1080; a.Height = 1920;
        b.Primary = true; b.X = b.Y = 0; b.Width = 1280; b.Height = 720; b.Rotation = 180;
        backend.Validate(desired);
        Check(fake.Calls.SequenceEqual(new[] { 0x28060u }), "validate sends only the strict driver validation flag");
        fake.Calls.Clear();
        fake.Luid = 42;
        backend.Apply(desired);
        Check(fake.Calls.SequenceEqual(new[] { 0x28060u, 0x282a0u }) && fake.Last.Paths.All(p => p.Source.Adapter.Low == 42),
            "apply re-reads current LUIDs, validates, then commits all active paths in one call");
        Check(fake.Last.Modes[0].X == -1080 && fake.Last.Modes[0].Width == 1080 && fake.Last.Paths[0].Target.Rotation == 2 &&
            fake.Last.Modes[1].X == 0 && fake.Last.Modes[1].Width == 1280 && fake.Last.Paths[1].Target.Rotation == 3,
            "monitor IDs determine resolution, rotation, primary origin and placement independently of list order");
        Check(fake.Last.Modes[0].PixelFormat == 4 && fake.Last.Paths[0].Target.ModeIndex == uint.MaxValue &&
            fake.Last.Paths[1].Target.ModeIndex == uint.MaxValue && fake.Last.Paths.All(p => p.Target.RefreshNumerator == 60000 &&
            p.Target.RefreshDenominator == 1001 && p.Target.Scaling == 1),
            "modified modes preserve pixel format, fractional refresh and path scaling");
        fake.PreRotated = true;
        fake.Calls.Clear();
        backend.Apply(desired);
        Check(fake.GdiChecks == 1 && fake.Calls.SequenceEqual(new[] { 0x28060u, 0x28060u, 0x282a0u }) &&
            fake.Last.Modes[0].Width == 1920 && fake.Last.Modes[0].Height == 1080 && fake.Last.Paths[0].Target.Rotation == 2 &&
            fake.Last.Paths[0].Target.ModeIndex == 2, "scan-oriented driver checks exact portrait GDI mode and preserves signal timing");
        fake.GdiReject = true;
        fake.Calls.Clear();
        Reject(() => backend.Apply(desired), "driver cannot guarantee the rotated GDI geometry");
        Check(fake.Calls.SequenceEqual(new[] { 0x28060u }), "unsupported GDI mode cannot reach apply");
        fake.PreRotated = fake.GdiReject = false;
        fake.Calls.Clear();
        Reject(() => backend.Apply(desired.Take(1).ToList()), "absent requested screen");
        Reject(() => backend.Apply(desired.Concat(new[] { a.Copy() }).ToList()), "extra requested screen");
        var duplicate = desired.Select(s => s.Copy()).ToList(); duplicate[0].Id = duplicate[1].Id;
        Reject(() => backend.Apply(duplicate), "duplicate saved ID");
        var unknown = desired.Select(s => s.Copy()).ToList(); unknown[0].Id = "disconnected";
        Reject(() => backend.Apply(unknown), "replacement display with the same count");
        var wrongPrimary = desired.Select(s => s.Copy()).ToList(); wrongPrimary.ForEach(s => s.Primary = false);
        Reject(() => backend.Apply(wrongPrimary), "missing primary");
        var overlap = initial.Select(s => s.Copy()).ToList(); overlap[1].X = 12;
        Reject(() => backend.Apply(overlap), "overlapping extended desktops");
        var gap = initial.Select(s => s.Copy()).ToList(); gap[1].X += 42;
        Reject(() => backend.Apply(gap), "gap that would let GDI move a screen");
        var invalid = initial.Select(s => s.Copy()).ToList(); invalid[0].Rotation = 135;
        Reject(() => backend.Apply(invalid), "unsupported orientation");
        fake.Clone = true;
        Reject(() => backend.Apply(initial), "mirror source");
        fake.Clone = false;
        fake.Unavailable = true;
        Reject(() => backend.Apply(initial), "active but unplugged target");
        fake.Unavailable = false;
        Check(fake.Calls.Count == 0, "invalid captures never reach the driver");
        fake.Error = 1610;
        Reject(() => backend.Apply(initial), "driver rejects a mode");
        Check(fake.Calls.SequenceEqual(new[] { 0x28060u }), "driver rejection blocks every apply call");
        fake.Error = 0;
        fake.Calls.Clear();
        fake.ChangeDuringValidation = true;
        Reject(() => backend.Apply(initial), "display path changes between validation and commit");
        Check(fake.Calls.SequenceEqual(new[] { 0x28060u }), "stale paths cannot reach apply");
    }

    private sealed class FakeDriver : Backend.IDriver
    {
        public readonly List<uint> Calls = new List<uint>();
        public Backend.State Last;
        public uint Luid = 1;
        public bool Clone, Unavailable, PreRotated, GdiReject, ChangeDuringValidation;
        public int Error, GdiChecks;

        public Backend.State Query()
        {
            var state = new Backend.State { Paths = new Backend.Path[2], Modes = new Backend.Mode[4],
                Ids = new[] { "panel-A", "panel-B" }, Names = new[] { "Display A", "Display B" },
                Displays = new Display[2], Awareness = 0x28000 };
            var adapter = new Backend.Luid { Low = Luid };
            for (uint i = 0; i < 2; i++)
            {
                var rect = new Rectangle((int)i * 1920, 0, 1920, 1080);
                state.Displays[i] = new Display { Id = state.Ids[i], Primary = i == 0, Bounds = rect, Work = rect, Dpi = 96 };
                state.Paths[i] = new Backend.Path { Flags = 1, Source = new Backend.Source { Id = i, ModeIndex = i, Adapter = adapter },
                    Target = new Backend.Target { Id = i + 10, Adapter = adapter, Available = 1, ModeIndex = i + 2,
                        Rotation = 1, RefreshNumerator = 60000, RefreshDenominator = 1001, Scan = 1, Scaling = 1 } };
                state.Modes[i] = new Backend.Mode { Type = 1, Adapter = adapter, Id = i, X = rect.X, Width = rect.Width,
                    Height = rect.Height, PixelFormat = 4 };
                state.Modes[i + 2] = new Backend.Mode { Type = 2, Adapter = adapter, Id = i + 10 };
            }
            if (Clone) state.Paths[1].Source = state.Paths[0].Source;
            if (Unavailable) state.Paths[1].Target.Available = 0;
            return state;
        }

        public int Set(Backend.State state, uint flags)
        {
            Calls.Add(flags);
            Last = state;
            if (ChangeDuringValidation && (flags & Backend.ValidateOnly) != 0) Luid++;
            return PreRotated && state.Modes[0].Width == 1080 ? 1610 : Error;
        }
        public void TestDesktopMode(Backend.State state, int index, SavedScreen desired)
        {
            GdiChecks++;
            Check(desired.Width == 1080 && desired.Height == 1920 && desired.Rotation == 90,
                "GDI test receives exact desktop dimensions and rotation");
            if (GdiReject) throw new InvalidOperationException("Simulated GDI rejection.");
        }
    }

    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (InvalidOperationException) { Console.WriteLine("PASS rejected " + name); return; }
        throw new InvalidOperationException("Expected rejection: " + name);
    }

    private static void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
}
