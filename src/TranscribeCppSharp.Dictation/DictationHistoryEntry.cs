namespace TranscribeCppSharp.Dictation;

/// <summary>One saved dictation: the raw and delivered text plus a little metadata.</summary>
public sealed record DictationHistoryEntry
{
    /// <summary>When the dictation was saved.</summary>
    public required DateTimeOffset SavedAt { get; init; }

    /// <summary>The raw text returned by the speech model.</summary>
    public required string RawText { get; init; }

    /// <summary>The text after the output pipeline (same as raw when no rule changed it).</summary>
    public required string DeliveredText { get; init; }

    /// <summary>The model that produced the text, as named by the caller.</summary>
    public string? Model { get; init; }

    /// <summary>The focused application id used for per-app rules, when known.</summary>
    public string? AppId { get; init; }

    /// <summary>How long the dictation capture lasted, in milliseconds, when recorded.</summary>
    public long? DurationMs { get; init; }

    /// <summary>How the text was delivered: pasted, clipboard or failed.</summary>
    public string? Delivery { get; init; }

    /// <summary>Delivery or pipeline error reported for this dictation, when any.</summary>
    public string? Error { get; init; }

    /// <summary>Absolute path of the entry's JSON file, set by the store.</summary>
    public string? FilePath { get; init; }

    /// <summary>The entry id: the file name without its extension, or null when unsaved.</summary>
    public string? Id => string.IsNullOrEmpty(FilePath)
        ? null
        : Path.GetFileNameWithoutExtension(FilePath);
}
