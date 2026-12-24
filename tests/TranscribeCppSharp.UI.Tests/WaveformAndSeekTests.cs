using System.Buffers.Binary;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Controls;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The waveform brick: peaks built by the existing decoder, the ffplay status
/// clock parsed for position, and a click on the waveform seeking by restarting
/// the existing excerpt player. No new audio dependency is involved.
/// </summary>
[Collection("UiGlobalState")]
public class WaveformAndSeekTests
{
    private sealed class ArrayPcmSource(float[] samples) : PcmSource
    {
        public override long LengthSamples => samples.Length;

        public override float[] ReadWindow(long offset, int count)
        {
            if (offset >= samples.Length || count <= 0)
            {
                return [];
            }

            int available = (int)Math.Min(count, samples.Length - offset);
            return samples.AsSpan((int)offset, available).ToArray();
        }

        public override int ReadWindow(long offset, Span<float> destination)
        {
            if (offset >= samples.Length || destination.IsEmpty)
            {
                return 0;
            }

            int available = (int)Math.Min(destination.Length, samples.Length - offset);
            samples.AsSpan((int)offset, available).CopyTo(destination);
            return available;
        }
    }

    private static void WriteWav(string path, short[] samples)
    {
        const int sampleRate = 16000;
        const short channels = 1;
        const short bits = 16;
        int dataBytes = samples.Length * sizeof(short);

        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], 36 + dataBytes);
        "WAVE"u8.CopyTo(header[8..12]);
        "fmt "u8.CopyTo(header[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..20], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..22], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..24], channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..32], sampleRate * channels * bits / 8);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..34], (short)(channels * bits / 8));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..36], bits);
        "data"u8.CopyTo(header[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..44], dataBytes);

        using var file = File.Create(path);
        file.Write(header);
        Span<byte> sampleBytes = stackalloc byte[dataBytes];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(sampleBytes[(i * 2)..], samples[i]);
        }
        file.Write(sampleBytes);
    }

    private static void WithViewModel(
        FakeSegmentPlaybackControl player,
        FakeWaveformProvider waveformProvider,
        Action<TranscriptionViewModel, string> test,
        string? audioContent = "wav")
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        string audio = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-" + Guid.NewGuid().ToString("N") + ".wav");
        if (audioContent == "wav")
        {
            WriteWav(audio, [0, 12000, -24000, 30000, 0, -10000]);
        }
        else
        {
            File.WriteAllBytes(audio, []);
        }

        try
        {
            var viewModel = new TranscriptionViewModel(
                new StubTranscriptionService(),
                new SettingsViewModel(),
                new ModelCapabilityCache(),
                player,
                waveformProvider: waveformProvider);
            viewModel.AudioPath = audio;
            test(viewModel, audio);
        }
        finally
        {
            File.Delete(audio);
            ModelStore.CacheRootOverride = previous;
        }
    }

    private static void LoadResult(TranscriptionViewModel viewModel)
    {
        var result = new TranscriptionResult
        {
            FullText = "first second",
            Segments =
            [
                new MergedSegment(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "first", 0),
                new MergedSegment(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6), "second", 1),
            ],
        };
        viewModel.Result = result;
        viewModel.Segments = new ObservableCollection<MergedSegment>(result.Segments);
    }

    [Fact]
    public void PeaksAreTheLargestAmplitudePerBucketAndDurationComesFromTheSamples()
    {
        var source = new ArrayPcmSource([0f, 0.5f, -1f, 0f, 0.25f, 0f]);

        AudioWaveform waveform = AudioWaveform.BuildFromSource(source, 3, CancellationToken.None);

        Assert.Equal([0.5f, 1f, 0.25f], waveform.Peaks);
        Assert.Equal(TimeSpan.FromSeconds(6 / 16000.0), waveform.Duration);
    }

    [Fact]
    public void AnEmptySourceGivesAnEmptyWaveform()
    {
        AudioWaveform waveform = AudioWaveform.BuildFromSource(new ArrayPcmSource([]), 10, CancellationToken.None);

        Assert.Equal(AudioWaveform.Empty, waveform);
    }

    [Fact]
    public void ACancelledBuildStopsBeforeReadingTheSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => AudioWaveform.BuildFromSource(new ArrayPcmSource([1f]), 10, cancellation.Token));
    }

    [Fact]
    public void BuildingFromARealWavUsesTheExistingDirectReader()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-wav-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            WriteWav(path, [0, 16384, -32768, 0]);

            AudioWaveform waveform = AudioWaveform.Build(
                path,
                bucketCount: 2,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(2, waveform.Peaks.Count);
            Assert.True(waveform.Peaks[0] > 0f);
            Assert.Equal(1f, waveform.Peaks[1], 3);
            Assert.Equal(TimeSpan.FromSeconds(4 / 16000.0), waveform.Duration);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingAndEmptyFilesAreRejectedBeforeStartingAnyDecoder()
    {
        string missing = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-missing-" + Guid.NewGuid().ToString("N") + ".wav");
        AudioLoadException missingError = Assert.Throws<AudioLoadException>(
            () => AudioWaveform.Build(missing, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(missing, missingError.Message);

        string empty = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-empty-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(empty, []);
        try
        {
            AudioLoadException emptyError = Assert.Throws<AudioLoadException>(
                () => AudioWaveform.Build(empty, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("empty", emptyError.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(empty);
        }
    }

    [Fact]
    public void TheFfplayStatusClockIsParsedAndOtherLinesAreIgnored()
    {
        Assert.True(
            FfplaySegmentPlayer.TryParsePosition(
                "   4.25 M-A:  0.000 fd=   0 aq=    0KB vq=    0KB sq=    0B ",
                out TimeSpan position));
        Assert.Equal(TimeSpan.FromSeconds(4.25), position);

        Assert.False(
            FfplaySegmentPlayer.TryParsePosition(
                "    nan    :  0.000 fd=   0 aq=    0KB vq=    0KB sq=    0B ",
                out _));

        Assert.True(
            FfplaySegmentPlayer.TryParsePosition(
                "  -0.05 M-A: -0.000 fd=   0 aq=    0KB",
                out TimeSpan beforeStart));
        Assert.Equal(TimeSpan.Zero, beforeStart);
    }

    [Fact]
    public void TheWaveformLoadsFromTheProviderAndIsAvailableForSeeking()
    {
        var provider = new FakeWaveformProvider
        {
            Handler = (_, _) => Task.FromResult(new AudioWaveform([0.1f, 0.8f], TimeSpan.FromSeconds(12))),
        };
        WithViewModel(new FakeSegmentPlaybackControl(), provider, (viewModel, audio) =>
        {
            LoadResult(viewModel);

            Assert.Equal(1, provider.Calls);
            Assert.Equal([0.1f, 0.8f], viewModel.WaveformPeaks);
            Assert.Equal(TimeSpan.FromSeconds(12), viewModel.WaveformDuration);
            Assert.True(viewModel.CanSeekWaveform);
            Assert.False(viewModel.HasWaveformStatus);
            Assert.Equal("00:00:00 / 00:00:12", viewModel.PlaybackPositionText);
        });
    }

    [Fact]
    public void AWaveformFailureIsReportedHonestlyAndLeavesNoSeek()
    {
        var provider = new FakeWaveformProvider
        {
            Handler = (_, _) => Task.FromException<AudioWaveform>(
                new AudioLoadException("ffmpeg was not found in PATH")),
        };
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, provider, (viewModel, _) =>
        {
            LoadResult(viewModel);

            Assert.Null(viewModel.WaveformPeaks);
            Assert.False(viewModel.CanSeekWaveform);
            Assert.True(viewModel.HasWaveformStatus);
            Assert.Contains("Waveform unavailable", viewModel.WaveformStatus);
            Assert.Contains("ffmpeg", viewModel.WaveformStatus);

            // Losing the waveform must not break replaying a segment: playback
            // still goes through the separate ffplay player.
            Assert.True(viewModel.PlayReviewSegment(viewModel.ReviewSegments[0]));
            Assert.Equal(1, player.Calls);
        });
    }

    [Fact]
    public void MissingAudioDisablesTheWaveformWithoutCallingTheProvider()
    {
        var provider = new FakeWaveformProvider();
        WithViewModel(new FakeSegmentPlaybackControl(), provider, (viewModel, audio) =>
        {
            File.Delete(audio);
            LoadResult(viewModel);

            Assert.Equal(0, provider.Calls);
            Assert.False(viewModel.CanSeekWaveform);
            Assert.Contains("no longer there", viewModel.WaveformStatus, StringComparison.OrdinalIgnoreCase);
        });
    }

    [AvaloniaFact]
    public void SeekingPlaysFromThePositionToTheEndAndFollowsTheReportedPosition()
    {
        var provider = new FakeWaveformProvider
        {
            Handler = (_, _) => Task.FromResult(new AudioWaveform([0.5f], TimeSpan.FromSeconds(20))),
        };
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, provider, (viewModel, audio) =>
        {
            LoadResult(viewModel);

            bool started = viewModel.SeekFromWaveform(TimeSpan.FromSeconds(7));

            Assert.True(started);
            Assert.Equal((audio, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(20)), player.Last);
            Assert.Equal(TimeSpan.FromSeconds(7), viewModel.PlaybackPosition);
            Assert.True(viewModel.IsAudioPlaying);
            Assert.True(viewModel.CanStopPlayback);
            Assert.Equal("00:00:07 / 00:00:20", viewModel.PlaybackPositionText);
            Assert.Contains("Playing from 00:00:07", viewModel.StatusMessage);
            Assert.Null(viewModel.PlayingReviewSegment);

            player.ReportPosition(TimeSpan.FromSeconds(9));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TimeSpan.FromSeconds(9), viewModel.PlaybackPosition);
            Assert.Equal("00:00:09 / 00:00:20", viewModel.PlaybackPositionText);

            player.Finish();
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewModel.IsAudioPlaying);
            Assert.False(viewModel.CanStopPlayback);
        });
    }

    [Fact]
    public void SeekingWithoutAWaveformSaysWhyAndDoesNotCallThePlayer()
    {
        var provider = new FakeWaveformProvider
        {
            Handler = (_, _) => Task.FromException<AudioWaveform>(new AudioLoadException("no decoder")),
        };
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, provider, (viewModel, _) =>
        {
            LoadResult(viewModel);

            bool started = viewModel.SeekFromWaveform(TimeSpan.FromSeconds(2));

            Assert.False(started);
            Assert.Equal(0, player.Calls);
            Assert.Contains("Cannot seek", viewModel.StatusMessage);
        });
    }

    [AvaloniaFact]
    public void StopUsesThePlayerLifecycleAndUpdatesTheStateViaPlaybackEnded()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, new FakeWaveformProvider(), (viewModel, _) =>
        {
            LoadResult(viewModel);
            Assert.True(viewModel.PlayReviewSegment(viewModel.ReviewSegments[0]));
            Assert.True(viewModel.CanStopPlayback);

            viewModel.StopReviewPlaybackCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(player.IsPlaying);
            Assert.False(viewModel.IsAudioPlaying);
            Assert.Null(viewModel.PlayingReviewSegment);
        });
    }

    [Fact]
    public async Task TheFfplayStatusPumpRaisesPositionsForAProcessThatWritesStats()
    {
        if (OperatingSystem.IsWindows())
        {
            // The test executable below is a POSIX shell script; the Windows
            // service path is the same parser and pump, but this harness needs sh.
            return;
        }

        string directory = Path.Combine(
            Path.GetTempPath(), "tcsharp-fake-ffplay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string script = Path.Combine(directory, "fake-ffplay");
        string audio = Path.Combine(directory, "audio.wav");
        string? previous = Environment.GetEnvironmentVariable("TRANSCRIBE_FFPLAY");
        try
        {
            File.WriteAllText(
                script,
                "#!/bin/sh\n"
                + "printf '   1.25 M-A:  0.000 fd=   0\\n' >&2\n"
                + "sleep 0.2\n"
                + "exit 0\n");
            File.SetUnixFileMode(
                script,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllBytes(audio, []);
            Environment.SetEnvironmentVariable("TRANSCRIBE_FFPLAY", script);

            var player = new FfplaySegmentPlayer();
            var position = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PositionChanged += value =>
            {
                if (value == TimeSpan.FromSeconds(1.25))
                {
                    position.TrySetResult(value);
                }
            };

            Assert.True(player.TryPlay(audio, TimeSpan.Zero, TimeSpan.FromSeconds(1), out string? failure), failure);
            TimeSpan reported = await position.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
            Assert.Equal(TimeSpan.FromSeconds(1.25), reported);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TRANSCRIBE_FFPLAY", previous);
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public void ClickingTheWaveformControlRequestsTheClickedFraction()
    {
        var control = new WaveformControl
        {
            Width = 200,
            Height = 64,
            Peaks = [0.5f, 1f],
            Duration = TimeSpan.FromSeconds(10),
        };
        TimeSpan? requested = null;
        control.SeekRequested += (_, e) => requested = e.Position;

        var window = new Window { Content = control, Width = 220, Height = 80 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Point at = control.TranslatePoint(
                new Point(control.Bounds.Width * 0.25, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("the waveform has no position in the window");
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);

        Assert.NotNull(requested);
        Assert.InRange(requested.Value.TotalSeconds, 2.4, 2.6);
    }

    [AvaloniaFact]
    public void ClickingTheWaveformWithNoDurationDoesNotRequestASeek()
    {
        var control = new WaveformControl
        {
            Width = 200,
            Height = 64,
            Peaks = null,
            Duration = TimeSpan.Zero,
        };
        bool requested = false;
        control.SeekRequested += (_, _) => requested = true;

        var window = new Window { Content = control, Width = 220, Height = 80 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Point at = control.TranslatePoint(
                new Point(control.Bounds.Width / 4, control.Bounds.Height / 2), window)
            ?? new Point(10, 10);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);

        Assert.False(requested);
    }

    [Fact]
    public async Task ProviderCachesPeaksForAnUnchangedFileAndRebuildsAfterAChange()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "tcsharp-waveform-cache-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            WriteWav(path, [0, 12000, -24000, 0]);
            var provider = new AudioWaveformProvider();
            CancellationToken token = TestContext.Current.CancellationToken;

            AudioWaveform first = await provider.LoadAsync(path, token);
            AudioWaveform second = await provider.LoadAsync(path, token);

            Assert.Same(first, second);
            Assert.Equal(1, provider.BuildCount);

            WriteWav(path, [0, 30000, -30000, 12000, -12000, 0]);
            AudioWaveform changed = await provider.LoadAsync(path, token);

            Assert.NotSame(first, changed);
            Assert.Equal(2, provider.BuildCount);
            Assert.True(changed.Duration > first.Duration);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ProviderEvictsTheLeastRecentlyUsedWaveform()
    {
        string[] paths = Enumerable.Range(0, 3)
            .Select(i => Path.Combine(
                Path.GetTempPath(),
                $"tcsharp-waveform-lru-{i}-{Guid.NewGuid():N}.wav"))
            .ToArray();
        try
        {
            foreach (string path in paths)
            {
                WriteWav(path, [0, 12000, -24000, 0]);
            }

            var provider = new AudioWaveformProvider(capacity: 2);
            CancellationToken token = TestContext.Current.CancellationToken;
            await provider.LoadAsync(paths[0], token);
            await provider.LoadAsync(paths[1], token);
            await provider.LoadAsync(paths[0], token); // refreshes 0; 1 is now oldest
            await provider.LoadAsync(paths[2], token); // evicts 1
            await provider.LoadAsync(paths[0], token);
            Assert.Equal(3, provider.BuildCount);

            await provider.LoadAsync(paths[1], token); // miss: rebuilt
            Assert.Equal(4, provider.BuildCount);
        }
        finally
        {
            foreach (string path in paths)
            {
                File.Delete(path);
            }
        }
    }
}
