using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.SharedSource;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.Voiceprint;

namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// The local history: one JSON document per finished transcription, stored
/// encrypted with a vault-backed key under <c>&lt;cache&gt;/../history</c>,
/// beside the log and the settings.
/// </summary>
/// <remarks>
/// Nothing leaves the machine, and nothing is inferred: the document holds the
/// run's result and the few facts needed to name it (audio path, model,
/// language). It is self-contained, so an entry can be reopened after the audio
/// file has been moved or deleted. Files are AES-256-GCM encrypted with a
/// dedicated <c>history</c> vault key (purpose-bound to the file name), and
/// legacy plaintext entries are migrated on read. A file that cannot be parsed
/// or decrypted is skipped rather than taking the whole list down.
/// <para>
/// Writes go to a temporary file and are then moved into place, so a crash
/// mid-write leaves no half-written entry for the next launch to skip.
/// </para>
/// </remarks>
public static class TranscriptionHistory
{
#if NET9_0_OR_GREATER
    private static readonly System.Threading.Lock Gate = new();
#else
    private static readonly object Gate = new(); // NOSONAR S9422: net8.0 has no System.Threading.Lock; the net9+ branch uses it.
#endif

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // SpeakerSegmentResult.Probability is NaN when the diarizer reports no
        // confidence, and an Infinity can appear in a score. The default writer
        // refuses both, which made every diarized run fail to save.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private const string HistoryKeyName = "history";
    private const string HistoryPurposePrefix = "transcript-history:";
    private const long MaxDocumentBytes = 64L * 1024 * 1024;
    private static ReadOnlySpan<byte> ObsoleteV1Magic => "TCSVP001"u8;

    /// <summary>
    /// Where the entries are written. Null means the default beside the log;
    /// tests point it at a temporary directory.
    /// </summary>
    public static string? DirectoryOverride { get; set; }

    /// <summary>Vault used for the history key; tests inject an in-memory one.</summary>
    internal static IVaultSecretStore? VaultOverride { get; set; }

    private static IVaultSecretStore Vault => VaultOverride ?? OsVaultSecretStore.Instance;

    /// <summary>The history directory's path.</summary>
    public static string DirectoryPath
        => DirectoryOverride
        ?? Path.Combine(Path.GetDirectoryName(ModelStore.CacheRoot())!, "history");

    /// <summary>
    /// Saves one finished run and returns its entry.
    /// </summary>
    /// <param name="audioPath">The audio file the run read.</param>
    /// <param name="modelAlias">The model the run used, as the picker spells it.</param>
    /// <param name="language">The language the run reports, or was asked for.</param>
    /// <param name="diarize">Whether attribution was requested, as the exports spell it.</param>
    /// <param name="windowSeconds">The window the run used.</param>
    /// <param name="result">The transcript to keep.</param>
    /// <param name="savedAt">When to record it; now when omitted.</param>
    /// <param name="vadModel">
    /// The VAD model that trimmed silence before the run, or null when the run saw
    /// the whole file.
    /// </param>
    /// <exception cref="IOException">The directory or file could not be written.</exception>
    /// <exception cref="VoiceprintVaultException">The history vault key is unavailable.</exception>
    // UI-internal helper: every parameter is one stored field, the last two are
    // optional, and the view model plus 20-odd tests call it positionally. A
    // parameter object would churn those call sites without changing behaviour.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S107:Methods should not have too many parameters",
        Justification = "UI-internal save helper: each parameter maps to one stored field; last two are optional.")]
    public static HistoryEntry Save(
        string audioPath,
        string modelAlias,
        string language,
        string diarize,
        int windowSeconds,
        TranscriptionResult result,
        DateTimeOffset? savedAt = null,
        string? vadModel = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        DateTimeOffset stamp = savedAt ?? DateTimeOffset.Now;
        var document = new SavedRun
        {
            SavedAt = stamp,
            AudioPath = audioPath,
            ModelAlias = modelAlias,
            Language = language,
            Diarize = diarize,
            VadModel = vadModel,
            WindowSeconds = windowSeconds,
            Result = result,
        };

        lock (Gate)
        {
            string path = UniquePath(stamp);
            byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(document, Json);
            if (plaintext.Length > MaxDocumentBytes)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw new InvalidDataException(
                    $"The saved transcript would be {plaintext.Length} bytes, above the {MaxDocumentBytes} byte limit.");
            }

            try
            {
                // The directory is owner-only, the file is written 0600 and the
                // JSON is encrypted with a vault-backed key dedicated to history.
                WriteEncrypted(path, plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            return Entry(path, document);
        }
    }

    /// <summary>Every readable entry, newest first. A broken file is skipped.</summary>
    /// <remarks>
    /// A directory that cannot be enumerated is reported as empty rather than
    /// taking the History tab down: the tab exists to show what is readable, and a
    /// permission change on the folder is not a reason for the app to fail. A
    /// failure part-way through keeps the entries read so far.
    /// </remarks>
    public static IReadOnlyList<HistoryEntry> List() => ListDetailed().Entries;

    /// <summary>
    /// Every readable entry plus how many files were skipped because they could
    /// not be parsed or decrypted. The History tab reports the skipped count so a
    /// missing vault key does not look like an empty history.
    /// </summary>
    public static HistoryListing ListDetailed()
    {
        lock (Gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return new HistoryListing([], 0);
            }

            var entries = new List<HistoryEntry>();
            int unreadable = 0;
            try
            {
                // One-time migration for entries an earlier version wrote 0644:
                // every transcript already on disk becomes owner-only when the
                // list is read, not only when it is saved again.
                foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
                {
                    PrivateFile.EnsureFile(path);

                    SavedRun? document = Read(path);
                    if (document?.Result is not null)
                    {
                        entries.Add(Entry(path, document));
                    }
                    else
                    {
                        unreadable++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Return what was readable: an unreadable folder must not become
                // a failure the History tab has to report and recover from.
                UiLog.Failure("read transcription history folder", ex);
            }

            return new HistoryListing(
                entries
                    .OrderByDescending(e => e.SavedAt)
                    .ThenByDescending(e => e.FilePath, StringComparer.Ordinal)
                    .ToList(),
                unreadable);
        }
    }

    /// <summary>The run's result, or null when the file is gone or unreadable.</summary>
    public static TranscriptionResult? Load(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (Gate)
        {
            string path = ContainedPath.RequireUnder(DirectoryPath, entry.FilePath);
            return Read(path)?.Result;
        }
    }

    /// <summary>Deletes the entry's file. A file already gone is not an error.</summary>
    public static void Delete(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (Gate)
        {
            string path = ContainedPath.RequireUnder(DirectoryPath, entry.FilePath);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Removed by someone else between the check and the delete; the
                // postcondition (the file is gone) still holds.
            }
        }
    }

    /// <summary>
    /// One file name per save, with a suffix when two runs land in the same
    /// millisecond. The name sorts chronologically, which is what the list uses
    /// as its tie-break.
    /// </summary>
    private static string UniquePath(DateTimeOffset stamp)
    {
        string baseName = stamp.ToLocalTime().ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        int suffix = 0;
        while (true)
        {
            string candidate = suffix == 0
                ? Path.Combine(DirectoryPath, baseName + ".json")
                : Path.Combine(DirectoryPath, $"{baseName}-{suffix}.json");
            if (!Path.Exists(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }

    private static HistoryEntry Entry(string path, SavedRun document)
        => new()
        {
            FilePath = path,
            SavedAt = document.SavedAt,
            AudioPath = document.AudioPath,
            ModelAlias = document.ModelAlias,
            Language = document.Language,
            Diarize = document.Diarize,
            VadModel = document.VadModel,
            WindowSeconds = document.WindowSeconds,
            SegmentCount = document.Result?.Segments.Count ?? 0,
            Duration = document.Result?.Duration,
            FileSizeBytes = SizeOf(path),
        };

    /// <summary>
    /// The file's size, or 0 when it vanished or cannot be read. Used for the
    /// tab's total; a size is not worth failing a list over.
    /// </summary>
    private static long SizeOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UiLog.Failure($"read transcription history entry size '{path}'", ex);
            return 0;
        }
    }

    private static SavedRun? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = new FileInfo(path);
            if (info.Length > MaxDocumentBytes)
            {
                return null;
            }

            byte[] raw = File.ReadAllBytes(path);
            try
            {
                if (VaultCipher.HasMagic(raw))
                {
                    return ReadEncrypted(path, raw);
                }

                if (raw.AsSpan().StartsWith(ObsoleteV1Magic))
                {
                    return null;
                }

                SavedRun? legacy;
                try
                {
                    legacy = JsonSerializer.Deserialize<SavedRun>(raw, Json);
                }
                catch (JsonException ex)
                {
                    UiLog.Failure($"parse transcription history entry '{path}'", ex);
                    return null;
                }

                if (legacy?.Result is not null)
                {
                    byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(legacy, Json);
                    try
                    {
                        WriteEncrypted(path, plaintext);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plaintext);
                    }
                }

                return legacy;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(raw);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                      or VoiceprintVaultException or JsonException or CryptographicException)
        {
            // A damaged, unreadable or undecryptable entry is left out of the
            // list rather than failing the tab. Never fall back to plaintext.
            UiLog.Failure($"read transcription history entry '{path}'", ex);
            return null;
        }
    }

    private static SavedRun? ReadEncrypted(string path, byte[] raw)
    {
        byte[] keyId = VaultCipher.ReadKeyId(raw);
        byte[]? key = VaultKeyRing.TryGetExistingAsync(
                Vault,
                VaultKeyRing.KeySecretName(HistoryKeyName, keyId),
                CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (key is null)
        {
            throw new VoiceprintVaultException(
                "The history encryption key is missing from the OS vault; saved transcripts cannot be decrypted.");
        }

        byte[] plaintext = VaultCipher.Decrypt(raw, key, keyId, HistoryPurpose(path));
        try
        {
            return JsonSerializer.Deserialize<SavedRun>(plaintext, Json);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static void WriteEncrypted(string path, byte[] plaintext)
    {
        IVaultSecretStore vault = Vault;
        (byte[] keyId, byte[] key) = VaultKeyRing
            .GetOrCreateActiveKeyAsync(vault, HistoryKeyName, CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        byte[] encrypted = VaultCipher.Encrypt(plaintext, key, keyId, HistoryPurpose(path));
        OwnerOnlyJsonFile.WriteAllBytesAsync(path, encrypted, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static string HistoryPurpose(string path)
        => HistoryPurposePrefix + Path.GetFileName(path);

    /// <summary>The file's shape. A shape of its own, never read as anything else.</summary>
    private sealed class SavedRun
    {
        [JsonPropertyName("savedAt")]
        public DateTimeOffset SavedAt { get; init; }

        [JsonPropertyName("audioPath")]
        public string AudioPath { get; init; } = string.Empty;

        [JsonPropertyName("modelAlias")]
        public string ModelAlias { get; init; } = string.Empty;

        [JsonPropertyName("language")]
        public string Language { get; init; } = string.Empty;

        [JsonPropertyName("diarize")]
        public string Diarize { get; init; } = string.Empty;

        [JsonPropertyName("windowSeconds")]
        public int WindowSeconds { get; init; }

        /// <summary>
        /// The VAD model that trimmed silence, or null for a run that saw the whole
        /// file. Older entries have no value.
        /// </summary>
        [JsonPropertyName("vadModel")]
        public string? VadModel { get; init; }

        [JsonPropertyName("result")]
        public TranscriptionResult? Result { get; init; }
    }
}
