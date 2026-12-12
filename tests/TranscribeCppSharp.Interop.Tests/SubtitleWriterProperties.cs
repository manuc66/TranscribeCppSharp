using System.Globalization;
using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.SharedSource;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the subtitle renderer. The same source is compiled into the
/// CLI, the server and the GUI, so these hold for every front end's bytes.
/// </summary>
/// <remarks>
/// Spec decisions (2026-12-12, from docs/exporting.md and the renderer):
/// <list type="bullet">
/// <item>One line per cue: every whitespace run in text and in a speaker name
/// collapses to a single space, and the result is trimmed. A blank cue is
/// dropped, not written empty.</item>
/// <item>Escaping: WebVTT escapes &amp;, &lt; and &gt; in text and names; ASS
/// escapes its {...} override braces; SRT has no markup, so it only gets the
/// single line. SRT never re-times or sorts cues.</item>
/// <item>SRT numbers the cues it keeps, from 1; VTT and ASS do not number.
/// An empty SRT is empty; VTT and ASS always write their header.</item>
/// <item>SRT and VTT carry milliseconds; ASS carries centiseconds, truncated
/// after the millisecond rounding. Negative or NaN times clamp to zero.</item>
/// <item>Speaker labels are opt-in; a missing or blank name falls back to
/// "Speaker N"; the title is optional.</item>
/// </list>
/// </remarks>
public class SubtitleWriterProperties
{
    private static readonly SubtitleFormat[] Formats =
        [SubtitleFormat.Srt, SubtitleFormat.Vtt, SubtitleFormat.Ass];

    [Property(MaxTest = 300)]
    public bool CueText_IsOneNormalizedLine(string? text, int formatSeed)
    {
        text ??= string.Empty;
        SubtitleFormat format = Formats[(formatSeed & 0x7FFFFFFF) % Formats.Length];

        string cue = SubtitleWriter.CueText(text, format);

        Assert.DoesNotContain('\r', cue);
        Assert.DoesNotContain('\n', cue);
        Assert.Equal(cue.Trim(), cue);
        Assert.DoesNotContain("  ", cue, StringComparison.Ordinal);
        Assert.DoesNotContain('\t', cue);
        Assert.Equal(cue.Length == 0, string.IsNullOrWhiteSpace(text));

        foreach (char c in cue)
        {
            Assert.False(char.IsWhiteSpace(c) && c != ' ', $"whitespace {c:x4} survived normalization");
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool Srt_OneCueIsOneBlockOfThreeLines(string? text, string? name, int speaker, bool labels)
    {
        text ??= string.Empty;
        name ??= string.Empty;
        var cue = new SubtitleCue(0, 1000, speaker, text);
        string output = Render(
            SubtitleFormat.Srt,
            [cue],
            labels,
            speakerNames: new Dictionary<int, string> { [speaker] = name });

        string expectedText = SubtitleWriter.CueText(text, SubtitleFormat.Srt);
        if (expectedText.Length == 0)
        {
            Assert.Equal(string.Empty, output);
            return true;
        }

        string block = Assert.Single(SrtBlocks(output));
        string[] lines = block.Split('\n');

        Assert.Equal(3, lines.Length);
        Assert.Equal("1", lines[0]);
        Assert.Equal("00:00:00,000 --> 00:00:01,000", lines[1]);
        string expected = labels ? $"{ExpectedName(name, speaker)}: {expectedText}" : expectedText;
        Assert.Equal(expected, lines[2]);
        Assert.DoesNotContain('\r', lines[2]);

        return true;
    }

    [Property(MaxTest = 200)]
    public bool Vtt_OneCueIsOneTimingAndOneTextLine(string? text, string? name, int speaker, bool labels)
    {
        text ??= string.Empty;
        name ??= string.Empty;
        var cue = new SubtitleCue(0, 1000, speaker, text);
        string output = Render(
            SubtitleFormat.Vtt,
            [cue],
            labels,
            speakerNames: new Dictionary<int, string> { [speaker] = name });

        string expectedText = SubtitleWriter.CueText(text, SubtitleFormat.Vtt);
        if (expectedText.Length == 0)
        {
            Assert.Equal("WEBVTT\n\n", output);
            return true;
        }

        string block = Assert.Single(VttBlocks(output));
        string[] lines = block.Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.Equal("00:00:00.000 --> 00:00:01.000", lines[0]);
        string expected = labels
            ? $"<v {EscapeVtt(ExpectedName(name, speaker))}>{expectedText}</v>"
            : expectedText;
        Assert.Equal(expected, lines[1]);
        Assert.DoesNotContain('\r', lines[1]);

        return true;
    }

    [Property(MaxTest = 200)]
    public bool Ass_OneCueIsOneDialogueLine(string? text, string? name, int speaker, bool labels)
    {
        text ??= string.Empty;
        name ??= string.Empty;
        var cue = new SubtitleCue(0, 1000, speaker, text);
        string output = Render(
            SubtitleFormat.Ass,
            [cue],
            labels,
            speakerNames: new Dictionary<int, string> { [speaker] = name });

        string normalized = SubtitleWriter.CueText(text, SubtitleFormat.Srt);
        string[] dialogues = AssDialogues(output);
        if (normalized.Length == 0)
        {
            Assert.Empty(dialogues);
            return true;
        }

        Assert.Single(dialogues);
        string[] fields = SplitDialogue(dialogues[0]);

        Assert.Equal(9, fields.Length);
        Assert.Equal("0:00:00.00", fields[0]);
        Assert.Equal("0:00:01.00", fields[1]);
        Assert.Equal("Default", fields[2]);
        string expected = EscapeAss(
            (labels ? $"{ExpectedName(name, speaker)}: " : string.Empty) + normalized);
        Assert.Equal(expected, fields[8]);
        Assert.DoesNotContain('\r', dialogues[0]);

        return true;
    }

    [Property(MaxTest = 100)]
    public bool BlankCuesAreSkippedAndSrtNumberingIsContiguous(string?[] texts)
    {
        SubtitleCue[] cues = texts
            .Take(8)
            .Select((text, index) => new SubtitleCue(index * 1000, (index + 1) * 1000, 0, text ?? string.Empty))
            .ToArray();
        int kept = cues.Count(cue => SubtitleWriter.CueText(cue.Text, SubtitleFormat.Srt).Length > 0);

        foreach (SubtitleFormat format in Formats)
        {
            string output = Render(format, cues, labels: false);
            int written = format switch
            {
                SubtitleFormat.Srt => SrtBlocks(output).Length,
                SubtitleFormat.Vtt => VttBlocks(output).Length,
                SubtitleFormat.Ass => AssDialogues(output).Length,
                _ => throw new InvalidOperationException($"unknown subtitle format {format}"),
            };

            Assert.Equal(kept, written);
        }

        string[] blocks = SrtBlocks(Render(SubtitleFormat.Srt, cues, labels: false));
        for (int i = 0; i < blocks.Length; i++)
        {
            Assert.Equal((i + 1).ToString(CultureInfo.InvariantCulture), blocks[i].Split('\n')[0]);
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool Timestamps_UseTheDocumentedPrecision(int wholeMsSeed, int durationSeed, int fractionSeed)
    {
        // Keep the cue inside one hour and the fraction below a millisecond.
        long wholeMs = (wholeMsSeed & 0x7FFFFFFF) % 3_600_000;
        long duration = 1 + ((durationSeed & 0x7FFFFFFF) % 60_000);
        double fraction = ((fractionSeed & 0x7FFFFFFF) % 1000) / 1000.0;
        double start = wholeMs + fraction;
        double end = start + duration;
        long roundedStart = (long)Math.Round(start, MidpointRounding.AwayFromZero);
        long roundedEnd = (long)Math.Round(end, MidpointRounding.AwayFromZero);

        var cue = new SubtitleCue(start, end, 0, "x");

        string[] srtTimes = Assert.Single(SrtBlocks(Render(SubtitleFormat.Srt, [cue], labels: false)))
            .Split('\n')[1]
            .Split(" --> ");
        Assert.Equal(roundedStart, ParseSrtTime(srtTimes[0]));
        Assert.Equal(roundedEnd, ParseSrtTime(srtTimes[1]));

        string[] vttTimes = Assert.Single(VttBlocks(Render(SubtitleFormat.Vtt, [cue], labels: false)))
            .Split('\n')[0]
            .Split(" --> ");
        Assert.Equal(roundedStart, ParseVttTime(vttTimes[0]));
        Assert.Equal(roundedEnd, ParseVttTime(vttTimes[1]));

        string[] assTimes = SplitDialogue(Assert.Single(AssDialogues(Render(SubtitleFormat.Ass, [cue], labels: false))));
        Assert.Equal(roundedStart / 10 * 10, ParseAssTime(assTimes[0]));
        Assert.Equal(roundedEnd / 10 * 10, ParseAssTime(assTimes[1]));

        return true;
    }

    [Theory]
    [InlineData(double.NaN, 1000, "00:00:00,000 --> 00:00:01,000")]
    [InlineData(-1, 1000, "00:00:00,000 --> 00:00:01,000")]
    [InlineData(double.NegativeInfinity, 1000, "00:00:00,000 --> 00:00:01,000")]
    [InlineData(0, double.NaN, "00:00:00,000 --> 00:00:00,000")]
    [InlineData(0, -500, "00:00:00,000 --> 00:00:00,000")]
    public void NegativeOrNaNtimesClampToZero(double start, double end, string timing)
    {
        string text = Render(SubtitleFormat.Srt, [new SubtitleCue(start, end, 0, "x")], labels: false);

        Assert.StartsWith("1\n" + timing + "\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.4, "00:00:00,000")]
    [InlineData(0.5, "00:00:00,001")]
    [InlineData(1.5, "00:00:00,002")]
    [InlineData(999.5, "00:00:01,000")]
    public void FractionalMillisecondsRoundAwayFromZero(double start, string formatted)
    {
        string text = Render(SubtitleFormat.Srt, [new SubtitleCue(start, start + 1000, 0, "x")], labels: false);

        Assert.StartsWith("1\n" + formatted + " --> ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_speaker_name_cannot_forge_an_extra_cue()
    {
        // The name is user-typed. Before Name() normalized it, a line break in
        // the name escaped the cue and let the rest pose as a new one.
        const string Hostile = "Alice\n\n2\n00:00:09,000 --> 00:00:10,000\nBob";
        var names = new Dictionary<int, string> { [1] = Hostile };
        var cue = new SubtitleCue(0, 1000, 1, "hello");

        Assert.Single(SrtBlocks(Render(SubtitleFormat.Srt, [cue], labels: true, speakerNames: names)));
        Assert.Single(VttBlocks(Render(SubtitleFormat.Vtt, [cue], labels: true, speakerNames: names)));

        string[] dialogues = AssDialogues(Render(SubtitleFormat.Ass, [cue], labels: true, speakerNames: names));
        Assert.Single(dialogues);
        Assert.Equal(9, SplitDialogue(dialogues[0]).Length);

        Assert.Equal(3, Assert.Single(SrtBlocks(Render(SubtitleFormat.Srt, [cue], labels: true, speakerNames: names)))
            .Split('\n').Length);
        Assert.Equal(2, Assert.Single(VttBlocks(Render(SubtitleFormat.Vtt, [cue], labels: true, speakerNames: names)))
            .Split('\n').Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t")]
    public void BlankOrMissingNamesFallBackToTheSpeakerNumber(string? name)
    {
        var names = name is null ? null : new Dictionary<int, string> { [7] = name };

        string text = Render(
            SubtitleFormat.Srt,
            [new SubtitleCue(0, 1000, 7, "hello")],
            labels: true,
            speakerNames: names);

        Assert.Contains("Speaker 7: hello", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LabelsOffAddNoSpeakerText()
    {
        foreach (SubtitleFormat format in Formats)
        {
            string output = Render(
                format,
                [new SubtitleCue(0, 1000, 1, "hello")],
                labels: false,
                speakerNames: new Dictionary<int, string> { [1] = "Alice" });

            Assert.DoesNotContain("Alice", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Speaker ", output, StringComparison.Ordinal);
            Assert.DoesNotContain("<v ", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Ass_WritesTheScriptHeader()
    {
        string[] lines = Render(SubtitleFormat.Ass, [], labels: false).Split('\n');

        Assert.Equal("[Script Info]", lines[0]);
        Assert.Equal("Title: TranscribeCppSharp transcript", lines[1]);
        Assert.Equal("ScriptType: v4.00+", lines[2]);
        Assert.Equal("WrapStyle: 0", lines[3]);
        Assert.Equal("ScaledBorderAndShadow: yes", lines[4]);
        Assert.Equal("PlayResX: 1920", lines[5]);
        Assert.Equal("PlayResY: 1080", lines[6]);
        Assert.Equal(string.Empty, lines[7]);
        Assert.Equal("[V4+ Styles]", lines[8]);
        Assert.StartsWith("Format: Name, Fontname, Fontsize,", lines[9], StringComparison.Ordinal);
        Assert.StartsWith("Style: Default,Arial,48,", lines[10], StringComparison.Ordinal);
        Assert.Equal(string.Empty, lines[11]);
        Assert.Equal("[Events]", lines[12]);
        Assert.Equal("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text", lines[13]);
    }

    [Theory]
    [InlineData("a\r\nb")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    public void The_vtt_title_stays_on_one_line(string title)
    {
        string[] lines = Render(SubtitleFormat.Vtt, [], labels: false, title: title).Split('\n');

        Assert.Equal("WEBVTT", lines[0]);
        Assert.Equal("NOTE a b", lines[1]);
    }

    [Theory]
    [InlineData("a\r\nb")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    public void The_ass_title_stays_on_one_line(string title)
    {
        string[] lines = Render(SubtitleFormat.Ass, [], labels: false, title: title).Split('\n');

        Assert.Equal("Title: a b", lines[1]);
    }

    [Fact]
    public void A_blank_vtt_title_writes_no_note()
    {
        Assert.StartsWith("WEBVTT\n\n", Render(SubtitleFormat.Vtt, [], labels: false, title: "   "), StringComparison.Ordinal);
    }

    [Fact]
    public void ANullWriterOrCueListThrows()
    {
        Assert.Throws<ArgumentNullException>(() =>
            SubtitleWriter.Write(null!, SubtitleFormat.Srt, [], speakerLabels: false));
        Assert.Throws<ArgumentNullException>(() =>
            SubtitleWriter.Write(new StringWriter(CultureInfo.InvariantCulture), SubtitleFormat.Srt, null!, speakerLabels: false));
    }

    [Fact]
    public void AnUnknownFormatThrows()
    {
        var unknown = (SubtitleFormat)999;

        Assert.Throws<ArgumentOutOfRangeException>(() => SubtitleWriter.Extension(unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SubtitleWriter.Write(new StringWriter(CultureInfo.InvariantCulture), unknown, [], speakerLabels: false));
    }

    // --- fixtures -----------------------------------------------------------

    private static string Render(
        SubtitleFormat format,
        IEnumerable<SubtitleCue> cues,
        bool labels,
        string? title = null,
        IReadOnlyDictionary<int, string>? speakerNames = null)
    {
        var writer = new StringWriter(CultureInfo.InvariantCulture);
        SubtitleWriter.Write(writer, format, cues, labels, title, speakerNames);
        return writer.ToString();
    }

    /// <summary>What <c>Name</c> must produce once the name has been normalized.</summary>
    private static string ExpectedName(string? name, int speaker)
    {
        string normalized = SubtitleWriter.CueText(name ?? string.Empty, SubtitleFormat.Srt);
        return normalized.Length == 0
            ? $"Speaker {speaker.ToString(CultureInfo.InvariantCulture)}"
            : normalized;
    }

    private static string EscapeVtt(string text)
        => text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static string EscapeAss(string text)
        => text.Replace("{", "\\{", StringComparison.Ordinal)
            .Replace("}", "\\}", StringComparison.Ordinal);

    private static string[] SrtBlocks(string output)
        => output.Length == 0
            ? []
            : output.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

    private static string[] VttBlocks(string output)
    {
        int headerEnd = output.IndexOf("\n\n", StringComparison.Ordinal);
        if (headerEnd < 0)
        {
            return [];
        }

        string rest = output[(headerEnd + 2)..];
        return rest.Length == 0
            ? []
            : rest.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
    }

    private static string[] AssDialogues(string output)
        => output.Split('\n')
            .Where(line => line.StartsWith("Dialogue: ", StringComparison.Ordinal))
            .ToArray();

    private static string[] SplitDialogue(string dialogue)
        => dialogue["Dialogue: 0,".Length..].Split([','], 9);

    private static long ParseSrtTime(string text) => ParseClock(text, ',');

    private static long ParseVttTime(string text) => ParseClock(text, '.');

    private static long ParseClock(string text, char millisecondsSeparator)
    {
        string[] hoursMinutes = text.Split(':');
        string[] secondsMilliseconds = hoursMinutes[2].Split(millisecondsSeparator);

        long hours = long.Parse(hoursMinutes[0], CultureInfo.InvariantCulture);
        long minutes = long.Parse(hoursMinutes[1], CultureInfo.InvariantCulture);
        long seconds = long.Parse(secondsMilliseconds[0], CultureInfo.InvariantCulture);
        long milliseconds = long.Parse(secondsMilliseconds[1], CultureInfo.InvariantCulture);

        return ((hours * 60 + minutes) * 60 + seconds) * 1000 + milliseconds;
    }

    private static long ParseAssTime(string text)
    {
        string[] hoursMinutes = text.Split(':');
        string[] secondsCentiseconds = hoursMinutes[2].Split('.');

        long hours = long.Parse(hoursMinutes[0], CultureInfo.InvariantCulture);
        long minutes = long.Parse(hoursMinutes[1], CultureInfo.InvariantCulture);
        long seconds = long.Parse(secondsCentiseconds[0], CultureInfo.InvariantCulture);
        long centiseconds = long.Parse(secondsCentiseconds[1], CultureInfo.InvariantCulture);

        return ((hours * 60 + minutes) * 60 + seconds) * 1000 + centiseconds * 10;
    }
}
