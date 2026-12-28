namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.SharedSource;
using TranscribeCppSharp.Voiceprint;

/// <summary>The three models one evaluation run loads, and how to record them.</summary>
public sealed record MeetingEvalModels(
    string AsrModelPath,
    string DiarizerModelPath,
    string SpeakerModelPath,
    string ModelId,
    string? ModelSha256);

/// <summary>The corpus inputs a run reads and the policy that resolves speaker identity.</summary>
public sealed record MeetingEvalInputs(
    string VoiceprintPath,
    string UnknownPath,
    MeetingSpeakerResolutionOptions ResolutionOptions);

/// <summary>Runs the real ASR/diarization/voiceprint pipeline over an annotated corpus.</summary>
public sealed class MeetingEvalRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly string asrModelPath;
    private readonly string diarizerModelPath;
    private readonly string speakerModelPath;
    private readonly string modelId;
    private readonly string? modelSha256;
    private readonly int numThreads;
    private readonly string voiceprintPath;
    private readonly string unknownPath;
    private readonly AmbiguityPolicy identityPolicy;
    private readonly MeetingSpeakerResolutionOptions resolutionOptions;
    private readonly bool oracleIdentity;
    private readonly MeetingEvalSpeakerBackend speakerBackend;

    public MeetingEvalRunner(
        MeetingEvalModels models,
        MeetingEvalInputs inputs,
        int numThreads,
        bool oracleIdentity = false,
        MeetingEvalSpeakerBackend speakerBackend = MeetingEvalSpeakerBackend.SherpaOnnx)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numThreads);
        ArgumentNullException.ThrowIfNull(inputs.ResolutionOptions);

        this.asrModelPath = models.AsrModelPath;
        this.diarizerModelPath = models.DiarizerModelPath;
        this.speakerModelPath = models.SpeakerModelPath;
        this.modelId = models.ModelId;
        this.modelSha256 = models.ModelSha256;
        this.numThreads = numThreads;
        this.voiceprintPath = inputs.VoiceprintPath;
        this.unknownPath = inputs.UnknownPath;
        this.identityPolicy = inputs.ResolutionOptions.IdentityPolicy;
        this.resolutionOptions = inputs.ResolutionOptions;
        this.oracleIdentity = oracleIdentity;
        this.speakerBackend = speakerBackend;
    }

    /// <summary>Builds diarizer-shaped turns from reference intervals for oracle identity evaluation.</summary>
    public static IReadOnlyList<SpeakerSegmentResult> BuildReferenceTurns(MeetingEvalCase meeting)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        List<IGrouping<string, MeetingEvalReferenceSegment>> groups = meeting.ReferenceSegments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.SpeakerId) && segment.End > segment.Start)
            .GroupBy(segment => segment.SpeakerId, StringComparer.Ordinal)
            .ToList();
        if (groups.Count == 0)
        {
            throw new InvalidOperationException("Oracle identity evaluation requires referenceSegments.");
        }

        return groups
            .OrderBy(group => group.Min(segment => segment.Start))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select((group, index) => new
            {
                group.Key,
                SpeakerId = index + 1,
                Segments = MergeReferenceSegments(group),
            })
            .SelectMany(item => item.Segments.Select(segment => new SpeakerSegmentResult(
                TimeSpan.FromSeconds(segment.Start),
                TimeSpan.FromSeconds(segment.End),
                item.SpeakerId,
                1.0f)))
            .ToList();
    }

    private static List<MeetingEvalReferenceSegment> MergeReferenceSegments(IEnumerable<MeetingEvalReferenceSegment> segments)
    {
        List<MeetingEvalReferenceSegment> sorted = segments.OrderBy(segment => segment.Start).ThenBy(segment => segment.End).ToList();
        var merged = new List<MeetingEvalReferenceSegment>();
        foreach (MeetingEvalReferenceSegment segment in sorted)
        {
            if (merged.Count == 0 || segment.Start > merged[^1].End + 1e-9)
            {
                merged.Add(segment);
            }
            else if (segment.End > merged[^1].End)
            {
                merged[^1] = merged[^1] with { End = segment.End };
            }
        }

        return merged;
    }

    public async ValueTask<MeetingEvalResults> RunAsync(string corpusPath, string outDir, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(corpusPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outDir);
        if (!File.Exists(corpusPath))
        {
            throw new FileNotFoundException("Corpus manifest not found.", corpusPath);
        }

        Directory.CreateDirectory(outDir);
        byte[] corpusBytes = await File.ReadAllBytesAsync(corpusPath, cancellationToken).ConfigureAwait(false);
        string corpusSha256 = Convert.ToHexString(SHA256.HashData(corpusBytes)).ToLowerInvariant();
        using var corpusReader = new StreamReader(new MemoryStream(corpusBytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string json = await corpusReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        MeetingEvalCorpus corpus = JsonSerializer.Deserialize<MeetingEvalCorpus>(json, JsonOptions) ?? new MeetingEvalCorpus();
        string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(corpusPath)) ?? Directory.GetCurrentDirectory();

        Backends.InitDefault();
        var voiceprintStore = new JsonVoiceprintStore(voiceprintPath);
        var unknownStore = new JsonUnknownSpeakerStore(unknownPath);

        using Model asrModel = Model.Load(asrModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using Model diarizerModel = Model.Load(diarizerModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        ISpeakerEmbedder embedder = speakerBackend switch
        {
            MeetingEvalSpeakerBackend.ReDimNet2 => new ReDimNet2SpeakerEmbedder(speakerModelPath, modelId, numThreads, modelSha256),
            _ => new SherpaOnnxSpeakerEmbedder(speakerModelPath, modelId, numThreads, modelSha256),
        };
        using var embedderLifetime = embedder as IDisposable;
        var resolver = new MeetingSpeakerResolver(embedder, voiceprintStore, unknownStore, resolutionOptions);
        var meetings = new List<MeetingEvalResult>();

        for (int i = 0; i < corpus.Meetings.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MeetingEvalCase meeting = corpus.Meetings[i];
            string audio = ContainedPath.Resolve(baseDirectory, meeting.Audio);
            float[] pcm = PcmExtensions.ReadWavToPcm(audio);
            TimeSpan duration = TimeSpan.FromSeconds(pcm.Length / 16000.0);
            string meetingId = $"meeting-{i + 1}-{Path.GetFileNameWithoutExtension(audio)}";

            Console.WriteLine($"[{i + 1}/{corpus.Meetings.Count}] {meetingId} ({duration.TotalSeconds:0.0}s)");
            Transcript transcript;
            using (Session session = asrModel.CreateSession())
            {
                transcript = session.Run(pcm, r => r.WithDiarize(DiarizeMode.DiarizeModeOff), cancellationToken);
            }

            IReadOnlyList<SpeakerSegmentResult> turns;
            using (DiarizeSession session = diarizerModel.CreateDiarizeSession())
            using (var preset = new SortformerDiarizeExtBuilder().WithPreset(SortformerPreset.SortformerPresetDefault))
            {
                turns = session.Run(pcm, p => p.WithSortformerExt(preset), cancellationToken);
            }

            MeetingEvalDiarizationResult? diarization = MeetingDiarizationEvaluator.Evaluate(meeting, duration, turns, meeting.CollarMs);
            IReadOnlyList<SpeakerSegmentResult> identityTurns = turns;
            MeetingEvalDiarizationResult? identityDiarization = diarization;
            if (oracleIdentity)
            {
                identityTurns = BuildReferenceTurns(meeting);
                identityDiarization = MeetingDiarizationEvaluator.Evaluate(meeting, duration, identityTurns, collarMs: 0);
            }

            Process process = Process.GetCurrentProcess();
            TimeSpan cpuBefore = process.TotalProcessorTime;
            var stopwatch = Stopwatch.StartNew();
            MeetingSpeakerResolution resolved = await resolver.ResolveAsync(
                pcm,
                identityTurns,
                transcript.Words,
                meetingId,
                meeting.Language,
                meeting.Condition,
                cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();
            double resolveCpu = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;

            meetings.Add(MeetingEvalEvaluator.Evaluate(
                meeting,
                meetingId,
                resolved.Analytics,
                resolved,
                new MeetingEvalTiming(duration, stopwatch.Elapsed.TotalMilliseconds, resolveCpu),
                diarization,
                identityDiarization));
        }

        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize(meetings);
        MeetingEvalCalibrationSet calibration = MeetingEvalCalibrator.CalibrateSet(
            meetings.SelectMany(m => m.Speakers).ToList(),
            new MeetingEvalCalibrationOptions(
                resolutionOptions.QueryAggregation,
                resolutionOptions.RejectDuplicatePersonMatches));
        var context = new MeetingEvalRunContext(
            Path.GetFullPath(corpusPath),
            corpusSha256,
            oracleIdentity,
            identityPolicy.MinScore,
            identityPolicy.MinMargin,
            identityPolicy.MaxRechecks,
            resolutionOptions.MaxSnippetsPerSpeaker,
            resolutionOptions.MinTurnMs,
            resolutionOptions.PaddingMs,
            resolutionOptions.MaxSnippetMs,
            resolutionOptions.MaxSnippetOverlapRatio,
            resolutionOptions.RejectDuplicatePersonMatches,
            resolutionOptions.PersistUnknownSpeakers,
            numThreads,
            resolutionOptions.QueryAggregation,
            resolutionOptions.EnrollmentAggregation,
            resolutionOptions.ScoreNormalization,
            Path.GetFullPath(asrModelPath),
            Path.GetFullPath(diarizerModelPath),
            Path.GetFullPath(speakerModelPath),
            modelId,
            modelSha256,
            Path.GetFullPath(voiceprintPath),
            Path.GetFullPath(unknownPath),
            DateTimeOffset.UtcNow,
            SpeakerBackend: speakerBackend);
        summary = summary with { RunContext = context };
        calibration = calibration with
        {
            Global = calibration.Global with { RunContext = context },
            ByLanguage = calibration.ByLanguage.Select(item => item with { RunContext = context }).ToList(),
            ByCondition = calibration.ByCondition.Select(item => item with { RunContext = context }).ToList(),
        };
        var results = new MeetingEvalResults(summary, meetings)
        {
            OracleIdentity = oracleIdentity,
            QueryAggregation = resolutionOptions.QueryAggregation,
            EnrollmentAggregation = resolutionOptions.EnrollmentAggregation,
            ScoreNormalization = resolutionOptions.ScoreNormalization,
            RunContext = context,
        };

        await File.WriteAllTextAsync(Path.Combine(outDir, "results.json"), JsonSerializer.Serialize(results, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "summary.json"), JsonSerializer.Serialize(summary, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "diarization.json"), JsonSerializer.Serialize(new
        {
            RunContext = context,
            summary.DiarizationMeetings,
            summary.ReferenceSpeakerCount,
            summary.HypothesisSpeakerCount,
            summary.MissedSpeakerCount,
            summary.ExtraSpeakerCount,
            summary.ReferenceSpeechSecondsTotal,
            summary.DiarizationCorrectSecondsTotal,
            summary.DiarizationMissedSecondsTotal,
            summary.DiarizationFalseAlarmSecondsTotal,
            summary.DiarizationConfusionSecondsTotal,
            summary.DiarizationDer,
            summary.DiarizationJer,
        }, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "run-context.json"), JsonSerializer.Serialize(context, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "thresholds.json"), JsonSerializer.Serialize(calibration.Global, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "thresholds-by-language.json"), JsonSerializer.Serialize(calibration.ByLanguage, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "thresholds-by-condition.json"), JsonSerializer.Serialize(calibration.ByCondition, JsonOptions), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "summary.csv"), MeetingEvalCsv.Write(summary), cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"identityInput={(oracleIdentity ? "oracle-reference" : "system-diarization")} queryAggregation={resolutionOptions.QueryAggregation} enrollmentAggregation={resolutionOptions.EnrollmentAggregation} scoreNormalization={resolutionOptions.ScoreNormalization}");
        Console.WriteLine($"meetings={summary.TotalMeetings} speakers={summary.TotalSpeakers} evaluated={summary.EvaluatedSpeakers}");
        Console.WriteLine($"FAR={summary.Far:0.0000} FRR={summary.Frr:0.0000} unknownRejection={summary.UnknownRejectionRate:0.0000}");
        if (summary.Uncertainty is { } uncertainty)
        {
            Console.WriteLine(
                $"CI {uncertainty.Level:0.##} cluster-bootstrap over {uncertainty.MeetingCount} meetings (B={uncertainty.BootstrapReplicates}, seed={uncertainty.BootstrapSeed}): " +
                $"FAR=[{uncertainty.Far.ClusterBootstrap.Lower:0.0000}..{uncertainty.Far.ClusterBootstrap.Upper:0.0000}] " +
                $"FRR=[{uncertainty.Frr.ClusterBootstrap.Lower:0.0000}..{uncertainty.Frr.ClusterBootstrap.Upper:0.0000}] " +
                $"independent Wilson FAR=[{uncertainty.Far.IndependentWilson.Lower:0.0000}..{uncertainty.Far.IndependentWilson.Upper:0.0000}] " +
                $"FRR=[{uncertainty.Frr.IndependentWilson.Lower:0.0000}..{uncertainty.Frr.IndependentWilson.Upper:0.0000}]");
        }

        Console.WriteLine($"DER={summary.DiarizationDer:0.0000} JER={summary.DiarizationJer:0.0000} missedSpeakers={summary.MissedSpeakerCount} extraSpeakers={summary.ExtraSpeakerCount}");
        Console.WriteLine($"best MinScore={calibration.Global.Best.MinScore:0.000} MinMargin={calibration.Global.Best.MinMargin:0.000}");
        Console.WriteLine($"outputs: {outDir}");
        return results;
    }
}

/// <summary>CSV summary exporter.</summary>
public static class MeetingEvalCsv
{
    private const string RateFormat = "0.######";
    private const string TimeFormat = "0.###";

    public static string Write(MeetingEvalSummary summary)
    {
        var builder = new StringBuilder();
        MeetingEvalRunContext? context = summary.RunContext;
        builder.AppendLine("Meetings,Speakers,Evaluated,Target,NonTarget,Unknown,PersonCorrect,TrueAccept,FalseAccept,FalseReject,TrueReject,UnknownRejected,Ambiguous,FAR,FRR,UnknownRejectionRate,PersonCorrectRate,Accuracy,BalancedErrorRate,Coverage,AudioSeconds,ResolveWallMs,ResolveCpuMs,ResolveCpuMsPerAudioSecond,DiarizationMeetings,ReferenceSpeakers,HypothesisSpeakers,MissedSpeakers,ExtraSpeakers,ReferenceSpeechSeconds,DiarizationCorrectSeconds,DiarizationMissedSeconds,DiarizationFalseAlarmSeconds,DiarizationConfusionSeconds,DER,JER,OracleIdentity,MinScore,MinMargin,QueryAggregation,EnrollmentAggregation,ScoreNormalization,RejectDuplicatePersonMatches,MaxSnippetOverlapRatio,SpeakerModelId,SpeakerModelSha256,CorpusSha256,SpeakerBackend,CILevel,CIBootstrapReplicates,CIBootstrapSeed,FarClusterLower,FarClusterUpper,FrrClusterLower,FrrClusterUpper,UnknownRejectionClusterLower,UnknownRejectionClusterUpper,AccuracyClusterLower,AccuracyClusterUpper,DiarizationDerClusterLower,DiarizationDerClusterUpper,FarWilsonLower,FarWilsonUpper,FrrWilsonLower,FrrWilsonUpper,UnknownRejectionWilsonLower,UnknownRejectionWilsonUpper,AccuracyWilsonLower,AccuracyWilsonUpper,RunContextJson");
        builder.Append(summary.TotalMeetings.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.TotalSpeakers.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.EvaluatedSpeakers.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.TargetCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.NonTargetCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.UnknownCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.PersonCorrectCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.TrueAccept.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.FalseAccept.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.FalseReject.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.TrueReject.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.UnknownRejected.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.AmbiguousCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.Far.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.Frr.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.UnknownRejectionRate.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.PersonCorrectRate.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.Accuracy.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.BalancedErrorRate.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.Coverage.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.AudioSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ResolveWallMsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ResolveCpuMsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ResolveCpuMsPerAudioSecond.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationMeetings.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ReferenceSpeakerCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.HypothesisSpeakerCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.MissedSpeakerCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ExtraSpeakerCount.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.ReferenceSpeechSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationCorrectSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationMissedSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationFalseAlarmSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationConfusionSecondsTotal.ToString(TimeFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationDer.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.DiarizationJer.ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(context?.OracleIdentity.ToString().ToLowerInvariant() ?? string.Empty).Append(',')
            .Append(context?.MinScore.ToString(RateFormat, CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
            .Append(context?.MinMargin.ToString(RateFormat, CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
            .Append(context?.QueryAggregation.ToString() ?? string.Empty).Append(',')
            .Append(context?.EnrollmentAggregation.ToString() ?? string.Empty).Append(',')
            .Append(context?.ScoreNormalization.ToString() ?? string.Empty).Append(',')
            .Append(context?.RejectDuplicatePersonMatches.ToString().ToLowerInvariant() ?? string.Empty).Append(',')
            .Append(context?.MaxSnippetOverlapRatio?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
            .Append(context?.SpeakerModelId ?? string.Empty).Append(',')
            .Append(context?.SpeakerModelSha256 ?? string.Empty).Append(',')
            .Append(context?.CorpusSha256 ?? string.Empty).Append(',')
            .Append(context?.SpeakerBackend.ToString() ?? string.Empty).Append(',')
            .Append((summary.Uncertainty?.Level ?? double.NaN).ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append(summary.Uncertainty?.BootstrapReplicates.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
            .Append(summary.Uncertainty?.BootstrapSeed.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',');
        AppendInterval(builder, summary.Uncertainty?.Far.ClusterBootstrap);
        AppendInterval(builder, summary.Uncertainty?.Frr.ClusterBootstrap);
        AppendInterval(builder, summary.Uncertainty?.UnknownRejectionRate.ClusterBootstrap);
        AppendInterval(builder, summary.Uncertainty?.Accuracy.ClusterBootstrap);
        AppendInterval(builder, summary.Uncertainty?.DiarizationDer);
        AppendInterval(builder, summary.Uncertainty?.Far.IndependentWilson);
        AppendInterval(builder, summary.Uncertainty?.Frr.IndependentWilson);
        AppendInterval(builder, summary.Uncertainty?.UnknownRejectionRate.IndependentWilson);
        AppendInterval(builder, summary.Uncertainty?.Accuracy.IndependentWilson);
        builder
            .Append(context is null ? string.Empty : JsonSerializer.Serialize(context).Replace("\"", "\"\"", StringComparison.Ordinal))
            .AppendLine();
        return builder.ToString();
    }

    private static void AppendInterval(StringBuilder builder, MeetingEvalInterval? interval)
    {
        builder
            .Append((interval?.Lower ?? double.NaN).ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',')
            .Append((interval?.Upper ?? double.NaN).ToString(RateFormat, CultureInfo.InvariantCulture)).Append(',');
    }
}
