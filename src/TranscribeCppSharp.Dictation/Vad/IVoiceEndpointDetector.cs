namespace TranscribeCppSharp.Dictation.Vad;

/// <summary>
/// Feeds live microphone PCM to a voice-activity model and turns its frame
/// probabilities into endpoint events. Implementations are not thread-safe:
/// call them from the single capture loop that owns the audio chunks.
/// </summary>
public interface IVoiceEndpointDetector
{
    /// <summary>Scores one arbitrary-length PCM chunk and returns the combined endpoint events.</summary>
    /// <param name="pcm">16 kHz mono float samples.</param>
    VadEndpointUpdate Observe(ReadOnlySpan<float> pcm);

    /// <summary>Clears the native streaming state and the endpoint policy.</summary>
    void Reset();
}
