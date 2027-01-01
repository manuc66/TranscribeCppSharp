using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of the chord-to-X11-modifier mapping.</summary>
public class X11ModifierMasksTests
{
    [Fact]
    public void DefaultChordMapsToControlAndAlt()
    {
        Assert.Equal(X11ModifierMasks.ControlMask | X11ModifierMasks.Mod1Mask, X11ModifierMasks.ToMask(KeyModifiers.Ctrl | KeyModifiers.Alt));
        Assert.Equal(0, X11ModifierMasks.ToMask(KeyModifiers.None));
    }

    [Property(MaxTest = 200)]
    public bool ToMaskIsTheUnionOfIndividualBits(int firstSeed, int secondSeed)
    {
        var first = (KeyModifiers)((firstSeed & 0x7FFFFFFF) % 16);
        var second = (KeyModifiers)((secondSeed & 0x7FFFFFFF) % 16);
        Assert.Equal(
            X11ModifierMasks.ToMask(first) | X11ModifierMasks.ToMask(second),
            X11ModifierMasks.ToMask(first | second));
        return true;
    }

    [Property(MaxTest = 200)]
    public bool WithLockVariantsAreFourDistinctSupersets(int baseSeed)
    {
        int baseMask = baseSeed & (X11ModifierMasks.ControlMask | X11ModifierMasks.Mod1Mask | X11ModifierMasks.Mod4Mask);
        int[] variants = X11ModifierMasks.WithLockVariants(baseMask);

        Assert.Equal(4, variants.Length);
        Assert.Equal(4, variants.Distinct().Count());
        foreach (int variant in variants)
        {
            Assert.Equal(baseMask, variant & baseMask);
        }

        Assert.Contains(baseMask, variants);
        Assert.Contains(baseMask | X11ModifierMasks.LockMask, variants);
        Assert.Contains(baseMask | X11ModifierMasks.Mod2Mask, variants);
        Assert.Contains(baseMask | X11ModifierMasks.LockMask | X11ModifierMasks.Mod2Mask, variants);
        return true;
    }
}
