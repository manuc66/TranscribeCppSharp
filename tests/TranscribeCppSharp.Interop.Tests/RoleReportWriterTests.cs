using System.Text.Json;
using TranscribeCppSharp.Cli;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// The role reports share one JSON shape discriminated by <c>role</c>. These
/// tests pin the wire fields and prove the document reads back as the concrete
/// report type, not just that it serializes.
/// </summary>
public class RoleReportWriterTests
{
    private static readonly DateTime Generated = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);

    private static string Write(Action<TextWriter> body)
    {
        var writer = new StringWriter();
        body(writer);
        return writer.ToString();
    }

    [Fact]
    public void DiarizeReport_WritesAndReadsBack()
    {
        SpeakerSegmentResult[] segments =
            [new(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.25), SpeakerId: 1, Probability: 0.9f)];
        string json = Write(w =>
            RoleReportWriter.WriteDiarize(
                w, TranscriptFormat.Json, "/audio/jfk.wav", "sortformer",
                TimeSpan.FromSeconds(12.3456), segments, Generated));

        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement root = document.RootElement;
            Assert.Equal("diarize", root.GetProperty("role").GetString());
            Assert.Equal("/audio/jfk.wav", root.GetProperty("source").GetString());
            Assert.Equal("sortformer", root.GetProperty("model").GetString());
            Assert.Equal(12.346, root.GetProperty("audio").GetDouble());
            JsonElement segment = root.GetProperty("segments")[0];
            Assert.Equal(0.5, segment.GetProperty("start").GetDouble());
            Assert.Equal(1.25, segment.GetProperty("end").GetDouble());
            Assert.Equal(1, segment.GetProperty("speaker").GetInt32());
        }

        RoleReport report = JsonSerializer.Deserialize<RoleReport>(json, RoleReportWriter.JsonOptions)!;
        DiarizeReport diarize = Assert.IsType<DiarizeReport>(report);
        Assert.Equal("/audio/jfk.wav", diarize.Source);
        Assert.Equal("sortformer", diarize.Model);
        Assert.Equal(12.346, diarize.Audio);
        DiarizeSegmentReport roundTripped = Assert.Single(diarize.Segments);
        Assert.Equal(new DiarizeSegmentReport(0.5, 1.25, 1), roundTripped);
    }

    [Fact]
    public void LangIdReport_WritesAndReadsBack()
    {
        var result = new LangIdSession.LangIdResult(
            [new LangIdSession.LangIdCandidate(0, "en", "English", 0.9f, 2.197f)],
            AllowedMass: 0.95f);
        string json = Write(w =>
            RoleReportWriter.WriteLangId(
                w, TranscriptFormat.Json, "/audio/jfk.wav", "lang-id",
                TimeSpan.FromSeconds(11), result, Generated));

        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement root = document.RootElement;
            Assert.Equal("langid", root.GetProperty("role").GetString());
            Assert.Equal(0.95f, root.GetProperty("allowed_mass").GetSingle());
            JsonElement candidate = root.GetProperty("candidates")[0];
            Assert.Equal("en", candidate.GetProperty("code").GetString());
            Assert.Equal("English", candidate.GetProperty("name").GetString());
            Assert.Equal(0.9f, candidate.GetProperty("probability").GetSingle());
        }

        RoleReport report = JsonSerializer.Deserialize<RoleReport>(json, RoleReportWriter.JsonOptions)!;
        LangIdReport langId = Assert.IsType<LangIdReport>(report);
        Assert.Equal(0.95f, langId.AllowedMass);
        Assert.Equal(new LangIdCandidateReport("en", "English", 0.9f), Assert.Single(langId.Candidates));
    }

    [Fact]
    public void VadReport_WritesAndReadsBack()
    {
        var run = new RoleReportWriter.VadRun(
            "/audio/jfk.wav",
            "silero-vad",
            TimeSpan.FromSeconds(2.5),
            [new VadSession.VadSegmentResult(0, 16000)],
            FrameCount: 100,
            SampleRate: 16000);
        string json = Write(w =>
            RoleReportWriter.WriteVad(w, TranscriptFormat.Json, run, Generated));

        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement root = document.RootElement;
            Assert.Equal("vad", root.GetProperty("role").GetString());
            Assert.Equal(16000, root.GetProperty("sample_rate").GetInt32());
            Assert.Equal(100, root.GetProperty("frames").GetInt32());
            JsonElement segment = root.GetProperty("segments")[0];
            Assert.Equal(0, segment.GetProperty("start_sample").GetInt64());
            Assert.Equal(16000, segment.GetProperty("end_sample").GetInt64());
            Assert.Equal(0, segment.GetProperty("start").GetDouble());
            Assert.Equal(1000, segment.GetProperty("end").GetDouble());
        }

        RoleReport report = JsonSerializer.Deserialize<RoleReport>(json, RoleReportWriter.JsonOptions)!;
        VadReport vad = Assert.IsType<VadReport>(report);
        Assert.Equal(16000, vad.SampleRate);
        Assert.Equal(100, vad.Frames);
        Assert.Equal(new VadSegmentReport(0, 16000, 0, 1000), Assert.Single(vad.Segments));
    }

    [Fact]
    public void UnknownRole_IsRejected()
    {
        // Only the three reports above are declared subtypes; a role this build
        // does not know must not silently deserialize as something else.
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<RoleReport>("{\"role\":\"turn\"}", RoleReportWriter.JsonOptions));
    }
}
