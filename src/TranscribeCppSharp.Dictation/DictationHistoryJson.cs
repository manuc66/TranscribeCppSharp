using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TranscribeCppSharp.Dictation;

/// <summary>
/// JSON contract for <c>transcribe history --json</c>: an entry object with
/// <c>id</c>, <c>savedAt</c> (ISO 8601), <c>rawText</c>, <c>deliveredText</c>,
/// <c>model</c>, <c>appId</c>, <c>durationMs</c>, <c>delivery</c> and
/// <c>error</c> (including explicit nulls).
/// </summary>
public static class DictationHistoryJson
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Serializes one entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>Indented JSON.</returns>
    public static string SerializeEntry(DictationHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteEntry(writer, entry);
        }

        return Utf8.GetString(stream.ToArray());
    }

    /// <summary>Serializes a list of entries as a JSON array.</summary>
    /// <param name="entries">The entries, in the order to print.</param>
    /// <returns>Indented JSON.</returns>
    public static string SerializeList(IReadOnlyList<DictationHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            foreach (DictationHistoryEntry entry in entries)
            {
                WriteEntry(writer, entry);
            }

            writer.WriteEndArray();
        }

        return Utf8.GetString(stream.ToArray());
    }

    private static void WriteEntry(Utf8JsonWriter writer, DictationHistoryEntry entry)
    {
        writer.WriteStartObject();
        WriteOptionalString(writer, "id", entry.Id);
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
}
