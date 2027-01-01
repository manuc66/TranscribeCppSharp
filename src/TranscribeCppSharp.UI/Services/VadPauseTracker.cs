namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Turns the per-frame speech probabilities of the Silero VAD model into
/// transcript block boundaries: after speech, a run of silence of at least
/// <see cref="_pauseSeconds"/> followed by speech again starts a new block.
/// </summary>
/// <remarks>
/// Unlike <see cref="PauseDetector"/>, the decision is a speech probability
/// from the VAD model, not an input level, so background noise does not hide
/// pauses. Probabilities are classified with hysteresis: 0.5 or above is
/// speech, 0.35 or below is silence, and values in between keep the current
/// state (the same threshold / negative-threshold pair the native parameter
/// builder documents as defaults). Silence is counted in frame samples so a
/// pause is measured as time, not as a number of frames. Zero or a negative
/// pause disables block splitting.
/// </remarks>
internal sealed class VadPauseTracker
{
    /// <summary>Probability at or above which a frame is speech.</summary>
    internal const float SpeechProbability = 0.5f;

    /// <summary>Probability at or below which a frame is silence.</summary>
    internal const float SilenceProbability = 0.35f;

    private readonly double _pauseSeconds;
    private readonly int _frameSamples;
    private readonly long _pauseSamples;
    private bool _heardSpeech;
    private bool _speaking;
    private long _silenceSamples;

    public VadPauseTracker(double pauseSeconds, int sampleRate, int frameSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameSamples);

        _pauseSeconds = Math.Max(0, pauseSeconds);
        _frameSamples = frameSamples;
        _pauseSamples = (long)(_pauseSeconds * sampleRate);
    }

    /// <summary>
    /// Feeds one VAD frame probability and returns true when speech resumes
    /// after a pause, which is the update that ends the previous block.
    /// </summary>
    public bool Add(float speechProbability)
    {
        if (_pauseSeconds <= 0)
        {
            return false;
        }

        if (!_heardSpeech)
        {
            if (speechProbability >= SpeechProbability)
            {
                _heardSpeech = true;
                _speaking = true;
                _silenceSamples = 0;
            }

            return false;
        }

        if (_speaking)
        {
            if (speechProbability <= SilenceProbability)
            {
                _speaking = false;
                _silenceSamples = _frameSamples;
            }

            return false;
        }

        if (speechProbability >= SpeechProbability)
        {
            _speaking = true;
            // The resuming frame is included in the pause duration: at 32 ms
            // per frame, a one-second pause can otherwise lose the partial
            // edge frames and land one frame short of the threshold.
            bool boundary = _silenceSamples + _frameSamples >= _pauseSamples;
            _silenceSamples = 0;
            return boundary;
        }

        // Still in the pause: frames in the 0.35..0.5 hysteresis band count as
        // silence too, so a pause is not shortened by the transition frames.
        _silenceSamples += _frameSamples;
        return false;
    }
}
