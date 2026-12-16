using TranscribeCppSharp.SharedSource;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Trusted tool resolution must not execute the first binary a writable PATH
/// entry or a relative PATH entry points at.
/// </summary>
[Collection("AudioStaging")]
public sealed class SafeToolResolverTests
{
    private const string OverrideVariable = "TRANSCRIBE_TEST_TOOL_OVERRIDE";

    private const UnixFileMode TrustedMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [Fact]
    public void Resolve_IgnoresRelativePathEntries()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // The fake executable is a POSIX shell script.
        }

        string directory = NewDirectory();
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string? originalOverride = Environment.GetEnvironmentVariable(OverrideVariable);
        try
        {
            WriteTool(Path.Combine(directory, "ffmpeg"), TrustedMode);
            string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), directory);
            Environment.SetEnvironmentVariable("PATH", relative);
            Environment.SetEnvironmentVariable(OverrideVariable, null);

            Assert.Null(SafeToolResolver.Resolve("ffmpeg", OverrideVariable));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable(OverrideVariable, originalOverride);
            Delete(directory);
        }
    }

    [Fact]
    public void Resolve_IgnoresDirectoriesWritableByOtherUsers()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = NewDirectory();
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string? originalOverride = Environment.GetEnvironmentVariable(OverrideVariable);
        try
        {
            string tool = WriteTool(Path.Combine(directory, "ffmpeg"), TrustedMode);
            File.SetUnixFileMode(directory, (UnixFileMode)Convert.ToInt32("777", 8));
            Environment.SetEnvironmentVariable("PATH", directory);
            Environment.SetEnvironmentVariable(OverrideVariable, null);

            Assert.Null(SafeToolResolver.Resolve("ffmpeg", OverrideVariable));
            Assert.True(File.Exists(tool));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable(OverrideVariable, originalOverride);
            Delete(directory);
        }
    }

    [Fact]
    public void Resolve_ExplicitOverrideMustBeAbsoluteAndNotWritableByOthers()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = NewDirectory();
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string? originalOverride = Environment.GetEnvironmentVariable(OverrideVariable);
        try
        {
            string tool = WriteTool(Path.Combine(directory, "ffmpeg"), TrustedMode);
            Environment.SetEnvironmentVariable("PATH", directory);
            Environment.SetEnvironmentVariable(OverrideVariable, tool);

            Assert.Equal(tool, SafeToolResolver.Resolve("ffmpeg", OverrideVariable));

            Environment.SetEnvironmentVariable(OverrideVariable, "relative/ffmpeg");
            Assert.Null(SafeToolResolver.Resolve("ffmpeg", OverrideVariable));

            File.SetUnixFileMode(tool, (UnixFileMode)Convert.ToInt32("777", 8));
            Environment.SetEnvironmentVariable(OverrideVariable, tool);
            Assert.Null(SafeToolResolver.Resolve("ffmpeg", OverrideVariable));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable(OverrideVariable, originalOverride);
            Delete(directory);
        }
    }

    [Fact]
    public void Resolve_AcceptsATrustedAbsolutePathEntry()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = NewDirectory();
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string? originalOverride = Environment.GetEnvironmentVariable(OverrideVariable);
        try
        {
            string tool = WriteTool(Path.Combine(directory, "ffmpeg"), TrustedMode);
            Environment.SetEnvironmentVariable("PATH", directory);
            Environment.SetEnvironmentVariable(OverrideVariable, null);

            Assert.Equal(tool, SafeToolResolver.Resolve("ffmpeg", OverrideVariable));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable(OverrideVariable, originalOverride);
            Delete(directory);
        }
    }

    private static string NewDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tcsharp-tool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string WriteTool(string path, UnixFileMode mode)
    {
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }

        return path;
    }

    private static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                }

                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }

                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
