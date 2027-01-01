namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Modifier keys of a shortcut chord, independent of any OS.</summary>
[Flags]
internal enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    Super = 8,
}

/// <summary>
/// A parsed shortcut chord such as <c>Ctrl+Alt+Space</c>. Parsing is pure so
/// it can be tested without a display server; <see cref="KeysymName"/> maps a
/// display key name to an X11 keysym name.
/// </summary>
internal readonly record struct KeyChord(KeyModifiers Modifiers, string Key)
{
    private static readonly Dictionary<string, KeyModifiers> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = KeyModifiers.Ctrl,
        ["control"] = KeyModifiers.Ctrl,
        ["alt"] = KeyModifiers.Alt,
        ["shift"] = KeyModifiers.Shift,
        ["super"] = KeyModifiers.Super,
        ["win"] = KeyModifiers.Super,
        ["meta"] = KeyModifiers.Super,
    };

    private static readonly Dictionary<string, string> KeysymAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = "space",
        ["enter"] = "Return",
        ["return"] = "Return",
        ["esc"] = "Escape",
        ["escape"] = "Escape",
        ["tab"] = "Tab",
        ["backspace"] = "BackSpace",
        ["del"] = "Delete",
        ["delete"] = "Delete",
        ["ins"] = "Insert",
        ["insert"] = "Insert",
    };

    /// <summary>Parses a chord such as <c>Ctrl+Alt+Space</c>.</summary>
    /// <param name="text">The chord text; modifier order and case are ignored.</param>
    /// <param name="chord">The parsed chord when this returns true.</param>
    /// <param name="error">The reason it was rejected, when this returns false.</param>
    /// <returns>True when the text is a valid chord with at least one modifier.</returns>
    public static bool TryParse(string? text, out KeyChord chord, out string? error)
    {
        chord = default;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "The shortcut is empty.";
            return false;
        }

        string[] tokens = text.Split('+');
        if (tokens.Length < 2)
        {
            error = "The shortcut needs at least one modifier and a key (for example Ctrl+Alt+Space).";
            return false;
        }

        KeyModifiers modifiers = KeyModifiers.None;
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            string token = tokens[i].Trim();
            if (!ModifierAliases.TryGetValue(token, out KeyModifiers modifier))
            {
                error = string.IsNullOrWhiteSpace(token)
                    ? "The shortcut contains an empty token."
                    : $"Unknown shortcut modifier '{token}'.";
                return false;
            }

            modifiers |= modifier;
        }

        string key = tokens[^1].Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            error = "The shortcut has no key.";
            return false;
        }

        if (ModifierAliases.ContainsKey(key))
        {
            error = $"The shortcut has no key: '{key}' is a modifier.";
            return false;
        }

        if (modifiers == KeyModifiers.None)
        {
            error = "The shortcut needs at least one modifier.";
            return false;
        }

        chord = new KeyChord(modifiers, key);
        return true;
    }

    /// <summary>Returns the canonical display form, modifiers in Ctrl, Alt, Shift, Super order.</summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(KeyModifiers.Ctrl))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(KeyModifiers.Super))
        {
            parts.Add("Super");
        }

        parts.Add(Key);
        return string.Join('+', parts);
    }

    /// <summary>
    /// Maps a display key name to the X11 keysym name accepted by
    /// <c>XStringToKeysym</c>. Unknown names are passed through unchanged.
    /// </summary>
    public static string KeysymName(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return KeysymAliases.TryGetValue(key, out string? mapped) ? mapped : key;
    }
}
