namespace SystemAudioCapturePoc;

/// <summary>Creates the system audio capture backend for the current OS.</summary>
public static class SystemAudioCaptureFactory
{
    /// <summary>
    /// Creates the platform backend. Throws <see cref="PlatformNotSupportedException"/>
    /// on platforms whose backend has not been implemented in this POC.
    /// </summary>
    public static ISystemAudioCapture Create()
    {
        if (OperatingSystem.IsLinux())
        {
            return new FfmpegSystemAudioCapture();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WasapiSystemAudioCapture();
        }

        throw new PlatformNotSupportedException(
            "System audio capture is implemented for Linux (ffmpeg/Pulse monitor) and Windows "
            + "(NAudio WASAPI loopback) in this POC. macOS needs a Core Audio tap or "
            + "ScreenCaptureKit helper, which is not implemented yet.");
    }
}
