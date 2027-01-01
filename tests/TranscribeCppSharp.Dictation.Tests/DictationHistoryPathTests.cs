using FsCheck.Xunit;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for resolving the dictation history directory.</summary>
public class DictationHistoryPathTests
{
    private static readonly string Root = Path.GetTempPath();
    private static readonly string Xdg = Path.Combine(Root, "xdg-data");
    private static readonly string Home = Path.Combine(Root, "home-user");
    private static readonly string LocalAppData = Path.Combine(Root, "local-app-data");

    [Fact]
    public void ExplicitOrEnvironmentOverrideWins()
    {
        string explicitDir = Path.Combine(Root, "explicit-history");
        Assert.Equal(
            Path.GetFullPath(explicitDir),
            DictationHistoryPath.Resolve(explicitDir, HistoryOs.Linux, Xdg, Home, LocalAppData));

        string envDir = Path.Combine(Root, "env-history");
        Assert.Equal(
            Path.GetFullPath(envDir),
            DictationHistoryPath.Resolve(null, HistoryOs.Windows, null, Home, LocalAppData, envDir));
    }

    [Fact]
    public void LinuxUsesXdgDataHomeWhenAbsolute()
    {
        Assert.Equal(
            Path.Combine(Xdg, "TranscribeCppSharp", "dictation-history"),
            DictationHistoryPath.Resolve(null, HistoryOs.Linux, Xdg, Home, null));
    }

    [Fact]
    public void LinuxFallsBackToLocalShare()
    {
        Assert.Equal(
            Path.Combine(Home, ".local", "share", "TranscribeCppSharp", "dictation-history"),
            DictationHistoryPath.Resolve(null, HistoryOs.Linux, null, Home, null));
        Assert.Equal(
            Path.Combine(Home, ".local", "share", "TranscribeCppSharp", "dictation-history"),
            DictationHistoryPath.Resolve(null, HistoryOs.Linux, "relative", Home, null));
    }

    [Fact]
    public void WindowsUsesLocalAppDataThenProfileFallback()
    {
        Assert.Equal(
            Path.Combine(LocalAppData, "TranscribeCppSharp", "dictation-history"),
            DictationHistoryPath.Resolve(null, HistoryOs.Windows, null, Home, LocalAppData));
        Assert.Equal(
            Path.Combine(Home, "AppData", "Local", "TranscribeCppSharp", "dictation-history"),
            DictationHistoryPath.Resolve(null, HistoryOs.Windows, null, Home, null));
    }

    [Fact]
    public void MissingHomeIsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => DictationHistoryPath.Resolve(null, HistoryOs.Linux, null, null, null));
        Assert.Throws<InvalidOperationException>(() => DictationHistoryPath.Resolve(null, HistoryOs.Windows, null, null, null));
    }
}

/// <summary>Properties of the history directory resolution.</summary>
public class DictationHistoryPathProperties
{
    [Property(MaxTest = 200)]
    public bool ResultAlwaysEndsWithTheHistoryDirectoryName(int osSeed, int xdgSeed, int homeSeed, int localSeed)
    {
        HistoryOs os = ((osSeed & 0x7FFFFFFF) % 2) == 0 ? HistoryOs.Linux : HistoryOs.Windows;
        string root = Path.GetTempPath();
        string? xdg = (xdgSeed & 1) == 0 ? null : Path.Combine(root, "xdg");
        string? home = (homeSeed & 1) == 0 ? Path.Combine(root, "home") : null;
        string? local = (localSeed & 1) == 0 ? Path.Combine(root, "local") : null;

        if (os == HistoryOs.Linux && home is null && xdg is null)
        {
            Assert.Throws<InvalidOperationException>(() => DictationHistoryPath.Resolve(null, os, xdg, home, local));
            return true;
        }

        if (os == HistoryOs.Windows && home is null && local is null)
        {
            Assert.Throws<InvalidOperationException>(() => DictationHistoryPath.Resolve(null, os, xdg, home, local));
            return true;
        }

        string path = DictationHistoryPath.Resolve(null, os, xdg, home, local);
        Assert.EndsWith(Path.Combine("TranscribeCppSharp", "dictation-history"), path);
        return true;
    }
}
