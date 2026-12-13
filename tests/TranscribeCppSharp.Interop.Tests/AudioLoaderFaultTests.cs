using TranscribeCppSharp.Audio;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Fault injection at the ffmpeg boundary: missing tool, non-zero exit and a
/// truncated output file. These are the failures a first run on a machine with
/// no ffmpeg (or a broken one) actually hits.
/// </summary>
[Collection("AudioStaging")]
public sealed class AudioLoaderFaultTests
{
    [Fact]
    public void Load_WhenFfmpegIsNotOnPath_ReportsInstallMessage()
    {
        using var temp = new TempWorkspace();
        string notAudio = temp.WriteText("notaudio.wav", "this is not audio");
        string emptyPath = temp.Combine("empty-bin");
        Directory.CreateDirectory(emptyPath);

        using var path = new PathScope(emptyPath);
        AudioLoadException ex = Assert.Throws<AudioLoadException>(() => AudioLoader.Load(notAudio));

        Assert.Contains("not found in PATH", ex.Message);
        Assert.Contains("ffmpeg", ex.Message);
    }

    [Fact]
    public void Load_WhenFfmpegExitsNonZero_LeavesNoStagingFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // The fake executable below is a POSIX shell script.
        }

        using var temp = new TempWorkspace();
        string notAudio = temp.WriteText("notaudio.wav", "this is not audio");
        string bin = FakeFfmpeg(temp, "#!/bin/sh\nexit 7\n");
        HashSet<string> before = StagingFiles();

        using var path = new PathScope(bin);
        AudioLoadException ex = Assert.Throws<AudioLoadException>(() => AudioLoader.Load(notAudio));

        Assert.Contains("could not decode", ex.Message);
        Assert.Equal(before, StagingFiles());
    }

    [Fact]
    public void Load_WhenFfmpegWritesTruncatedOutput_RejectsItAndCleansUp()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // The fake executable below is a POSIX shell script.
        }

        using var temp = new TempWorkspace();
        string notAudio = temp.WriteText("notaudio.wav", "this is not audio");
        // The last argument is the output path.
        string bin = FakeFfmpeg(
            temp,
            "#!/bin/sh\nfor last; do :; done\nprintf 'abc' > \"$last\"\n");
        HashSet<string> before = StagingFiles();

        using var path = new PathScope(bin);
        AudioLoadException ex = Assert.Throws<AudioLoadException>(() => AudioLoader.Load(notAudio));

        Assert.Contains("truncated PCM", ex.Message);
        Assert.Equal(before, StagingFiles());
    }

    [Fact]
    public void Load_WaitsForFfmpegBeforeReadingItsOutput()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // The fake executable below is a POSIX shell script.
        }

        using var temp = new TempWorkspace();
        string notAudio = temp.WriteText("notaudio.wav", "this is not audio");
        // Sleeps before producing a valid 4-byte f32 sample. Removing the
        // WaitForExit would read the empty reserved file and fail.
        string bin = FakeFfmpeg(
            temp,
            "#!/bin/sh\n/bin/sleep 0.2\nfor last; do :; done\nprintf '\\000\\000\\000\\000' > \"$last\"\n");

        using var path = new PathScope(bin);
        float[] pcm = AudioLoader.Load(notAudio);

        Assert.Single(pcm);
        Assert.Equal(0f, pcm[0]);
    }

    private static string FakeFfmpeg(TempWorkspace temp, string script)
    {
        string bin = temp.Combine("bin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bin);
        string path = Path.Combine(bin, "ffmpeg");
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return bin;
    }

    private static HashSet<string> StagingFiles()
        => Directory.GetFiles(
                Path.GetTempPath(),
                $"transcribe-{Environment.ProcessId}-*.f32")
            .ToHashSet(StringComparer.Ordinal);

    private sealed class PathScope : IDisposable
    {
        private readonly string? original = Environment.GetEnvironmentVariable("PATH");

        public PathScope(string path) => Environment.SetEnvironmentVariable("PATH", path);

        public void Dispose() => Environment.SetEnvironmentVariable("PATH", original);
    }
}
