using System.Globalization;
using LexiSharp.Core;
using LexiSharp.Indexing;
using LexiSharp.Linguistics;
using LexiSharp.Ranking;

namespace TranscribeCppSharp.Dictation;

/// <summary>
/// Local search over dictation entries, powered by LexiSharp: the entries are
/// indexed in memory (raw and delivered text), and every query token is made a
/// required term so all words must match, then ranked by BM25. A blank query
/// returns every entry newest first; a non-blank query whose tokens are all
/// separators returns nothing. The index is rebuilt per query (fine for a local
/// history of this size; no persistent index is written).
/// </summary>
public static class DictationHistorySearch
{
    /// <summary>Filters and ranks entries against a query, optionally bounded by a limit.</summary>
    /// <param name="entries">The entries to search.</param>
    /// <param name="query">The query text; blank returns every entry newest first.</param>
    /// <param name="limit">Maximum number of results, or null for all.</param>
    /// <returns>The matching entries, best BM25 score first; ties keep newest first.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is zero or negative.</exception>
    public static IReadOnlyList<DictationHistoryEntry> Search(
        IReadOnlyList<DictationHistoryEntry> entries,
        string? query,
        int? limit = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (limit is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be positive.");
        }

        List<DictationHistoryEntry> ordered = entries
            .OrderByDescending(entry => entry.SavedAt)
            .ThenByDescending(entry => entry.FilePath ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return limit is { } maxBlank ? ordered.Take(maxBlank).ToList() : ordered;
        }

        IReadOnlyList<string> terms = Tokenizer.Default.Tokenize(query);
        if (terms.Count == 0)
        {
            return [];
        }

        var byId = new Dictionary<string, DictationHistoryEntry>(StringComparer.Ordinal);
        var documents = new List<SearchDocument>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            DictationHistoryEntry entry = ordered[i];
            string id = i.ToString("D8", CultureInfo.InvariantCulture);
            byId[id] = entry;
            string text = string.Equals(entry.RawText, entry.DeliveredText, StringComparison.Ordinal)
                ? entry.DeliveredText
                : entry.RawText + "\n" + entry.DeliveredText;
            documents.Add(new SearchDocument(id, text));
        }

        var engine = new RankedTextSearchEngine(new InMemoryTextIndex(), new Bm25Scorer());
        engine.Index(documents);
        string requiredQuery = string.Join(
            ' ',
            terms.Distinct(StringComparer.Ordinal).Select(term => "+" + term));
        IReadOnlyList<SearchResult> results = engine.Search(
            requiredQuery,
            new SearchOptions(Limit: limit ?? ordered.Count, ParseQuerySyntax: true));
        return results.Select(result => byId[result.DocumentId]).ToList();
    }
}
