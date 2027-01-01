using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TranscribeCppSharp.Dictation;

/// <summary>
/// Local dictation history: one versioned JSON document per dictation, owner-only
/// on Unix (directory 0700, file 0600), written atomically through a temporary
/// file. Files are plaintext JSON, not encrypted with the OS vault; full-disk
/// encryption or OS account separation is the protection boundary.
/// </summary>
public sealed class DictationHistoryStore
{
    /// <summary>Largest accepted history document, in bytes.</summary>
    public const long MaxDocumentBytes = 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object gate = new();

    /// <summary>Creates a store rooted at <paramref name="directoryPath"/>.</summary>
    /// <param name="directoryPath">The history directory.</param>
    public DictationHistoryStore(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        DirectoryPath = Path.GetFullPath(directoryPath);
    }

    /// <summary>The absolute history directory.</summary>
    public string DirectoryPath { get; }

    /// <summary>Saves one dictation and returns it with <see cref="DictationHistoryEntry.FilePath"/> set.</summary>
    /// <param name="entry">The entry to save.</param>
    /// <returns>The saved entry.</returns>
    /// <exception cref="InvalidDataException">The serialized document exceeds <see cref="MaxDocumentBytes"/>.</exception>
    public DictationHistoryEntry Save(DictationHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.RawText, nameof(entry));
        ArgumentNullException.ThrowIfNull(entry.DeliveredText, nameof(entry));

        byte[] bytes = SerializeDocument(entry);
        if (bytes.Length > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"The history entry would be {bytes.Length} bytes, above the {MaxDocumentBytes} byte limit.");
        }

        lock (gate)
        {
            EnsureDirectory();
            string path = WriteNew(bytes, entry.SavedAt);
            return entry with { FilePath = path };
        }
    }

    /// <summary>Every readable entry, newest first.</summary>
    /// <returns>The readable entries.</returns>
    public IReadOnlyList<DictationHistoryEntry> List() => ListDetailed().Entries;

    /// <summary>Every readable entry plus how many files could not be parsed.</summary>
    /// <returns>The listing.</returns>
    public DictationHistoryListing ListDetailed()
    {
        lock (gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return new DictationHistoryListing([], 0);
            }

            var entries = new List<DictationHistoryEntry>();
            int unreadable = 0;
            try
            {
                foreach (string path in EnumerateDocuments())
                {
                    DictationHistoryEntry? entry = Read(path);
                    if (entry is null)
                    {
                        unreadable++;
                    }
                    else
                    {
                        entries.Add(entry);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the entries read so far; an unreadable folder is not a crash.
                Trace.TraceWarning($"dictation history listing failed: {ex.Message}");
            }

            return new DictationHistoryListing(
                entries
                    .OrderByDescending(e => e.SavedAt)
                    .ThenByDescending(e => e.FilePath, StringComparer.Ordinal)
                    .ToList(),
                unreadable);
        }
    }

    /// <summary>Finds one entry by id (its file name without extension).</summary>
    /// <param name="id">The entry id; never used as a path.</param>
    /// <returns>The entry, or null when no readable entry has that id.</returns>
    public DictationHistoryEntry? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return null;
            }

            try
            {
                foreach (string path in EnumerateDocuments())
                {
                    if (string.Equals(Path.GetFileNameWithoutExtension(path), id, StringComparison.Ordinal))
                    {
                        return Read(path);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"dictation history lookup failed: {ex.Message}");
                return null;
            }

            return null;
        }
    }

    /// <summary>Deletes one entry by id.</summary>
    /// <param name="id">The entry id; never used as a path.</param>
    /// <returns>True when the entry file was deleted; false when no entry has that id.</returns>
    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        lock (gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return false;
            }

            foreach (string path in EnumerateDocuments())
            {
                if (!string.Equals(Path.GetFileNameWithoutExtension(path), id, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    File.Delete(path);
                    return true;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    Trace.TraceWarning($"dictation history delete raced for '{id}': {ex.Message}");
                    return false;
                }
            }

            return false;
        }
    }

    private string[] EnumerateDocuments()
    {
        string[] files = Directory.GetFiles(DirectoryPath, "*.json");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    private void EnsureDirectory()
    {
        if (Directory.Exists(DirectoryPath))
        {
            return;
        }

        Directory.CreateDirectory(DirectoryPath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                DirectoryPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string WriteNew(byte[] bytes, DateTimeOffset savedAt)
    {
        string baseName = savedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        for (int suffix = 0; suffix < 10_000; suffix++)
        {
            string fileName = suffix == 0 ? baseName + ".json" : $"{baseName}-{suffix}.json";
            string path = Path.Combine(DirectoryPath, fileName);
            string temp = Path.Combine(DirectoryPath, $".{fileName}.{Guid.NewGuid():N}.tmp");
            try
            {
                WritePrivateFile(temp, bytes);
                try
                {
                    File.Move(temp, path, overwrite: false);
                    return path;
                }
                catch (IOException) when (File.Exists(path))
                {
                    TryDelete(temp);
                }
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                Trace.TraceWarning($"dictation history write failed: {ex}");
                throw;
            }
        }

        throw new IOException("Could not allocate a unique history file name.");
    }

    private static void WritePrivateFile(string path, byte[] bytes)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort on the temporary file.
            Trace.TraceWarning($"dictation history temp cleanup failed for '{path}': {ex.Message}");
        }
    }

    private static byte[] SerializeDocument(DictationHistoryEntry entry)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("savedAt", entry.SavedAt.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("rawText", entry.RawText);
            writer.WriteString("deliveredText", entry.DeliveredText);
            WriteOptionalString(writer, "model", entry.Model);
            WriteOptionalString(writer, "appId", entry.AppId);
            if (entry.DurationMs is { } duration)
            {
                writer.WriteNumber("durationMs", duration);
            }
            else
            {
                writer.WriteNull("durationMs");
            }

            WriteOptionalString(writer, "delivery", entry.Delivery);
            WriteOptionalString(writer, "error", entry.Error);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteOptionalString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static DictationHistoryEntry? Read(string path)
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

            string json = Utf8.GetString(File.ReadAllBytes(path));
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("version", out JsonElement versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out int version)
                || version != 1)
            {
                return null;
            }

            if (!TryRequiredString(root, "savedAt", out string? savedText)
                || !DateTimeOffset.TryParse(
                    savedText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out DateTimeOffset savedAt))
            {
                return null;
            }

            if (!TryRequiredString(root, "rawText", out string? rawText)
                || !TryRequiredString(root, "deliveredText", out string? deliveredText)
                || !TryOptionalString(root, "model", out string? model)
                || !TryOptionalString(root, "appId", out string? appId)
                || !TryOptionalDuration(root, "durationMs", out long? durationMs)
                || !TryOptionalString(root, "delivery", out string? delivery)
                || !TryOptionalString(root, "error", out string? error))
            {
                return null;
            }

            return new DictationHistoryEntry
            {
                SavedAt = savedAt,
                RawText = rawText!,
                DeliveredText = deliveredText!,
                Model = model,
                AppId = appId,
                DurationMs = durationMs,
                Delivery = delivery,
                Error = error,
                FilePath = path,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                      or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning($"dictation history entry '{path}' could not be read: {ex.Message}");
            return null;
        }
    }

    private static bool TryRequiredString(JsonElement root, string name, out string? value)
    {
        if (root.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryOptionalString(JsonElement root, string name, out string? value)
    {
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            value = null;
            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryOptionalDuration(JsonElement root, string name, out long? value)
    {
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            value = null;
            return true;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long duration) && duration >= 0)
        {
            value = duration;
            return true;
        }

        value = null;
        return false;
    }
}
