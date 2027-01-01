namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Decides when a chunk starts a new transcript block: speech, then a pause of
/// at least <see cref="PauseSeconds"/> below <see cref="PauseSilenceLevel"/>,
/// then speech again. The level is the display scale from
/// <see cref="TranscriptionService.InputLevel"/>, so the threshold is a
/// heuristic rather than a calibrated silence detector and is unverified
/// against real microphones in this project.
/// </summary>
internal sealed class PauseDetector
{
    /// <summary>Display level below which a chunk counts as silence.</summary>
    internal const double PauseSilenceLevel = 0.04;

    /// <summary>Seconds of silence after speech that count as a pause.</summary>
    internal const double PauseSeconds = 1.0;

    private const int SampleRate = 16000;

    private bool _heardSpeech;
    private double _silenceSeconds;

    /// <summary>
    /// Feeds one chunk and returns true when it resumes speech after a pause,
    /// which is the update that ends the previous block.
    /// </summary>
    public bool Add(double level, int sampleCount)
    {
        if (sampleCount <= 0)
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

        bool boundary = _heardSpeech && _silenceSeconds >= PauseSeconds;
        _heardSpeech = true;
        _silenceSeconds = 0;
        return boundary;
    }
}
