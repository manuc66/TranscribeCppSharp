using System.Text.Json;
using FsCheck.Xunit;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the JSON contract used by `transcribe history --json`.</summary>
public class DictationHistoryJsonTests
{
    private static readonly DateTimeOffset Stamp = new(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static DictationHistoryEntry Entry(string raw = "raw", string delivered = "delivered")
        => new()
        {
            SavedAt = Stamp,
            RawText = raw,
            DeliveredText = delivered,
            Model = "model.gguf",
            AppId = "code",
            DurationMs = 1500,
            Delivery = "pasted",
            Error = null,
            FilePath = "/history/20270102-030405-000.json",
        };

    [Fact]
    public void SerializeEntryPrintsTheDocumentedFields()
    {
        using JsonDocument doc = JsonDocument.Parse(DictationHistoryJson.SerializeEntry(Entry()));

        JsonElement root = doc.RootElement;
        Assert.Equal("20270102-030405-000", root.GetProperty("id").GetString());
        Assert.Equal("2027-01-02T03:04:05.0000000+00:00", root.GetProperty("savedAt").GetString());
        Assert.Equal("raw", root.GetProperty("rawText").GetString());
        Assert.Equal("delivered", root.GetProperty("deliveredText").GetString());
        Assert.Equal("model.gguf", root.GetProperty("model").GetString());
        Assert.Equal("code", root.GetProperty("appId").GetString());
        Assert.Equal(1500, root.GetProperty("durationMs").GetInt64());
        Assert.Equal("pasted", root.GetProperty("delivery").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);
    }

    [Fact]
    public void SerializeListPrintsAnArrayInOrder()
    {
        using JsonDocument doc = JsonDocument.Parse(
            DictationHistoryJson.SerializeList([Entry("first", "first"), Entry("second", "second")]));

        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("first", doc.RootElement[0].GetProperty("rawText").GetString());
        Assert.Equal("second", doc.RootElement[1].GetProperty("rawText").GetString());
    }
}

/// <summary>Properties of the JSON contract: arbitrary strings survive intact.</summary>
public class DictationHistoryJsonProperties
{
    [Property(MaxTest = 200)]
    public bool EntryJsonRoundTripsArbitraryText(string? raw, string? delivered, string? model, string? appId, string? error)
    {
        var entry = new DictationHistoryEntry
        {
            SavedAt = new DateTimeOffset(2027, 3, 4, 5, 6, 7, TimeSpan.Zero),
            RawText = raw ?? string.Empty,
            DeliveredText = delivered ?? string.Empty,
            Model = model,
            AppId = appId,
            Error = error,
            FilePath = "/history/id123.json",
        };

        using JsonDocument doc = JsonDocument.Parse(DictationHistoryJson.SerializeEntry(entry));
        JsonElement root = doc.RootElement;

        Assert.Equal("id123", root.GetProperty("id").GetString());
        Assert.Equal(entry.RawText, root.GetProperty("rawText").GetString());
        Assert.Equal(entry.DeliveredText, root.GetProperty("deliveredText").GetString());
        Assert.Equal(entry.Model, root.GetProperty("model").GetString());
        Assert.Equal(entry.AppId, root.GetProperty("appId").GetString());
        Assert.Equal(entry.Error, root.GetProperty("error").GetString());
        return true;
    }
}
