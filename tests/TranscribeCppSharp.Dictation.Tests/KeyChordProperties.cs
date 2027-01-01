using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>
/// Properties of shortcut chord parsing and X11 keysym name mapping.
/// </summary>
public class KeyChordProperties
{
    private static readonly string[] KeyNames = ["Space", "Enter", "Esc", "Tab", "F1", "F12", "a", "Z", "7", "Return"];

    private static readonly string[] ModifierNames = ["Ctrl", "Control", "Alt", "Shift", "Super", "Win", "Meta"];

    [Property(MaxTest = 300)]
    public bool ValidChordsRoundTripThroughToString(int modifierSeed, int keySeed, int orderSeed)
    {
        int modifierCount = 1 + ((modifierSeed & 0x7FFFFFFF) % 3);
        var parts = new List<string>();
        for (int i = 0; i < modifierCount; i++)
        {
            int index = ((modifierSeed >> (i * 3)) & 0x7FFFFFFF) % ModifierNames.Length;
            parts.Add(ModifierNames[index]);
        }

        string key = KeyNames[(keySeed & 0x7FFFFFFF) % KeyNames.Length];
        // Rotate the token order so the key can appear anywhere; the last token is
        // the key only when the parser treats trailing modifiers as an error, so
        // keep the key last and permute modifiers.
        int rotate = ((orderSeed >> 8) & 0x7FFFFFFF) % parts.Count;
        string[] reordered = parts.Skip(rotate).Concat(parts.Take(rotate)).ToArray();
        string text = string.Join("+", reordered) + "+" + key;

        Assert.True(KeyChord.TryParse(text, out KeyChord chord, out string? error), error ?? text);
        Assert.Null(error);
        Assert.Equal(key, chord.Key);
        Assert.NotEqual(KeyModifiers.None, chord.Modifiers);

        string formatted = chord.ToString();
        Assert.True(KeyChord.TryParse(formatted, out KeyChord reparsed, out _));
        Assert.Equal(chord, reparsed);

        // Canonical form must be stable under another round trip.
        Assert.Equal(formatted, reparsed.ToString());

        return true;
    }

    [Property(MaxTest = 300)]
    public bool ArbitraryTextTryParseNeverThrowsAndAcceptedChordsReparse(string? text)
    {
        bool parsed = KeyChord.TryParse(text, out KeyChord chord, out string? error);

        if (!parsed)
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
            return true;
        }

        Assert.Null(error);
        Assert.NotEqual(KeyModifiers.None, chord.Modifiers);
        Assert.False(string.IsNullOrWhiteSpace(chord.Key));
        Assert.True(KeyChord.TryParse(chord.ToString(), out KeyChord reparsed, out _));
        Assert.Equal(chord, reparsed);

        return true;
    }

    [Property(MaxTest = 200)]
    public bool DuplicateAndCaseVariantModifiersDoNotChangeTheChord(int seed)
    {
        string modifier = ModifierNames[(seed & 0x7FFFFFFF) % ModifierNames.Length];
        string shuffled = modifier.ToUpperInvariant();

        Assert.True(KeyChord.TryParse($"{modifier}+{shuffled}+Space", out KeyChord chord, out _));
        Assert.True(KeyChord.TryParse($"{modifier}+Space", out KeyChord single, out _));

        Assert.Equal(single, chord);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool KeysymNameIsNeverEmptyForAcceptedKeys(int seed)
    {
        string key = KeyNames[(seed & 0x7FFFFFFF) % KeyNames.Length];
        Assert.True(KeyChord.TryParse("Ctrl+" + key, out KeyChord chord, out _));

        string keysym = KeyChord.KeysymName(chord.Key);
        Assert.False(string.IsNullOrWhiteSpace(keysym));
        Assert.Equal(keysym, KeyChord.KeysymName(keysym));

        return true;
    }
}
