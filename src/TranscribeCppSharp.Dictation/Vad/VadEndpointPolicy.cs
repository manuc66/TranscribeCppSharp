namespace TranscribeCppSharp.Dictation.Vad;

/// <summary>
/// Pure frame-by-frame endpoint state machine over Silero-style speech
/// probabilities. It decides when a speech run starts and when trailing silence
/// ends it; it performs no native calls and no audio I/O, so it can be tested
/// with arbitrary probability sequences.
/// </summary>
/// <remarks>
/// Time is accumulated from the frame size (<c>frameSamples / sampleRate</c>),
/// which keeps the policy independent of the capture loop's read chunk sizes.
/// A run must accumulate at least <see cref="VadEndpointOptions.MinSpeechMs"/>
/// of speech frames before it can end, so a short noise burst cannot produce an
/// endpoint. The endpoint silence duration is measured from the last speech
/// frame and reduced by <see cref="VadEndpointOptions.HangoverMs"/>, which
/// tolerates brief probability dips.
/// </remarks>
public sealed class VadEndpointPolicy
{
    private readonly VadEndpointOptions options;
    private double timeMs;
    private double speechAccumMs;
    private double lastSpeechEndMs;
    private bool started;

    /// <summary>Creates a policy with the given tuning.</summary>
    /// <param name="options">Thresholds and durations; validated immediately.</param>
    public VadEndpointPolicy(VadEndpointOptions? options = null)
    {
        this.options = options ?? new VadEndpointOptions();
        this.options.Validate();
    }

    /// <summary>Whether the policy currently considers itself inside a speech run.</summary>
    public bool IsSpeech => started;

    /// <summary>Resets all run state; the next frame starts a fresh utterance.</summary>
    public void Reset()
    {
        timeMs = 0;
        speechAccumMs = 0;
        lastSpeechEndMs = 0;
        started = false;
    }

    /// <summary>
    /// Feeds one scored frame.
    /// </summary>
    /// <param name="probability">Speech probability in [0, 1]; NaN counts as silence.</param>
    /// <param name="frameSamples">Number of audio samples in the frame.</param>
    /// <param name="sampleRate">Audio sample rate in Hz (16 000 for this pipeline).</param>
    /// <returns>Events raised by this frame.</returns>
    public VadEndpointUpdate Observe(float probability, int frameSamples, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameSamples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        double frameMs = frameSamples * 1000.0 / sampleRate;
        timeMs += frameMs;

        bool isSpeech = !float.IsNaN(probability) && probability >= options.Threshold;
        if (isSpeech)
        {
            speechAccumMs += frameMs;
            lastSpeechEndMs = timeMs;
            if (!started && speechAccumMs >= options.MinSpeechMs)
            {
                started = true;
                return new VadEndpointUpdate(SpeechStarted: true, SpeechEnded: false, AutoStopRequested: false);
            }
        }

        if (started)
        {
            double trailingSilenceMs = timeMs - lastSpeechEndMs - options.HangoverMs;
            if (trailingSilenceMs >= options.MinSilenceMs)
            {
                bool autoStop = options.AutoStop;
                ResetRunKeepingClock();
                return new VadEndpointUpdate(SpeechStarted: false, SpeechEnded: true, AutoStopRequested: autoStop);
            }
        }

        return VadEndpointUpdate.None;
    }

    private void ResetRunKeepingClock()
    {
        // Keep the monotonic clock: Reset() is for a full external reset, while
        // an endpoint only clears the current utterance's accumulators.
        speechAccumMs = 0;
        lastSpeechEndMs = 0;
        started = false;
    }
}
