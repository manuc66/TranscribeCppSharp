using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Fault injection for the excerpt player: a missing audio file or a machine
/// with no ffplay must return a sentence, not start a process or throw.
/// </summary>
[Collection("UiGlobalState")]
public sealed class FfplaySegmentPlayerFaultTests
{
    [Fact]
    public void TryPlay_WithMissingAudio_ReturnsFalseAndNamesThePath()
    {
        var player = new FfplaySegmentPlayer();
        string missing = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".wav");

        bool played = player.TryPlay(missing, TimeSpan.Zero, TimeSpan.FromSeconds(1), out string? failure);

        Assert.False(played);
        Assert.NotNull(failure);
        Assert.Contains(missing, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void TryPlay_WhenFfplayIsNotOnPath_ReturnsFalseWithInstallHint()
    {
        string audio = Path.GetTempFileName();
        string emptyPath = Path.Combine(Path.GetTempPath(), "tcs-empty-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyPath);
        string? original = Environment.GetEnvironmentVariable("PATH");

        try
        {
            Environment.SetEnvironmentVariable("PATH", emptyPath);
            var player = new FfplaySegmentPlayer();

            bool played = player.TryPlay(audio, TimeSpan.Zero, TimeSpan.FromSeconds(1), out string? failure);

            Assert.False(played);
            Assert.NotNull(failure);
            Assert.Contains("ffplay", failure, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PATH", failure, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", original);
            File.Delete(audio);
            Directory.Delete(emptyPath, recursive: true);
        }
    }
}
