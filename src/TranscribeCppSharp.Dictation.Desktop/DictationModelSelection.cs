namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Chosen model path and language hint persisted for the tray app.</summary>
internal sealed record DictationSelection(string ModelPath, string? Language = null);

/// <summary>
/// Stores the tray dictation model/language choice next to the dictation config
/// (<c>dictation-model.json</c>), so it does not collide with the strict schema
/// of <c>dictation.json</c>.
/// </summary>
internal static class DictationSelectionStore
{
    private const string FileName = "dictation-model.json";
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static string ResolvePath()
    {
        string config = DictationConfigPath.ResolveDefault();
        string? directory = Path.GetDirectoryName(config);
        return Path.Combine(directory ?? ".", FileName);
    }

    internal static DictationSelection? Load()
    {
        string path = ResolvePath();
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return System.Text.Json.JsonSerializer.Deserialize<DictationSelection>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal static bool Save(DictationSelection selection)
    {
        ArgumentNullCheck(selection);
        string path = ResolvePath();
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(selection, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ArgumentNullCheck(DictationSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(selection.ModelPath);
    }
}

/// <summary>Saved screen position of the floating dictation indicator.</summary>
internal sealed record FloatingIndicatorPosition(int X, int Y);

/// <summary>Persists the floating indicator position next to the other tray settings.</summary>
internal static class FloatingIndicatorPositionStore
{
    private const string FileName = "dictation-indicator.json";
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static string ResolvePath()
    {
        string config = DictationConfigPath.ResolveDefault();
        string? directory = Path.GetDirectoryName(config);
        return Path.Combine(directory ?? ".", FileName);
    }

    internal static FloatingIndicatorPosition? Load()
    {
        string path = ResolvePath();
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return System.Text.Json.JsonSerializer.Deserialize<FloatingIndicatorPosition>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal static bool Save(FloatingIndicatorPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        string path = ResolvePath();
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(position, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
