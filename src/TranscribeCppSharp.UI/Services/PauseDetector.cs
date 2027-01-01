namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Decides when a chunk starts a new transcript block: speech, then a pause of
/// at least <see cref="_pauseSeconds"/> in the background noise, then speech
/// again. The threshold adapts to the measured noise floor instead of being a
/// fixed level, so constant or fluctuating background noise above the old 0.04
/// display floor no longer hides pauses.
/// </summary>
/// <remarks>
/// The input is the display scale from <see cref="TranscriptionService.InputLevel"/>
/// (square root of RMS, 0..1), not a calibrated measurement. This is still a
/// level heuristic rather than a voice activity detector: speech-like noise or
/// a noise floor that jumps up faster than the floor tracks can fool it, and it
/// has not been verified against real microphones in this project.
/// <para>
/// Noise floor: weighted 20th percentile of the display levels in the last
/// <see cref="NoiseWindowSeconds"/> seconds of audio. It starts at the absolute
/// minimum and drops to the percentile immediately when the percentile is lower,
/// but rises at most <see cref="FloorRisePerSecond"/> per second, so a long
/// continuous speech stretch does not drag the floor up to speech level. The
/// speech threshold is <c>max(MinSilenceLevel, floor * SpeechFactor)</c>.
/// </para>
/// <para>
/// A level above the threshold is only treated as speech after at least
/// <see cref="MinSpeechSeconds"/> of it, so a short noise blip inside a pause
/// neither ends the pause nor resets the accumulated silence. Silence is counted
/// in samples, not float seconds: summing seconds chunk by chunk can land a hair
/// below the threshold (5334 + 5333 + 5333 samples at 16 kHz is exactly one
/// second but 0.9999999999999999 s as doubles).
/// </para>
/// </remarks>
internal sealed class PauseDetector
{
    /// <summary>Lowest speech threshold on the input display scale.</summary>
    internal const double MinSilenceLevel = 0.04;

    /// <summary>Speech level must reach the noise floor times this to count as speech.</summary>
    internal const double SpeechFactor = 1.5;

    /// <summary>Seconds of recent audio the noise-floor percentile covers.</summary>
    internal const double NoiseWindowSeconds = 4.0;

    /// <summary>Percentile of the recent levels taken as the noise floor.</summary>
    internal const double NoisePercentile = 0.2;

    /// <summary>Fastest the noise floor may rise, in display-level units per second.</summary>
    internal const double FloorRisePerSecond = 0.08;

    /// <summary>How long a level above the threshold must last to count as speech.</summary>
    internal const double MinSpeechSeconds = 0.3;

    private const int SampleRate = 16000;
    private const int WindowSamples = (int)(NoiseWindowSeconds * SampleRate);
    private const int MinSpeechSamples = (int)(MinSpeechSeconds * SampleRate);

    private readonly double _pauseSeconds;
    private readonly Queue<(double Level, int Samples)> _window = new();

    private long _windowSamples;
    private double _floor = MinSilenceLevel;
    private bool _heardSpeech;
    private long _silenceSamples;
    private long _resumeSamples;

    /// <summary>
    /// <paramref name="pauseSeconds"/> is how much silence in the background
    /// noise counts as a pause; zero or less disables block splitting entirely.
    /// </summary>
    public PauseDetector(double pauseSeconds)
    {
        _pauseSeconds = Math.Max(0, pauseSeconds);
    }

    /// <summary>
    /// Feeds one chunk and returns true when sustained speech resumes after a
    /// pause, which is the update that ends the previous block.
    /// </summary>
    public bool Add(double level, int sampleCount)
    {
        if (_pauseSeconds <= 0 || sampleCount <= 0)
        {
            return false;
        }

        UpdateNoiseFloor(level, sampleCount);
        double threshold = Math.Max(MinSilenceLevel, _floor * SpeechFactor);
        bool above = level >= threshold;

        if (!_heardSpeech)
        {
            if (above)
            {
                _resumeSamples += sampleCount;
                if (_resumeSamples >= MinSpeechSamples)
                {
                    _heardSpeech = true;
                    _silenceSamples = 0;
                    _resumeSamples = 0;
                }
            }
            else
            {
                _resumeSamples = 0;
            }

            return false;
        }

        if (above)
        {
            _resumeSamples += sampleCount;
            if (_resumeSamples >= MinSpeechSamples)
            {
                bool boundary = _silenceSamples >= _pauseSeconds * SampleRate;
                _silenceSamples = 0;
                return boundary;
            }

            return false;
        }

        _resumeSamples = 0;
        _silenceSamples += sampleCount;
        return false;
    }

    private void UpdateNoiseFloor(double level, int sampleCount)
    {
        _window.Enqueue((level, sampleCount));
        _windowSamples += sampleCount;
        while (_windowSamples > WindowSamples && _window.Count > 0)
        {
            _windowSamples -= _window.Dequeue().Samples;
        }

        double percentile = WeightedPercentile();
        if (percentile < _floor)
        {
            _floor = Math.Max(MinSilenceLevel, percentile);
        }
        else
        {
            double rise = FloorRisePerSecond * (sampleCount / (double)SampleRate);
            _floor = Math.Min(percentile, _floor + rise);
        }
    }

    private double WeightedPercentile()
    {
        if (_windowSamples <= 0)
        {
            return _floor;
        }

        var sorted = new List<(double Level, int Samples)>(_window);
        sorted.Sort((left, right) => left.Level.CompareTo(right.Level));

        double target = _windowSamples * NoisePercentile;
        long cumulative = 0;
        foreach ((double level, int samples) in sorted)
        {
            cumulative += samples;
            if (cumulative >= target)
            {
                return level;
            }
        }

        return sorted[^1].Level;
    }
}
