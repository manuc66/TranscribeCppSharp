namespace TranscribeCppSharp.Dictation.Vad;

/// <summary>Result of feeding one VAD frame to <see cref="VadEndpointPolicy"/>.</summary>
/// <param name="SpeechStarted">A valid speech run started on this frame.</param>
/// <param name="SpeechEnded">A valid speech run ended after enough trailing silence.</param>
/// <param name="AutoStopRequested">The endpoint policy asks the dictation to stop.</param>
public readonly record struct VadEndpointUpdate(bool SpeechStarted, bool SpeechEnded, bool AutoStopRequested)
{
    /// <summary>No event on this frame.</summary>
    public static readonly VadEndpointUpdate None = new(false, false, false);
}
