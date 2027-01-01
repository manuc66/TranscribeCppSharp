namespace TranscribeCppSharp.Dictation;

/// <summary>Every readable history entry plus how many files were skipped.</summary>
public sealed record DictationHistoryListing(IReadOnlyList<DictationHistoryEntry> Entries, int UnreadableCount);
