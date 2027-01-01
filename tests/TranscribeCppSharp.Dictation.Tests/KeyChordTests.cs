using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>
/// Example tests for parsing and formatting shortcut chords.
/// </summary>
public class KeyChordTests
{
    [Fact]
    public void ParseDefaultChord()
    {
        Assert.True(KeyChord.TryParse("Ctrl+Alt+Space", out KeyChord chord, out string? error));
        Assert.Null(error);
        Assert.Equal(KeyModifiers.Ctrl | KeyModifiers.Alt, chord.Modifiers);
        Assert.Equal("Space", chord.Key);
        Assert.Equal("Ctrl+Alt+Space", chord.ToString());
    }

    [Fact]
    public void ParseIsOrderAndCaseInsensitiveAndCanonicalizesOutput()
    {
        Assert.True(KeyChord.TryParse(" alt + CTRL + space ", out KeyChord first, out _));
        Assert.True(KeyChord.TryParse("Control+Alt+space", out KeyChord second, out _));

        Assert.Equal(first, second);
        Assert.Equal(KeyModifiers.Ctrl | KeyModifiers.Alt, first.Modifiers);
        Assert.Equal("Ctrl+Alt+space", first.ToString());
    }

    [Fact]
    public void ParseAcceptsPlatformSynonymModifiers()
    {
        Assert.True(KeyChord.TryParse("Win+Shift+F1", out KeyChord chord, out _));
        Assert.Equal(KeyModifiers.Super | KeyModifiers.Shift, chord.Modifiers);
        Assert.Equal("Shift+Super+F1", chord.ToString());
    }

    [Fact]
    public void ParseDuplicateModifiersCollapse()
    {
        Assert.True(KeyChord.TryParse("Ctrl+Ctrl+Space", out KeyChord chord, out _));
        Assert.Equal(KeyModifiers.Ctrl, chord.Modifiers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Space")]
    [InlineData("Ctrl+")]
    [InlineData("+Space")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Alt+")]
    [InlineData("Hyper+Space")]
    [InlineData("Ctrl++Space")]
    public void TryParseRejectsInvalidChords(string? text)
    {
        Assert.False(KeyChord.TryParse(text, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("Space", "space")]
    [InlineData("space", "space")]
    [InlineData("Enter", "Return")]
    [InlineData("ESC", "Escape")]
    [InlineData("Esc", "Escape")]
    [InlineData("Tab", "Tab")]
    [InlineData("F1", "F1")]
    [InlineData("a", "a")]
    [InlineData("7", "7")]
    public void KeysymNameMapsDisplayNamesToX11Names(string key, string expected)
    {
        Assert.Equal(expected, KeyChord.KeysymName(key));
    }
}
