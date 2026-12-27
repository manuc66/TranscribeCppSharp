namespace SystemAudioCapturePoc;

/// <summary>
/// Captures the system's playback audio as 16 kHz mono float PCM.
/// </summary>
/// <remarks>
/// This is the common contract the POC tries to keep across platforms. The
/// Linux implementation runs ffmpeg over the Pulse/PipeWire monitor source;
/// the Windows implementation uses NAudio's WASAPI loopback capture.
/// </remarks>
public interface ISystemAudioCapture : IDisposable
{
    /// <summary>A short label naming the backend and default source.</summary>
    string Description { get; }

    /// <summary>Starts capturing. Calling it twice while running does nothing.</summary>
    void StartCapture();

    /// <summary>Stops capturing and releases the underlying capture resources.</summary>
    void StopCapture();

    /// <summary>
    /// Returns the audio captured since the previous call, as mono float
    /// samples at 16 kHz. Throws if the capture backend failed.
    /// </summary>
    float[] ReadAvailable();
}
