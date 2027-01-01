namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// A global shortcut that triggers dictation from any focused application.
/// Backends that can observe the key release report it so the controller can
/// offer push-to-talk (hold) mode; the others raise <see cref="Pressed"/> only
/// and declare <see cref="SupportsRelease"/> false.
/// </summary>
internal interface IGlobalShortcut : IDisposable
{
    /// <summary>Human-readable shortcut description for the tray tooltip.</summary>
    string Description { get; }

    /// <summary>True when <see cref="Released"/> is raised for the same activation.</summary>
    bool SupportsRelease { get; }

    /// <summary>Raised when the user presses the shortcut.</summary>
    event Action? Pressed;

    /// <summary>Raised when the user releases the shortcut, when supported.</summary>
    event Action? Released;

    /// <summary>Raised when the shortcut binding state changes.</summary>
    event Action<string>? StatusChanged;

    /// <summary>Registers the shortcut; may complete asynchronously on Wayland.</summary>
    Task StartAsync(string parentWindow);

    /// <summary>Opens the OS shortcut configuration UI where available.</summary>
    Task ConfigureAsync(string parentWindow);
}
