namespace TranscribeCppSharp.Dictation.Vad;

/// <summary>
/// Tuning of the live voice-activity endpoint policy. All durations are
/// milliseconds of captured audio, not wall-clock time.
/// </summary>
/// <param name="Threshold">Probability at or above which a frame counts as speech.</param>
/// <param name="MinSpeechMs">Speech duration required before a run is considered real.</param>
/// <param name="MinSilenceMs">Silence required after speech before an endpoint fires.</param>
/// <param name="HangoverMs">Extra tolerance subtracted from the measured silence.</param>
/// <param name="AutoStop">Whether an endpoint also requests stopping the dictation.</param>
public sealed record VadEndpointOptions(
    float Threshold = 0.5f,
    int MinSpeechMs = 250,
    int MinSilenceMs = 700,
    int HangoverMs = 120,
    bool AutoStop = false)
{
    /// <summary>Validates the tuning values; throws on an unusable configuration.</summary>
    public void Validate()
    {
        if (float.IsNaN(Threshold) || Threshold is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(Threshold), Threshold, "VAD threshold must be within [0, 1].");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(MinSpeechMs);
        ArgumentOutOfRangeException.ThrowIfNegative(MinSilenceMs);
        ArgumentOutOfRangeException.ThrowIfNegative(HangoverMs);
    }
}
