using TranscribeCppSharp.UI.Services;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>A waveform provider that completes synchronously unless a test says otherwise.</summary>
internal sealed class FakeWaveformProvider : IAudioWaveformProvider
{
    public Func<string, CancellationToken, Task<AudioWaveform>> Handler { get; set; } =
        (_, _) => Task.FromResult(new AudioWaveform([0.5f, 1f, 0.25f], TimeSpan.FromSeconds(6)));

    public int Calls { get; private set; }

    public Task<AudioWaveform> LoadAsync(string audioPath, CancellationToken cancellationToken)
    {
        Calls++;
        return Handler(audioPath, cancellationToken);
    }
}
