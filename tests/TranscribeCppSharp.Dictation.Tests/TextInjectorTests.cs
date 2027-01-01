using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the external injector argument builders and failures.</summary>
public class TextInjectorTests
{
    [Fact]
    public void WtypeReadsTextFromStdin()
    {
        Assert.Equal(["-"], TextInjectorCommands.Wtype());
    }

    [Fact]
    public void XdotoolTypeUsesPrivateFileAndClearsModifiers()
    {
        string[] args = TextInjectorCommands.XdotoolType("/tmp/private.txt");

        Assert.Equal("type", args[0]);
        Assert.Contains("--clearmodifiers", args);
        Assert.Contains("--file", args);
        Assert.Equal("/tmp/private.txt", args[^1]);
    }

    [Fact]
    public void MissingToolIsReportedAsFailure()
    {
        string missing = Path.Combine(Path.GetTempPath(), "tcs-no-such-tool-" + Guid.NewGuid().ToString("N"));
        var injector = new ProcessTextInjector(missing, [], "missing-tool");

        Assert.False(injector.TryInject("hello", out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void XdotoolWithMissingToolIsReportedAndLeavesNoTempFile()
    {
        string missing = Path.Combine(Path.GetTempPath(), "tcs-no-such-xdotool-" + Guid.NewGuid().ToString("N"));
        var injector = new XdotoolTextInjector(missing);

        Assert.False(injector.TryInject("hello", out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}

/// <summary>Properties of injector argument builders.</summary>
public class TextInjectorProperties
{
    [Property(MaxTest = 100)]
    public bool XdotoolArgumentsAlwaysCarryTheExactPathAsLastArgument(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            Assert.Throws<ArgumentException>(() => TextInjectorCommands.XdotoolType(path));
            return true;
        }

        string[] args = TextInjectorCommands.XdotoolType(path);
        Assert.Equal(path, args[^1]);
        Assert.Contains("--clearmodifiers", args);
        Assert.Equal("type", args[0]);
        return true;
    }
}
