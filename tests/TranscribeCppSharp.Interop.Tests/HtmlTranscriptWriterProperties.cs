using System.Globalization;
using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.SharedSource;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the standalone HTML renderer. The examples in
/// <see cref="TranscriptWriterTests"/> and the injection checks in
/// <see cref="InputRobustnessTests"/> cover the known cases; these hold for
/// arbitrary text, speakers, gaps and language tags.
/// </summary>
/// <remarks>
/// Spec (docs/exporting.md): one numbered table row per segment, a line number
/// that counts segments (pause rows are unnumbered), text and names encoded for
/// HTML, timestamps at the start / speaker change / interval, pause markers
/// capped at ten dots, and a lang attribute only for a real language tag.
/// </remarks>
public class HtmlTranscriptWriterProperties
{
    [Property(MaxTest = 80)]
    public bool OneNumberedRowPerSegment(string?[] texts, int[] speakers)
    {
        int count = Math.Min(texts.Length, speakers.Length);
        HtmlTranscriptSegment[] segments = Enumerable.Range(0, count)
            .Select(i => new HtmlTranscriptSegment(i * 1000, (i * 1000) + 900, speakers[i], texts[i] ?? string.Empty))
            .ToArray();

        string html = Write(segments);

        string[] rows = NumberedRows(html);
        Assert.Equal(count, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            Assert.StartsWith($"<tr><td class=\"ln\">{i + 1}</td>", rows[i], StringComparison.Ordinal);
        }

        if (count == 0)
        {
            Assert.Contains("class=\"empty\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("<table class=\"transcript\">", html, StringComparison.Ordinal);
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool HostileTextIsEncodedAndCannotForgeARow(string? text)
    {
        text ??= string.Empty;
        string html = Write([new HtmlTranscriptSegment(0, 1000, 0, text)]);

        Assert.Single(NumberedRows(html));
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        if (text.Contains('<'))
        {
            Assert.Contains("&lt;", html, StringComparison.Ordinal);
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool PauseRows_FollowTheThreshold(int gapSeed, int thresholdSeed)
    {
        double gapMs = (gapSeed & 0x7FFFFFFF) % 20_000;
        int thresholdMs = (thresholdSeed & 0x7FFFFFFF) % 5000;
        HtmlTranscriptSegment[] segments =
        [
            new(0, 1000, 0, "a"),
            new(1000 + gapMs, 2000 + gapMs, 0, "b"),
        ];

        string html = Write(segments, timestampIntervalMs: 0, pauseThresholdMs: thresholdMs);

        bool expected = thresholdMs > 0 && gapMs >= thresholdMs;
        Assert.Equal(expected ? 1 : 0, PauseRows(html).Length);

        if (expected)
        {
            int dots = Math.Clamp((int)Math.Floor(gapMs / 1000.0), 1, HtmlTranscriptWriter.MaxPauseDots);
            Assert.Contains($"[{new string('.', dots)}]", html, StringComparison.Ordinal);
        }

        return true;
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("fr-CA", true)]
    [InlineData("e2e", true)]
    [InlineData("auto", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("en<script>", false)]
    [InlineData("en_g", false)]
    [InlineData("-en", false)]
    [InlineData("en-", false)]
    public void The_lang_attribute_is_only_written_for_a_language_tag(string? language, bool expected)
    {
        string html = Write([], Info(language));

        if (expected)
        {
            Assert.Contains($"<html lang=\"{language}\">", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("<html>", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Hostile_source_and_model_are_encoded()
    {
        string html = Write(
            [new HtmlTranscriptSegment(0, 1000, 0, "hello")],
            Info(language: "en", source: "/audio/a<script>.wav", model: "model<img>"));

        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script", html, StringComparison.Ordinal);
    }

    [Property(MaxTest = 80)]
    public bool Timestamps_FollowTheFirstSpeakerAndIntervalRules(int[] speakers, int[] startSeeds, int intervalSeed)
    {
        int count = Math.Min(speakers.Length, startSeeds.Length);
        if (count == 0)
        {
            return true;
        }

        int intervalMs = (intervalSeed & 0x7FFFFFFF) % 5000;
        var segments = new HtmlTranscriptSegment[count];
        long start = 0;
        for (int i = 0; i < count; i++)
        {
            start += 100 + ((startSeeds[i] & 0x7F) % 1000);
            segments[i] = new HtmlTranscriptSegment(start, start + 50, speakers[i], "x");
        }

        string html = Write(segments, timestampIntervalMs: intervalMs);
        string[] rows = NumberedRows(html);
        Assert.Equal(count, rows.Length);

        double lastStampMs = double.NegativeInfinity;
        int lastSpeaker = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            bool expected = i == 0
                || segments[i].Speaker != lastSpeaker
                || (intervalMs > 0 && segments[i].StartMs - lastStampMs >= intervalMs);
            if (expected)
            {
                lastStampMs = segments[i].StartMs;
            }

            lastSpeaker = segments[i].Speaker;
            Assert.Equal(expected, rows[i].Contains("<span class=\"ts\">", StringComparison.Ordinal));
        }

        return true;
    }

    [Fact]
    public void Duration_at_exactly_one_hour_uses_the_hour_form()
    {
        Assert.Contains(
            "audio: 1:00:00",
            Write([], Info(duration: TimeSpan.FromHours(1))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_document_has_the_expected_shell()
    {
        string html = Write([new HtmlTranscriptSegment(0, 1000, 0, "hello")]);

        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n", html, StringComparison.Ordinal);
        Assert.Contains("<meta charset=\"utf-8\">", html, StringComparison.Ordinal);
        Assert.Contains("</style>\n</head>\n<body>", html, StringComparison.Ordinal);
        Assert.Contains("<table class=\"transcript\">", html, StringComparison.Ordinal);
        Assert.EndsWith("</table>\n</body>\n</html>\n", html, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_transcript_has_the_empty_paragraph_and_no_table()
    {
        string html = Write([]);

        Assert.Contains("<p class=\"empty\">No transcript segments were produced.</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Duration_unknown_and_hour_formats_are_documented()
    {
        var unknown = new HtmlTranscriptInfo(
            "/audio/a.wav",
            null,
            "whisper/whisper-tiny",
            "en",
            "on",
            300,
            new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Unspecified));

        Assert.Contains("audio: unknown", Write([], unknown), StringComparison.Ordinal);
        Assert.Contains("audio: 00:11", Write([], Info(duration: TimeSpan.FromSeconds(11))), StringComparison.Ordinal);
        Assert.Contains(
            "audio: 1:02:03",
            Write([], Info(duration: new TimeSpan(1, 2, 3))),
            StringComparison.Ordinal);
    }

    // --- fixtures -----------------------------------------------------------

    private static string Write(
        IReadOnlyList<HtmlTranscriptSegment> segments,
        HtmlTranscriptInfo? info = null,
        int timestampIntervalMs = HtmlTranscriptWriter.TimestampIntervalMs,
        int pauseThresholdMs = 0,
        IReadOnlyDictionary<int, string>? speakerNames = null)
    {
        var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\r\n" };
        HtmlTranscriptWriter.Write(
            writer,
            info ?? Info(),
            segments,
            timestampIntervalMs,
            pauseThresholdMs,
            speakerNames);
        return writer.ToString();
    }

    private static HtmlTranscriptInfo Info(
        string? language = "en",
        string source = "/audio/a.wav",
        string model = "whisper/whisper-tiny",
        TimeSpan? duration = null)
        => new(
            source,
            duration ?? TimeSpan.FromSeconds(11),
            model,
            language,
            "on",
            300,
            new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Unspecified));

    private static string[] NumberedRows(string html)
        => html.Split('\n')
            .Where(line => line.StartsWith("<tr><td class=\"ln\">", StringComparison.Ordinal))
            .ToArray();

    private static string[] PauseRows(string html)
        => html.Split('\n')
            .Where(line => line.StartsWith("<tr class=\"pause\">", StringComparison.Ordinal))
            .ToArray();
}
