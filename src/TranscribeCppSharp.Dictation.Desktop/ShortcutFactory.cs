namespace TranscribeCppSharp.Dictation.Desktop;

internal static class ShortcutFactory
{
    public const string AppId = "io.github.manuc66.TranscribeCppSharp.Dictation";

    public static KeyChord DefaultChord()
    {
        if (!KeyChord.TryParse("Ctrl+Alt+Space", out KeyChord chord, out string? error))
        {
            throw new InvalidOperationException($"The built-in default shortcut is invalid: {error}");
        }

        return chord;
    }

    public static IGlobalShortcut Create(ShortcutMode mode, KeyChord? chord = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return mode == ShortcutMode.Hold
                ? new WindowsLowLevelShortcut()
                : new WindowsHotKeyShortcut();
        }

        if (OperatingSystem.IsLinux())
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                return new XdgPortalShortcut();
            }

            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                return new X11Shortcut(chord ?? DefaultChord());
            }

            throw new PlatformNotSupportedException(
                "No Wayland session (WAYLAND_DISPLAY) or X11 display (DISPLAY) is set; cannot register the global shortcut.");
        }

        throw new PlatformNotSupportedException(
            "This build implements global shortcuts for Windows (RegisterHotKey toggle, low-level hook hold), "
            + "Linux Wayland (xdg-desktop-portal GlobalShortcuts) and Linux X11 (XGrabKey). macOS is not implemented yet.");
    }
}
