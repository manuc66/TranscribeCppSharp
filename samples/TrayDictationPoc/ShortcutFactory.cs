namespace TrayDictationPoc;

internal static class ShortcutFactory
{
    public const string AppId = "io.github.manuc66.TranscribeCppSharp.Dictation";

    public static IGlobalShortcut Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsHotKeyShortcut();
        }

        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            return new XdgPortalShortcut();
        }

        throw new PlatformNotSupportedException(
            "This POC implements global shortcuts for Windows (RegisterHotKey) and Linux Wayland "
            + "(xdg-desktop-portal GlobalShortcuts). X11 XGrabKey and macOS are not implemented yet.");
    }
}
