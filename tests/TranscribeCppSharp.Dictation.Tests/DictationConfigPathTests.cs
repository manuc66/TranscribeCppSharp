using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for resolving the dictation config path.</summary>
public class DictationConfigPathTests
{
    private static readonly string Root = Path.GetTempPath();
    private static readonly string Xdg = Path.Combine(Root, "custom-config");
    private static readonly string Home = Path.Combine(Root, "home-user");
    private static readonly string AppData = Path.Combine(Root, "appdata");

    [Fact]
    public void ExplicitPathWinsOnEveryPlatform()
    {
        string explicitPath = Path.Combine(Root, "custom.json");
        Assert.Equal(Path.GetFullPath(explicitPath), DictationConfigPath.Resolve(explicitPath, ConfigOs.Linux, Xdg, Home, null));
        Assert.Equal(Path.GetFullPath(explicitPath), DictationConfigPath.Resolve(explicitPath, ConfigOs.Windows, null, Home, AppData));
        Assert.Equal(Path.GetFullPath(explicitPath), DictationConfigPath.Resolve(explicitPath, ConfigOs.MacOs, Xdg, Home, AppData));
    }

    [Fact]
    public void LinuxUsesXdgConfigHomeWhenAbsolute()
    {
        string path = DictationConfigPath.Resolve(null, ConfigOs.Linux, Xdg, Home, null);

        Assert.Equal(Path.Combine(Xdg, "TranscribeCppSharp", "dictation.json"), path);
    }

    [Fact]
    public void LinuxFallsBackToHomeDotConfigWhenXdgIsMissingOrRelative()
    {
        Assert.Equal(
            Path.Combine(Home, ".config", "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.Linux, null, Home, null));
        Assert.Equal(
            Path.Combine(Home, ".config", "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.Linux, "relative/xdg", Home, null));
    }

    [Fact]
    public void WindowsUsesAppDataThenUserProfileFallback()
    {
        Assert.Equal(
            Path.Combine(AppData, "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.Windows, null, Home, AppData));
        Assert.Equal(
            Path.Combine(Home, "AppData", "Roaming", "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.Windows, null, Home, null));
    }

    [Fact]
    public void MacOsUsesApplicationSupportAndIgnoresXdg()
    {
        Assert.Equal(
            Path.Combine(Home, "Library", "Application Support", "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.MacOs, null, Home, null));
        Assert.Equal(
            Path.Combine(Home, "Library", "Application Support", "TranscribeCppSharp", "dictation.json"),
            DictationConfigPath.Resolve(null, ConfigOs.MacOs, Xdg, Home, AppData));
    }

    [Fact]
    public void MissingHomeAndAppDataIsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, ConfigOs.Linux, null, null, null));
        Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, ConfigOs.Windows, null, null, null));
        Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, ConfigOs.MacOs, Xdg, null, AppData));
    }
}

/// <summary>Properties of the config path resolution.</summary>
public class DictationConfigPathProperties
{
    [Property(MaxTest = 200)]
    public bool ResultAlwaysEndsWithTheDictationFileName(int osSeed, int xdgSeed, int homeSeed, int appDataSeed)
    {
        ConfigOs[] oses = [ConfigOs.Linux, ConfigOs.Windows, ConfigOs.MacOs];
        ConfigOs os = oses[(osSeed & 0x7FFFFFFF) % oses.Length];
        string root = Path.GetTempPath();
        string? xdg = (xdgSeed & 1) == 0 ? null : Path.Combine(root, "xdg");
        string? home = (homeSeed & 1) == 0 ? Path.Combine(root, "home") : null;
        string? appData = (appDataSeed & 1) == 0 ? Path.Combine(root, "appdata") : null;

        if (os == ConfigOs.Windows && home is null && appData is null)
        {
            Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, os, xdg, home, appData));
            return true;
        }

        if (os == ConfigOs.Linux && home is null && xdg is null)
        {
            Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, os, xdg, home, appData));
            return true;
        }

        if (os == ConfigOs.MacOs && home is null)
        {
            Assert.Throws<InvalidOperationException>(() => DictationConfigPath.Resolve(null, os, xdg, home, appData));
            return true;
        }

        string path = DictationConfigPath.Resolve(null, os, xdg, home, appData);
        Assert.EndsWith(Path.Combine("TranscribeCppSharp", "dictation.json"), path);
        return true;
    }
}
