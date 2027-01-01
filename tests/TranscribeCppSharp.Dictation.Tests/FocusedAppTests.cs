using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for parsing focused-app ids and choosing the detector.</summary>
public class FocusedAppTests
{
    [Theory]
    [InlineData("Code\n", "Code")]
    [InlineData("  firefox  ", "firefox")]
    [InlineData("\n org.gnome.Terminal \n", "org.gnome.Terminal")]
    [InlineData("", null)]
    [InlineData("  \n\t ", null)]
    public void XdotoolClassNameIsTrimmedToTheFirstNonEmptyLine(string output, string? expected)
    {
        Assert.Equal(expected, FocusedAppId.FromXdotoolClassName(output));
    }

    [Fact]
    public void WindowsPlanUsesTheForegroundWindow()
    {
        var env = new FocusEnvironment(PasteOs.Windows, WaylandSession: false, X11Session: false, XdotoolPath: null);
        FocusPlan plan = FocusPlanner.Plan(env);

        Assert.Equal(FocusBackend.WindowsForeground, plan.Backend);
        Assert.Null(plan.ToolPath);
        Assert.False(string.IsNullOrWhiteSpace(plan.Reason));
    }

    [Fact]
    public void X11PlanUsesXdotoolWhenPresent()
    {
        var env = new FocusEnvironment(PasteOs.Linux, WaylandSession: false, X11Session: true, XdotoolPath: "/usr/bin/xdotool");
        FocusPlan plan = FocusPlanner.Plan(env);

        Assert.Equal(FocusBackend.X11Xdotool, plan.Backend);
        Assert.Equal("/usr/bin/xdotool", plan.ToolPath);
    }

    [Fact]
    public void WaylandHasNoFocusedAppBackend()
    {
        var env = new FocusEnvironment(PasteOs.Linux, WaylandSession: true, X11Session: true, XdotoolPath: "/usr/bin/xdotool");
        FocusPlan plan = FocusPlanner.Plan(env);

        Assert.Equal(FocusBackend.None, plan.Backend);
        Assert.Contains("Wayland", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void X11WithoutXdotoolHasNoBackendAndExplainsWhy()
    {
        var env = new FocusEnvironment(PasteOs.Linux, WaylandSession: false, X11Session: true, XdotoolPath: null);
        FocusPlan plan = FocusPlanner.Plan(env);

        Assert.Equal(FocusBackend.None, plan.Backend);
        Assert.Contains("xdotool", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Properties of focused-app parsing and detection planning.</summary>
public class FocusedAppProperties
{
    [Property(MaxTest = 300)]
    public bool XdotoolOutputNormalizationNeverThrowsAndIsStable(string? output)
    {
        string? first = FocusedAppId.FromXdotoolClassName(output);
        if (first is not null)
        {
            Assert.Equal(first, first.Trim());
            Assert.DoesNotContain('\n', first);
            Assert.DoesNotContain('\r', first);
            Assert.False(string.IsNullOrWhiteSpace(first));
            Assert.Equal(first, FocusedAppId.FromXdotoolClassName(first));
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool OnlyWindowsOrX11WithXdotoolGetABackend(int osSeed, bool wayland, bool x11, bool hasXdotool)
    {
        PasteOs os = ((osSeed & 0x7FFFFFFF) % 3) switch
        {
            0 => PasteOs.Windows,
            1 => PasteOs.Linux,
            _ => PasteOs.Other,
        };
        var env = new FocusEnvironment(os, wayland, x11, hasXdotool ? "/usr/bin/xdotool" : null);

        FocusPlan plan = FocusPlanner.Plan(env);

        Assert.False(string.IsNullOrWhiteSpace(plan.Reason));
        if (os == PasteOs.Windows)
        {
            Assert.Equal(FocusBackend.WindowsForeground, plan.Backend);
        }
        else if (os == PasteOs.Linux && !wayland && x11 && hasXdotool)
        {
            Assert.Equal(FocusBackend.X11Xdotool, plan.Backend);
            Assert.Equal("/usr/bin/xdotool", plan.ToolPath);
        }
        else
        {
            Assert.Equal(FocusBackend.None, plan.Backend);
            Assert.Null(plan.ToolPath);
        }

        return true;
    }
}
