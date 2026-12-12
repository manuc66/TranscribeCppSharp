using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Cli;
using TranscribeCppSharp.SharedSource;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the streamed export shapes (plain, WebVTT, JSON). The examples
/// in <see cref="TranscriptWriterTests"/> pin the exact bytes; these hold for
/// arbitrary text and speaker ids.
/// </summary>
/// <remarks>
/// Spec (docs/exporting.md): one line per plain segment, one cue per WebVTT
/// segment with the text escaped, and JSON that always parses and carries every
/// segment with times in seconds rounded to three decimals. The writers emit
/// "\n" on every platform, independent of the TextWriter.
/// </remarks>
public class TranscriptWriterProperties
{
    private static readonly Regex VttTiming = new(@"^\d{2,}:\d{2}:\d{2}\.\d{3} --> ", RegexOptions.None);
    private static readonly DateTime Generated = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);

    [Property(MaxTest = 100)]
    public bool Plain_WritesOneNormalizedLinePerSegment(string?[] texts)
    {
        TranscriptLine[] lines = Lines(texts);
        string output = Render(TranscriptFormat.Plain, lines);

        Assert.DoesNotContain("\r", output);

        string[] segmentLines = output.Split('\n')
            .Where(line => line.StartsWith('[') && line.Contains("] Speaker ", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(lines.Length, segmentLines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            string expected = $"[{Fmt.Ts(lines[i].StartMs)} -> {Fmt.Ts(lines[i].EndMs)}] "
                + $"Speaker {lines[i].Speaker}: {Fmt.Normalize(lines[i].Text)}";
            Assert.Equal(expected, segmentLines[i]);
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool Vtt_WritesOneEscapedCuePerSegment(string?[] texts)
    {
        TranscriptLine[] lines = Lines(texts);
        string output = Render(TranscriptFormat.Vtt, lines);

        Assert.DoesNotContain("\r", output);
        Assert.Equal(lines.Length, output.Split('\n').Count(VttTiming.IsMatch));
        Assert.Single(output.Split('\n'), line => line.StartsWith("NOTE source:", StringComparison.Ordinal));
        Assert.Single(output.Split('\n'), line => line.StartsWith("NOTE done ", StringComparison.Ordinal));

        string[] cues = output.Split('\n')
            .Where(line => line.StartsWith("<v Speaker ", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(lines.Length, cues.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            string text = SubtitleWriter.CueText(lines[i].Text, SubtitleFormat.Vtt);
            Assert.Equal($"<v Speaker {lines[i].Speaker}>{text}</v>", cues[i]);
        }

        return true;
    }

    [Property(MaxTest = 80)]
    public bool Json_IsValidAndCarriesEverySegment(string?[] texts, int[] speakers)
    {
        TranscriptLine[] lines = Lines(texts, speakers);
        string output = Render(TranscriptFormat.Json, lines);

        Assert.DoesNotContain("\r", output);

        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;

        Assert.Equal("en", root.GetProperty("language").GetString());
        Assert.Equal(
            string.Join(' ', lines.Select(line => line.Text)),
            root.GetProperty("text").GetString());
        Assert.Equal(lines.Length, root.GetProperty("segments").GetArrayLength());

        JsonElement[] segments = root.GetProperty("segments").EnumerateArray().ToArray();
        for (int i = 0; i < lines.Length; i++)
        {
            Assert.Equal(Math.Round(lines[i].StartMs / 1000.0, 3), segments[i].GetProperty("start").GetDouble(), 3);
            Assert.Equal(Math.Round(lines[i].EndMs / 1000.0, 3), segments[i].GetProperty("end").GetDouble(), 3);
            Assert.Equal(lines[i].Speaker, segments[i].GetProperty("speaker").GetInt32());
            Assert.Equal(lines[i].Text, segments[i].GetProperty("text").GetString());
        }

        return true;
    }

    [Fact]
    public void Json_WithNoSegments_IsStillAValidDocument()
    {
        string output = Render(TranscriptFormat.Json, []);

        using JsonDocument document = JsonDocument.Parse(output);
        Assert.Equal(0, document.RootElement.GetProperty("segments").GetArrayLength());
        Assert.Equal(string.Empty, document.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public void A_hostile_header_stays_on_one_line()
    {
        var info = new TranscriptInfo(
            "/audio/a\nfile.wav",
            TimeSpan.FromSeconds(11),
            "model\nlabel",
            "en\nlang",
            DiarizeMode.DiarizeModeOn,
            300,
            Generated);

        string vtt = Render(TranscriptFormat.Vtt, [], info);
        string[] noteSource = vtt.Split('\n').Where(line => line.StartsWith("NOTE source:", StringComparison.Ordinal)).ToArray();
        string[] noteAudio = vtt.Split('\n').Where(line => line.StartsWith("NOTE audio ", StringComparison.Ordinal)).ToArray();

        Assert.Single(noteSource);
        Assert.Single(noteAudio);
        Assert.DoesNotContain("\r", vtt);
    }

    [Fact]
    public void Srt_and_ass_footers_use_the_subtitle_renderer()
    {
        TranscriptLine[] lines = [new TranscriptLine(0, 1000, 2, "hello")];

        foreach (TranscriptFormat format in new[] { TranscriptFormat.Srt, TranscriptFormat.Ass })
        {
            string actual = Render(format, lines);

            var expectedWriter = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\r\n" };
            SubtitleWriter.Write(
                expectedWriter,
                format == TranscriptFormat.Srt ? SubtitleFormat.Srt : SubtitleFormat.Ass,
                lines.Select(line => new SubtitleCue(line.StartMs, line.EndMs, line.Speaker, line.Text)).ToArray(),
                speakerLabels: true,
                title: "jfk.wav — whisper/whisper-tiny");

            Assert.Equal(expectedWriter.ToString(), actual);
            Assert.Contains("Speaker 2: hello", actual, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Srt_and_ass_footers_omit_labels_when_diarization_is_off()
    {
        var info = new TranscriptInfo(
            "/audio/jfk.wav",
            TimeSpan.FromSeconds(11),
            "whisper/whisper-tiny",
            "en",
            DiarizeMode.DiarizeModeOff,
            300,
            Generated);
        TranscriptLine[] lines = [new TranscriptLine(0, 1000, 2, "hello")];

        string actual = Render(TranscriptFormat.Srt, lines, info);

        Assert.DoesNotContain("Speaker 2:", actual, StringComparison.Ordinal);
        Assert.Contains("hello", actual, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_header_and_footer_keep_their_blank_lines()
    {
        string output = Render(TranscriptFormat.Plain, []);

        Assert.Equal(
            "# TranscribeCppSharp diarization transcript\n"
            + "# source   : /audio/jfk.wav\n"
            + "# audio    : 00:00:11\n"
            + "# model    : whisper/whisper-tiny\n"
            + "# lang     : en   diarize: on   window: 300s\n"
            + "# generated: 2026-01-01 09:00:00\n"
            + "\n"
            + "\n"
            + "# done: 2026-01-01 09:00:00\n",
            output);
    }

    // --- fixtures -----------------------------------------------------------

    private static TranscriptLine[] Lines(string?[] texts, int[]? speakers = null)
    {
        int count = speakers is null ? texts.Length : Math.Min(texts.Length, speakers.Length);
        var lines = new TranscriptLine[count];

        for (int i = 0; i < count; i++)
        {
            lines[i] = new TranscriptLine(
                i * 1000,
                (i * 1000) + 900,
                speakers is null ? i % 4 : speakers[i],
                texts[i] ?? string.Empty);
        }

        return lines;
    }

    private static string Render(TranscriptFormat format, TranscriptLine[] lines, TranscriptInfo? info = null)
    {
        TranscriptInfo run = info ?? new TranscriptInfo(
            "/audio/jfk.wav",
            TimeSpan.FromSeconds(11),
            "whisper/whisper-tiny",
            "en",
            DiarizeMode.DiarizeModeOn,
            300,
            Generated);

        var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\r\n" };
        TranscriptWriter.WriteHeader(writer, format, run);
        foreach (TranscriptLine line in lines)
        {
            TranscriptWriter.WriteSegment(writer, format, line);
        }

        TranscriptWriter.WriteFooter(writer, format, run, lines);
        return writer.ToString();
    }
}
