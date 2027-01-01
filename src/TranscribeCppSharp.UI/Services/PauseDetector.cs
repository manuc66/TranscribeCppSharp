namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Decides when a chunk starts a new transcript block: speech, then a pause of
/// at least <see cref="_pauseSeconds"/> below <see cref="PauseSilenceLevel"/>,
/// then speech again. The level is the display scale from
/// <see cref="TranscriptionService.InputLevel"/>, so the threshold is a
/// heuristic rather than a calibrated silence detector and is unverified
/// against real microphones in this project.
/// </summary>
internal sealed class PauseDetector
{
    /// <summary>Display level below which a chunk counts as silence.</summary>
    internal const double PauseSilenceLevel = 0.04;

    private const int SampleRate = 16000;

    private readonly double _pauseSeconds;
    private bool _heardSpeech;
    private double _silenceSeconds;

    /// <summary>
    /// <paramref name="pauseSeconds"/> is how much silence after speech counts
    /// as a pause; zero or less disables block splitting entirely.
    /// </summary>
    public PauseDetector(double pauseSeconds)
    {
        _pauseSeconds = Math.Max(0, pauseSeconds);
    }

    /// <summary>
    /// Feeds one chunk and returns true when it resumes speech after a pause,
    /// which is the update that ends the previous block.
    /// </summary>
    public bool Add(double level, int sampleCount)
    {
        if (_pauseSeconds <= 0 || sampleCount <= 0)
        {
            return false;
        }

        if (level < PauseSilenceLevel)
        {
            if (_heardSpeech)
            {
                _silenceSeconds += sampleCount / (double)SampleRate;
            }

            return false;
        }

        bool boundary = _heardSpeech && _silenceSeconds >= _pauseSeconds;
        _heardSpeech = true;
        _silenceSeconds = 0;
        return boundary;
    }
}
