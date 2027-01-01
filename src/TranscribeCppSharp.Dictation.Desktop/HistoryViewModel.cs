using System.Collections.ObjectModel;
using System.Globalization;
using DictationPoc;
using TranscribeCppSharp.Dictation;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>One row of the history window, with display-ready columns.</summary>
internal sealed record HistoryRow(DictationHistoryEntry Entry)
{
    public string Id => Entry.Id ?? "-";

    public string SavedAtDisplay => Entry.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string App => string.IsNullOrWhiteSpace(Entry.AppId) ? "-" : Entry.AppId;

    public string Delivery => string.IsNullOrWhiteSpace(Entry.Delivery) ? "-" : Entry.Delivery;

    public string Preview => DictationHistoryFormat.Preview(Entry.DeliveredText);

    public string RawText => Entry.RawText;

    public string DeliveredText => Entry.DeliveredText;

    public string Model => string.IsNullOrWhiteSpace(Entry.Model) ? "-" : Entry.Model;

    public string Duration => Entry.DurationMs is { } ms
        ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms"
        : "-";

    public string Error => string.IsNullOrWhiteSpace(Entry.Error) ? "-" : Entry.Error;

    public string ListLine => $"{SavedAtDisplay}  {Delivery}  {App}  {Preview}";
}

/// <summary>
/// Testable logic of the dictation history window: search through
/// <see cref="DictationHistorySearch"/> (LexiSharp), selection, copy of the
/// delivered text and deletion. The Avalonia window only wires controls to it.
/// </summary>
internal sealed class HistoryViewModel
{
    private readonly DictationHistoryStore _store;
    private readonly Action<string> _copyText;

    internal HistoryViewModel(DictationHistoryStore store, Action<string>? copyText = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _copyText = copyText ?? ClipboardWriter.Write;
    }

    public ObservableCollection<HistoryRow> Entries { get; } = [];

    public string SearchQuery { get; private set; } = string.Empty;

    public HistoryRow? SelectedEntry { get; private set; }

    public string? Status { get; private set; }

    public int UnreadableCount { get; private set; }

    /// <summary>Replaces the search query and refreshes the list.</summary>
    public void SetQuery(string? query)
    {
        SearchQuery = query ?? string.Empty;
        Refresh();
    }

    /// <summary>Reloads the entries, keeping the selection when it is still listed.</summary>
    public void Refresh()
    {
        DictationHistoryListing listing = _store.ListDetailed();
        UnreadableCount = listing.UnreadableCount;
        string? selectedId = SelectedEntry?.Id;

        IReadOnlyList<DictationHistoryEntry> matches = DictationHistorySearch.Search(listing.Entries, SearchQuery);
        Entries.Clear();
        foreach (DictationHistoryEntry entry in matches)
        {
            Entries.Add(new HistoryRow(entry));
        }

        HistoryRow? next = selectedId is null
            ? null
            : Entries.FirstOrDefault(row => row.Id == selectedId);
        SelectedEntry = next ?? Entries.FirstOrDefault();
        Status = UnreadableCount > 0
            ? $"{UnreadableCount} unreadable history file(s) skipped."
            : null;
    }

    /// <summary>Selects a row from the current list; null clears the selection.</summary>
    public void Select(HistoryRow? row)
    {
        if (row is null)
        {
            SelectedEntry = null;
            return;
        }

        SelectedEntry = Entries.Contains(row)
            ? row
            : Entries.FirstOrDefault(candidate => candidate.Id == row.Id);
    }

    /// <summary>Copies the selected delivered text to the clipboard.</summary>
    /// <returns>True when the clipboard accepted the text.</returns>
    public bool CopySelected()
    {
        if (SelectedEntry is null)
        {
            Status = "No history entry selected.";
            return false;
        }

        try
        {
            _copyText(SelectedEntry.DeliveredText);
            Status = $"Copied {SelectedEntry.DeliveredText.Length} chars to clipboard.";
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            Status = $"Clipboard failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Deletes the selected entry from disk and refreshes the list.</summary>
    /// <returns>True when the entry was removed.</returns>
    public bool DeleteSelected()
    {
        HistoryRow? selected = SelectedEntry;
        if (selected is null)
        {
            Status = "No history entry selected.";
            return false;
        }

        string id = selected.Id;
        bool deleted;
        try
        {
            deleted = _store.Delete(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not delete history entry '{id}': {ex.Message}";
            return false;
        }

        Refresh();
        Status = deleted
            ? $"Deleted {id}."
            : $"History entry '{id}' was already gone.";
        return deleted;
    }
}
