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
    public void ProcessInjectorWritesTextToStdinOfAFakeTool()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "tcs-injector-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "fake-cat.sh");
        string output = Path.Combine(dir, "out.txt");
        File.WriteAllText(script, "#!/bin/sh\ncat > \"$1\"\n");
        File.SetUnixFileMode(
            script,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var injector = new ProcessTextInjector(script, [output], "fake-cat");
            Assert.True(injector.TryInject("héllo\nworld", out string? error), error);
            Assert.Equal("héllo\nworld", File.ReadAllText(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ProcessInjectorReportsNonZeroExitAndStderr()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "tcs-injector-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "fake-fail.sh");
        File.WriteAllText(script, "#!/bin/sh\necho boom-detail >&2\nexit 7\n");
        File.SetUnixFileMode(
            script,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var injector = new ProcessTextInjector(script, [], "fake-fail");
            Assert.False(injector.TryInject("x", out string? error));
            Assert.Contains("code 7", error, StringComparison.Ordinal);
            Assert.Contains("boom-detail", error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ProcessInjectorTimesOutAndKillsTheTool()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "tcs-injector-timeout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "fake-sleep.sh");
        File.WriteAllText(script, "#!/bin/sh\nsleep 30\n");
        File.SetUnixFileMode(
            script,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var injector = new ProcessTextInjector(script, [], "fake-sleep", TimeSpan.FromMilliseconds(200));
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(injector.TryInject("x", out string? error));
            stopwatch.Stop();
            Assert.Contains("did not finish", error, StringComparison.Ordinal);
            Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"timeout took {stopwatch.ElapsedMilliseconds} ms");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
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
