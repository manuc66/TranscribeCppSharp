using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of the paste backend decision over all environment combinations.</summary>
public class PastePlannerProperties
{
    private static PasteOs OsFor(int seed) => ((seed & 0x7FFFFFFF) % 3) switch
    {
        0 => PasteOs.Windows,
        1 => PasteOs.Linux,
        _ => PasteOs.Other,
    };

    private static string? OptionalPath(int seed) => (seed & 1) == 0 ? null : "/usr/bin/tool";

    [Property(MaxTest = 400)]
    public bool PlanIsDeterministicAndAlwaysExplainsItself(
        int osSeed, bool wayland, bool x11, int wtypeSeed, int xdotoolSeed, bool enabled)
    {
        var env = new PasteEnvironment(
            OsFor(osSeed),
            wayland,
            x11,
            OptionalPath(wtypeSeed),
            OptionalPath(xdotoolSeed),
            enabled);

        PastePlan first = PastePlanner.Plan(env);
        PastePlan second = PastePlanner.Plan(env);

        Assert.Equal(first, second);
        Assert.False(string.IsNullOrWhiteSpace(first.Reason));

        bool needsTool = first.Backend is PasteBackend.WaylandWtype or PasteBackend.X11Xdotool;
        Assert.Equal(needsTool, first.ToolPath is not null);

        return true;
    }

    [Property(MaxTest = 200)]
    public bool DisabledNeverInjects(int osSeed, bool wayland, bool x11, int wtypeSeed, int xdotoolSeed)
    {
        var env = new PasteEnvironment(
            OsFor(osSeed),
            wayland,
            x11,
            OptionalPath(wtypeSeed),
            OptionalPath(xdotoolSeed),
            AutoPasteEnabled: false);

        Assert.Equal(PasteBackend.ClipboardOnly, PastePlanner.Plan(env).Backend);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool LinuxWaylandNeedsWtypeAndX11NeedsXdotool(bool wayland, bool x11, bool hasWtype, bool hasXdotool)
    {
        var env = new PasteEnvironment(
            PasteOs.Linux,
            wayland,
            x11,
            hasWtype ? "/usr/bin/wtype" : null,
            hasXdotool ? "/usr/bin/xdotool" : null,
            AutoPasteEnabled: true);

        PastePlan plan = PastePlanner.Plan(env);
        if (wayland)
        {
            Assert.Equal(hasWtype ? PasteBackend.WaylandWtype : PasteBackend.ClipboardOnly, plan.Backend);
        }
        else if (x11)
        {
            Assert.Equal(hasXdotool ? PasteBackend.X11Xdotool : PasteBackend.ClipboardOnly, plan.Backend);
        }
        else
        {
            Assert.Equal(PasteBackend.ClipboardOnly, plan.Backend);
        }

        return true;
    }
}
