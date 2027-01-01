namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Pure fallback policy: hold mode needs a backend that reports key release.
/// When the backend cannot, the app says so and uses toggle mode instead of
/// leaving the user stuck in a dictation that never stops.
/// </summary>
internal static class ShortcutSelection
{
    internal static ShortcutMode EffectiveMode(ShortcutMode requested, bool supportsRelease)
        => requested == ShortcutMode.Hold && !supportsRelease ? ShortcutMode.Toggle : requested;

    internal static string? FallbackMessage(ShortcutMode requested, bool supportsRelease)
        => requested == ShortcutMode.Hold && !supportsRelease
            ? "Hold mode is unavailable with this shortcut backend; using toggle."
            : null;
}
