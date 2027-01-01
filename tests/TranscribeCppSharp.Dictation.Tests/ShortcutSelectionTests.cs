using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the hold-mode fallback when a backend has no key release.</summary>
public class ShortcutSelectionTests
{
    [Fact]
    public void HoldIsKeptWhenTheBackendReportsRelease()
    {
        Assert.Equal(ShortcutMode.Hold, ShortcutSelection.EffectiveMode(ShortcutMode.Hold, supportsRelease: true));
        Assert.Null(ShortcutSelection.FallbackMessage(ShortcutMode.Hold, supportsRelease: true));
    }

    [Fact]
    public void HoldFallsBackToToggleWithoutRelease()
    {
        Assert.Equal(ShortcutMode.Toggle, ShortcutSelection.EffectiveMode(ShortcutMode.Hold, supportsRelease: false));
        Assert.NotNull(ShortcutSelection.FallbackMessage(ShortcutMode.Hold, supportsRelease: false));
        Assert.Contains("toggle", ShortcutSelection.FallbackMessage(ShortcutMode.Hold, supportsRelease: false), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToggleIsNeverChanged()
    {
        Assert.Equal(ShortcutMode.Toggle, ShortcutSelection.EffectiveMode(ShortcutMode.Toggle, supportsRelease: false));
        Assert.Equal(ShortcutMode.Toggle, ShortcutSelection.EffectiveMode(ShortcutMode.Toggle, supportsRelease: true));
        Assert.Null(ShortcutSelection.FallbackMessage(ShortcutMode.Toggle, supportsRelease: false));
    }
}

/// <summary>Properties of the effective-mode selection.</summary>
public class ShortcutSelectionProperties
{
    private static ShortcutMode ModeFor(int seed) => ((seed & 0x7FFFFFFF) % 2) == 0 ? ShortcutMode.Toggle : ShortcutMode.Hold;

    [Property(MaxTest = 200)]
    public bool EffectiveModeIsHoldOnlyWhenRequestedAndSupported(int modeSeed, bool supportsRelease)
    {
        ShortcutMode requested = ModeFor(modeSeed);
        ShortcutMode effective = ShortcutSelection.EffectiveMode(requested, supportsRelease);
        bool fallback = ShortcutSelection.FallbackMessage(requested, supportsRelease) is not null;

        Assert.Equal(requested == ShortcutMode.Hold && supportsRelease, effective == ShortcutMode.Hold);
        Assert.Equal(requested == ShortcutMode.Hold && !supportsRelease, fallback);
        return true;
    }
}
