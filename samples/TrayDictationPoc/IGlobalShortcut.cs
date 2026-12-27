namespace TrayDictationPoc;

/// <summary>
/// A global shortcut that toggles dictation from any focused application.
/// </summary>
/// <remarks>
/// Toggle rather than push-to-talk on purpose: Windows' RegisterHotKey reports
/// key presses but not releases, so a single toggle model behaves the same on
/// Windows and on Linux Wayland. Push-to-talk can use the portal's Deactivated
/// signal later if needed.
/// </remarks>
internal interface IGlobalShortcut : IDisposable
{
    /// <summary>Human-readable shortcut description for the tray tooltip.</summary>
    string Description { get; }

    /// <summary>Raised when the user activates the shortcut.</summary>
    event Action? Triggered;

    /// <summary>Raised when the shortcut binding state changes.</summary>
    event Action<string>? StatusChanged;

    /// <summary>Registers the shortcut; may complete asynchronously on Wayland.</summary>
    Task StartAsync(string parentWindow);

    /// <summary>Opens the OS shortcut configuration UI where available.</summary>
    Task ConfigureAsync(string parentWindow);
}
