using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for choosing the auto-paste backend.</summary>
public class PastePlannerTests
{
    private static readonly PasteEnvironment WindowsEnabled =
        new(PasteOs.Windows, WaylandSession: false, X11Session: false, WtypePath: null, XdotoolPath: null, AutoPasteEnabled: true);

    [Fact]
    public void WindowsEnabledUsesSendInput()
    {
        PastePlan plan = PastePlanner.Plan(WindowsEnabled);

        Assert.Equal(PasteBackend.WindowsSendInput, plan.Backend);
        Assert.Null(plan.ToolPath);
        Assert.False(string.IsNullOrWhiteSpace(plan.Reason));
    }

    [Fact]
    public void DisabledAlwaysFallsBackToClipboard()
    {
        PastePlan plan = PastePlanner.Plan(WindowsEnabled with { AutoPasteEnabled = false });

        Assert.Equal(PasteBackend.ClipboardOnly, plan.Backend);
        Assert.Contains("disabled", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WaylandUsesWtypeWhenPresent()
    {
        var env = new PasteEnvironment(PasteOs.Linux, WaylandSession: true, X11Session: false, "/usr/bin/wtype", null, true);
        PastePlan plan = PastePlanner.Plan(env);

        Assert.Equal(PasteBackend.WaylandWtype, plan.Backend);
        Assert.Equal("/usr/bin/wtype", plan.ToolPath);
    }

    [Fact]
    public void WaylandWithoutWtypeFallsBackToClipboard()
    {
        var env = new PasteEnvironment(PasteOs.Linux, WaylandSession: true, X11Session: false, null, "/usr/bin/xdotool", true);
        PastePlan plan = PastePlanner.Plan(env);

        Assert.Equal(PasteBackend.ClipboardOnly, plan.Backend);
        Assert.Contains("wtype", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void X11UsesXdotoolWhenPresent()
    {
        var env = new PasteEnvironment(PasteOs.Linux, WaylandSession: false, X11Session: true, null, "/usr/bin/xdotool", true);
        PastePlan plan = PastePlanner.Plan(env);

        Assert.Equal(PasteBackend.X11Xdotool, plan.Backend);
        Assert.Equal("/usr/bin/xdotool", plan.ToolPath);
    }

    [Fact]
    public void X11WithoutXdotoolFallsBackToClipboard()
    {
        var env = new PasteEnvironment(PasteOs.Linux, WaylandSession: false, X11Session: true, null, null, true);
        PastePlan plan = PastePlanner.Plan(env);

        Assert.Equal(PasteBackend.ClipboardOnly, plan.Backend);
        Assert.Contains("xdotool", plan.Reason, StringComparison.OrdinalIgnoreCase);
    }
}
