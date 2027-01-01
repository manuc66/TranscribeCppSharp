using System.Globalization;
using System.Text;
using TranscribeCppSharp.Dictation;

namespace TranscribeCppSharp.Cli;

/// <summary>
/// Reads the local dictation history: <c>transcribe history [list|search|show]</c>.
/// Read-only, local only, no model or native library needed.
/// </summary>
internal static class HistoryCommand
{
    internal const int DefaultLimit = 20;

    internal const string Usage = """
        Dictation history saved on this machine.

        Usage: transcribe history [command] [options]

          transcribe history [list] [--limit N] [--json]
              List saved dictations, newest first (default limit 20).

          transcribe history search <word>... [--limit N] [--json]
              Every word must appear in the raw or delivered text
              (case-insensitive substring; no stemming or ranking).

          transcribe history show <id> [--json]
              Print one dictation with its raw and delivered text.

          transcribe history delete <id> --yes
              Delete one dictation permanently. --yes is required because
              the deletion cannot be undone.

          --json          print the JSON contract instead of text
          --limit <n>     maximum number of entries (positive integer,
                          default 20)

        History is stored locally as owner-only plaintext JSON under
        TranscribeCppSharp/dictation-history in the user data directory
        (~/.local/share on Linux, %LOCALAPPDATA% on Windows). Override the
        directory with TRANSCRIBE_DICTATION_HISTORY_DIR. It is not encrypted
        with the OS vault; protect the account and disk.
        """;

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store = null)
    {
        try
        {
            return RunCore(args, stdout, stderr, store);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static string Preview(string? text, int maxLength = 80)
        => DictationHistoryFormat.Preview(text, maxLength);

    private static int RunCore(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store)
    {
        if (args.Length == 0)
        {
            return RunList([], stdout, stderr, store);
        }

        switch (args[0])
        {
            case "--help":
            case "-h":
                stdout.WriteLine(Usage);
                return 0;
            case "list":
                return RunList(args[1..], stdout, stderr, store);
            case "search":
                return RunSearch(args[1..], stdout, stderr, store);
            case "show":
                return RunShow(args[1..], stdout, stderr, store);
            case "delete":
                return RunDelete(args[1..], stdout, stderr, store);
            default:
                stderr.WriteLine(
                    $"Unknown history command '{args[0]}'. Use list, search, show or delete (see 'transcribe history --help').");
                return 1;
        }
    }

    private static int RunList(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store)
    {
        if (!TryParseCommonOptions(args, allowQuery: false, out List<string> _, out int limit, out bool json, out string? error))
        {
            stderr.WriteLine(error);
            return 1;
        }

        DictationHistoryListing listing = ResolveStore(store).ListDetailed();
        WarnUnreadable(listing, stderr);
        IReadOnlyList<DictationHistoryEntry> entries = DictationHistorySearch.Search(listing.Entries, null, limit);
        WriteList(entries, json, stdout);
        return 0;
    }

    private static int RunSearch(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store)
    {
        if (!TryParseCommonOptions(args, allowQuery: true, out List<string> words, out int limit, out bool json, out string? error))
        {
            stderr.WriteLine(error);
            return 1;
        }

        if (words.Count == 0)
        {
            stderr.WriteLine("history search requires at least one query word.");
            return 1;
        }

        DictationHistoryListing listing = ResolveStore(store).ListDetailed();
        WarnUnreadable(listing, stderr);
        IReadOnlyList<DictationHistoryEntry> entries = DictationHistorySearch.Search(
            listing.Entries,
            string.Join(' ', words),
            limit);
        WriteList(entries, json, stdout);
        return 0;
    }

    private static int RunShow(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store)
    {
        string? id = null;
        bool json = false;
        foreach (string arg in args)
        {
            if (arg == "--json")
            {
                json = true;
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                stderr.WriteLine($"Unknown option '{arg}'.");
                return 1;
            }
            else if (id is null)
            {
                id = arg;
            }
            else
            {
                stderr.WriteLine($"Unexpected argument '{arg}'.");
                return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            stderr.WriteLine("history show requires an entry id.");
            return 1;
        }

        DictationHistoryEntry? entry = ResolveStore(store).Get(id);
        if (entry is null)
        {
            stderr.WriteLine($"No history entry with id '{id}'.");
            return 1;
        }

        if (json)
        {
            stdout.WriteLine(DictationHistoryJson.SerializeEntry(entry));
            return 0;
        }

        WriteShow(entry, stdout);
        return 0;
    }

    private static int RunDelete(string[] args, TextWriter stdout, TextWriter stderr, DictationHistoryStore? store)
    {
        string? id = null;
        bool yes = false;
        foreach (string arg in args)
        {
            if (arg == "--yes")
            {
                yes = true;
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                stderr.WriteLine($"Unknown option '{arg}'.");
                return 1;
            }
            else if (id is null)
            {
                id = arg;
            }
            else
            {
                stderr.WriteLine($"Unexpected argument '{arg}'.");
                return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            stderr.WriteLine("history delete requires an entry id.");
            return 1;
        }

        if (!yes)
        {
            stderr.WriteLine("history delete is permanent: pass --yes to confirm.");
            return 1;
        }

        if (!ResolveStore(store).Delete(id))
        {
            stderr.WriteLine($"No history entry with id '{id}'.");
            return 1;
        }

        stdout.WriteLine($"Deleted {id}.");
        return 0;
    }

    private static bool TryParseCommonOptions(
        string[] args,
        bool allowQuery,
        out List<string> positionals,
        out int limit,
        out bool json,
        out string? error)
    {
        positionals = [];
        limit = DefaultLimit;
        json = false;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--json":
                    json = true;
                    break;
                case "--limit":
                    if (i + 1 >= args.Length)
                    {
                        error = "Option --limit requires a positive integer.";
                        return false;
                    }

                    string value = args[++i];
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit <= 0)
                    {
                        error = $"Invalid --limit value '{value}': expected a positive integer.";
                        return false;
                    }

                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        error = $"Unknown option '{arg}'.";
                        return false;
                    }

                    if (!allowQuery)
                    {
                        error = $"Unexpected argument '{arg}'.";
                        return false;
                    }

                    positionals.Add(arg);
                    break;
            }
        }

        return true;
    }

    private static DictationHistoryStore ResolveStore(DictationHistoryStore? store)
        => store ?? new DictationHistoryStore(DictationHistoryPath.ResolveDefault());

    private static void WarnUnreadable(DictationHistoryListing listing, TextWriter stderr)
    {
        if (listing.UnreadableCount > 0)
        {
            stderr.WriteLine($"{listing.UnreadableCount} unreadable history file(s) skipped.");
        }
    }

    private static void WriteList(IReadOnlyList<DictationHistoryEntry> entries, bool json, TextWriter stdout)
    {
        if (json)
        {
            stdout.WriteLine(DictationHistoryJson.SerializeList(entries));
            return;
        }

        foreach (DictationHistoryEntry entry in entries)
        {
            stdout.WriteLine(FormatLine(entry));
        }
    }

    private static string FormatLine(DictationHistoryEntry entry)
    {
        string id = entry.Id ?? "-";
        string saved = entry.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string delivery = string.IsNullOrWhiteSpace(entry.Delivery) ? "-" : entry.Delivery;
        string app = string.IsNullOrWhiteSpace(entry.AppId) ? "-" : entry.AppId;
        return $"{id}  {saved}  {delivery}  {app}  {Preview(entry.DeliveredText)}";
    }

    private static void WriteShow(DictationHistoryEntry entry, TextWriter stdout)
    {
        string saved = entry.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string duration = entry.DurationMs is { } ms
            ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms"
            : "-";
        stdout.WriteLine($"id       : {entry.Id ?? "-"}");
        stdout.WriteLine($"saved    : {saved}");
        stdout.WriteLine($"model    : {entry.Model ?? "-"}");
        stdout.WriteLine($"app      : {entry.AppId ?? "-"}");
        stdout.WriteLine($"delivery : {entry.Delivery ?? "-"}");
        stdout.WriteLine($"duration : {duration}");
        stdout.WriteLine($"error    : {entry.Error ?? "-"}");
        stdout.WriteLine("raw:");
        stdout.WriteLine(entry.RawText);
        stdout.WriteLine("delivered:");
        stdout.WriteLine(entry.DeliveredText);
    }
}
