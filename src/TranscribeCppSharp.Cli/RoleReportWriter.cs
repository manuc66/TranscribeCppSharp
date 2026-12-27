// Plain and JSON reports for the non-ASR roles (diarize, langid, vad). The ASR
// path keeps its own writer (TranscriptWriter): its formats are consumed by
// WebVTT players and whisper-style JSON readers, which these reports are not.
//
// --format vtt is refused for these roles before this runs (TranscribeCommand),
// so only plain and json reach here.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using JsonSubTypes.Text.Json;
using JsonSubTypes.Text.Json.Aot.Generated;

namespace TranscribeCppSharp.Cli;

internal static class RoleReportWriter
{
    // One instance for the whole process: building JsonSerializerOptions reflects
    // over the serialized graph, which is why CA1869 flags a new one per call.
    // System.Text.Json freezes the instance on first use and documents it as safe
    // to use concurrently, so a single static field serves every report.
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        TypeInfoResolver = RoleReportJsonContext.Default,
        Converters = { JsonSubTypesAotConverters.RoleReport },
    };

    private static double Seconds(TimeSpan t) => Math.Round(t.TotalSeconds, 3);

    internal static void WriteDiarize(
        TextWriter w, TranscriptFormat format, string audioPath, string modelLabel,
        TimeSpan duration, IReadOnlyList<SpeakerSegmentResult> segments, DateTime generated)
    {
        if (format == TranscriptFormat.Json)
        {
            WriteJson(w, new DiarizeReport(
                audioPath,
                modelLabel,
                Seconds(duration),
                segments
                    .Select(s => new DiarizeSegmentReport(Seconds(s.Start), Seconds(s.End), s.SpeakerId))
                    .ToList()));
            return;
        }

        Header(w, "diarization", audioPath, modelLabel, duration, generated);
        foreach (var s in segments)
        {
            Line(w, $"[{Fmt.Ts(s.Start.TotalMilliseconds)} -> {Fmt.Ts(s.End.TotalMilliseconds)}] Speaker {s.SpeakerId}");
        }

        Footer(w, generated);
    }

    internal static void WriteLangId(
        TextWriter w, TranscriptFormat format, string audioPath, string modelLabel,
        TimeSpan duration, LangIdSession.LangIdResult result, DateTime generated)
    {
        if (format == TranscriptFormat.Json)
        {
            WriteJson(w, new LangIdReport(
                audioPath,
                modelLabel,
                Seconds(duration),
                result.AllowedMass,
                result.Candidates
                    .Select(c => new LangIdCandidateReport(c.Code, c.Name, c.Probability))
                    .ToList()));
            return;
        }

        Header(w, "language identification", audioPath, modelLabel, duration, generated);
        foreach (var c in result.Candidates)
        {
            Line(w, string.Create(CultureInfo.InvariantCulture, $"{c.Code,-8} {c.Probability:0.000}  {c.Name}"));
        }

        Line(w);
        Line(w, string.Create(CultureInfo.InvariantCulture, $"# allowed mass: {result.AllowedMass:0.000}"));
        Footer(w, generated);
    }

    /// <summary>What one VAD run produced, for either output format.</summary>
    internal sealed record VadRun(
        string AudioPath,
        string ModelLabel,
        TimeSpan Duration,
        IReadOnlyList<VadSession.VadSegmentResult> Segments,
        int FrameCount,
        int SampleRate);

    internal static void WriteVad(TextWriter w, TranscriptFormat format, VadRun run, DateTime generated)
    {
        static double Ms(long samples, int rate) => Math.Round(samples * 1000.0 / rate, 1);

        if (format == TranscriptFormat.Json)
        {
            WriteJson(w, new VadReport(
                run.AudioPath,
                run.ModelLabel,
                Seconds(run.Duration),
                run.SampleRate,
                run.FrameCount,
                run.Segments
                    .Select(s => new VadSegmentReport(
                        s.StartSample,
                        s.EndSample,
                        Math.Round(s.StartSample * 1000.0 / run.SampleRate, 3),
                        Math.Round(s.EndSample * 1000.0 / run.SampleRate, 3)))
                    .ToList()));
            return;
        }

        Header(w, "speech activity", run.AudioPath, run.ModelLabel, run.Duration, generated);
        Line(w, $"# frames: {run.FrameCount}");
        foreach (var s in run.Segments)
        {
            Line(w, $"[{Fmt.Ts(Ms(s.StartSample, run.SampleRate))} -> {Fmt.Ts(Ms(s.EndSample, run.SampleRate))}] speech");
        }

        Footer(w, generated);
    }

    private static void Header(TextWriter w, string kind, string audioPath, string modelLabel, TimeSpan duration, DateTime generated)
    {
        Line(w, $"# TranscribeCppSharp {kind} report");
        // Collapsed to one line: a path or a model label with a line break in it
        // would otherwise write the rest as a report header of its own.
        Line(w, $"# source   : {Fmt.Normalize(audioPath)}");
        Line(w, $"# model    : {Fmt.Normalize(modelLabel)}");
        Line(w, $"# audio    : {duration:c}");
        Line(w, $"# generated: {generated:yyyy-MM-dd HH:mm:ss}");
        Line(w);
    }

    private static void Footer(TextWriter w, DateTime generated)
    {
        Line(w);
        Line(w, $"# done: {generated:yyyy-MM-dd HH:mm:ss}");
    }

    private static void WriteJson(TextWriter w, RoleReport document)
        => Line(w, JsonSerializer.Serialize(document, JsonOptions));

    // LF-terminated regardless of the writer's convention, like TranscriptWriter:
    // the same audio has to produce the same bytes on every platform.
    private static void Line(TextWriter w, string line)
    {
        w.Write(line);
        w.Write('\n');
    }

    private static void Line(TextWriter w) => Line(w, string.Empty);
}

/// <summary>One JSON role report, discriminated by its <c>role</c> field.</summary>
[JsonSubTypesAotConverter("role")]
[KnownSubType(typeof(DiarizeReport), "diarize")]
[KnownSubType(typeof(LangIdReport), "langid")]
[KnownSubType(typeof(VadReport), "vad")]
internal abstract record RoleReport;

/// <summary><c>role=diarize</c>: speaker turns with no text.</summary>
internal sealed record DiarizeReport(
    string Source,
    string Model,
    double Audio,
    IReadOnlyList<DiarizeSegmentReport> Segments) : RoleReport;

/// <summary>One diarization segment in a <see cref="DiarizeReport"/>.</summary>
internal sealed record DiarizeSegmentReport(double Start, double End, int Speaker);

/// <summary><c>role=langid</c>: ranked languages for the clip.</summary>
internal sealed record LangIdReport(
    string Source,
    string Model,
    double Audio,
    float AllowedMass,
    IReadOnlyList<LangIdCandidateReport> Candidates) : RoleReport;

/// <summary>One ranked language in a <see cref="LangIdReport"/>.</summary>
internal sealed record LangIdCandidateReport(string Code, string Name, float Probability);

/// <summary><c>role=vad</c>: speech intervals in samples and milliseconds.</summary>
internal sealed record VadReport(
    string Source,
    string Model,
    double Audio,
    int SampleRate,
    int Frames,
    IReadOnlyList<VadSegmentReport> Segments) : RoleReport;

/// <summary>One speech interval in a <see cref="VadReport"/>.</summary>
internal sealed record VadSegmentReport(
    long StartSample,
    long EndSample,
    double Start,
    double End);

/// <summary>
/// Source-generated metadata for the role reports. Paired with the compiled
/// discriminator converter, it keeps the whole JSON path free of reflection.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(RoleReport))]
[JsonSerializable(typeof(DiarizeReport))]
[JsonSerializable(typeof(DiarizeSegmentReport))]
[JsonSerializable(typeof(LangIdReport))]
[JsonSerializable(typeof(LangIdCandidateReport))]
[JsonSerializable(typeof(VadReport))]
[JsonSerializable(typeof(VadSegmentReport))]
internal partial class RoleReportJsonContext : JsonSerializerContext;
