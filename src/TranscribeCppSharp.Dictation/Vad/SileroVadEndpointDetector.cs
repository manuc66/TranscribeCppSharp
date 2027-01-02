using TranscribeCppSharp;

namespace TranscribeCppSharp.Dictation.Vad;

/// <summary>
/// Live endpoint detector backed by a native Silero VAD <see cref="VadSession"/>.
/// Each probability the native stream returns is one VAD frame and is fed to
/// the pure <see cref="VadEndpointPolicy"/>. The native session and model are
/// owned by the caller (the engine/model loader), so this type does not dispose
/// them.
/// </summary>
public sealed class SileroVadEndpointDetector : IVoiceEndpointDetector
{
    private readonly VadSession session;
    private readonly VadEndpointPolicy policy;
    private readonly int frameSamples;
    private readonly int sampleRate;

    /// <summary>Creates a detector over an initialised VAD session.</summary>
    /// <param name="session">A streaming VAD session for a Silero VAD model.</param>
    /// <param name="frameSamples">Frame size from <see cref="Model.GetVadInfo"/>.</param>
    /// <param name="sampleRate">Sample rate from <see cref="Model.GetVadInfo"/>.</param>
    /// <param name="options">Endpoint tuning; defaults when null.</param>
    public SileroVadEndpointDetector(
        VadSession session,
        int frameSamples,
        int sampleRate,
        VadEndpointOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameSamples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        this.session = session;
        this.frameSamples = frameSamples;
        this.sampleRate = sampleRate;
        policy = new VadEndpointPolicy(options);
    }

    /// <inheritdoc/>
    public VadEndpointUpdate Observe(ReadOnlySpan<float> pcm)
    {
        if (pcm.IsEmpty)
        {
            return VadEndpointUpdate.None;
        }

        session.Feed(pcm);
        IReadOnlyList<float> probabilities = session.ReadResult().Probabilities;

        bool started = false;
        bool ended = false;
        bool autoStop = false;
        foreach (float probability in probabilities)
        {
            VadEndpointUpdate update = policy.Observe(probability, frameSamples, sampleRate);
            started |= update.SpeechStarted;
            ended |= update.SpeechEnded;
            autoStop |= update.AutoStopRequested;
        }

        return new VadEndpointUpdate(started, ended, autoStop);
    }

    /// <inheritdoc/>
    public void Reset()
    {
        session.Reset();
        policy.Reset();
    }
}
