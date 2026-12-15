using System.Diagnostics;
using System.Globalization;
using System.Text;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Cli;

internal static partial class TranscribeCommand
{
    /// <summary>The run a helper works inside: its writers, options and decoded audio.</summary>
    private sealed record RunContext(
        TextWriter Stdout,
        TextWriter Stderr,
        CliOptions Options,
        DeviceChoice Choice,
        PcmSource Audio,
        long TotalSamples);

    private static int RunWithAudio(
        TextWriter stdout,
        TextWriter stderr,
        CliOptions options,
        string modelPath,
        DeviceChoice choice,
        PcmSource pcmSource)
    {
        long totalSamples = pcmSource.LengthSamples;
        if (totalSamples > int.MaxValue)
        {
            stderr.WriteLine(
                $"the audio is {totalSamples} samples, more than this tool can index. Split it into shorter files.");
            return 1;
        }

        stdout.WriteLine($"audio : {Fmt.Samples(totalSamples)} samples = {totalSamples / (double)WindowPlanner.SampleRate:F1}s @ 16kHz mono");

        using var model = Model.Load(modelPath, p =>
        {
            p.WithBackend(choice.Backend);
            if (choice.Device is not null)
            {
                p.WithDevice(choice.Device);
            }
        });
        string modelLabel = $"{model.Architecture}/{model.Variant}";
        stdout.WriteLine($"model : {TerminalText.Safe(modelLabel)}");
        stdout.WriteLine($"compute: {DescribeCompute(choice, model)}");

        // transcribe.cpp 0.4 gives a model one or more roles. An ASR model keeps
        // the transcription path; anything else is a diarize/langid/vad model and
        // runs through its own session, which is what the role reports print.
        TranscribeRole roles = model.Roles;
        stdout.WriteLine($"roles : {DescribeRoles(roles)}");

        var context = new RunContext(stdout, stderr, options, choice, pcmSource, totalSamples);
        if (!roles.HasFlag(TranscribeRole.Asr))
        {
            return RunNonAsrRole(context, model, modelLabel, roles);
        }

        stdout.WriteLine($"diarization supported: {model.Supports(Feature.FeatureDiarization)}");

        using var session = model.CreateSession();
        var limits = session.GetLimits();
        int windowMs = ResolveWindowMs(limits, options.ChunkSeconds);
        stdout.WriteLine($"window: {windowMs / 1000}s (model max audio {limits.EffectiveMaxAudioMs / 1000}s)");

        if (!TryPlanWindows(context, windowMs, out IReadOnlyList<AudioWindow> windows))
        {
            return 1;
        }

        return RunWindows(
            stdout, stderr, options, session, modelLabel, pcmSource,
            new WindowRun(windows, totalSamples, windowMs / 1000));
    }

    /// <summary>The window actually used: --chunk, capped by what the model accepts.</summary>
    private static int ResolveWindowMs(Session.SessionLimitsInfo limits, int chunkSeconds)
    {
        int maxWindowMs = limits.EffectiveMaxAudioMs > 0
            ? (int)Math.Clamp(limits.EffectiveMaxAudioMs - WindowPlanner.OverlapMs, 1, int.MaxValue)
            : int.MaxValue;
        return (int)Math.Min((long)chunkSeconds * 1000, maxWindowMs);
    }

    /// <summary>
    /// Plans the windows: the whole file, or the speech the --vad model found.
    /// Returns false when there is nothing to transcribe; the reason is on stderr.
    /// </summary>
    private static bool TryPlanWindows(
        RunContext ctx,
        int windowMs,
        out IReadOnlyList<AudioWindow> windows)
    {
        if (ctx.Options.VadSpec is null)
        {
            if (!WindowPlanner.TryPlan((int)ctx.TotalSamples, windowMs, out windows, out var planError))
            {
                // The planner's message names no flag, because the GUI shares it.
                // --chunk is rejected earlier in CliOptions with its own message, so
                // reaching here means the audio is empty rather than the window too
                // short, and no flag advice applies.
                ctx.Stderr.WriteLine(planError);
                return false;
            }

            return true;
        }

        return PlanFromSpeech(ctx, windowMs, out windows) == 0;
    }

    /// <summary>Whether the format's document is written from the complete segment list.</summary>
    private static bool RetainsSegments(TranscriptFormat format)
        => format is TranscriptFormat.Json or TranscriptFormat.Html or TranscriptFormat.Srt or TranscriptFormat.Ass;

    /// <summary>
    /// Runs the planned windows, writes the transcript to --out and prints the
    /// summary. Returns the exit code the run should use.
    /// </summary>
    private static int RunWindows(
        TextWriter stdout,
        TextWriter stderr,
        CliOptions options,
        Session session,
        string modelLabel,
        PcmSource pcmSource,
        WindowRun run)
    {
        IReadOnlyList<AudioWindow> windows = run.Windows;
        var merged = new StringBuilder();

        // JSON, HTML and the two subtitle formats need the segments kept: those
        // documents are written once, at the end, from the complete list. The
        // plain and VTT writers emit each segment as it arrives and their footer
        // ignores the list entirely, so accumulating it there retained a list
        // entry and a string per segment that nothing ever read — one hour of
        // speech is ~900 segments.
        List<TranscriptLine>? lines = RetainsSegments(options.Format) ? new List<TranscriptLine>() : null;

        // The merger owns the seam bookkeeping (drop what the previous window
        // already reported, shift timestamps into file time) so the CLI and the
        // GUI cannot drift apart. It is told not to retain: segments are written
        // out as each window arrives, and keeping a second copy of ~900
        // segments an hour of speech produces is what "retain: false" avoids.
        var merger = new TranscriptMerger(retain: false);
        var overall = Stopwatch.StartNew();

        // One window-sized buffer reused for every window. Each ReadWindow used
        // to return a fresh float[] (19 MB at 300 s, on the large object heap),
        // so a long file churned one such allocation per window.
        int maxWindowLength = 0;
        foreach (AudioWindow window in windows)
        {
            maxWindowLength = Math.Max(maxWindowLength, window.LengthSamples);
        }

        float[] windowBuffer = GC.AllocateUninitializedArray<float>(maxWindowLength);

        StreamWriter? outFile;
        try
        {
            outFile = OpenOutput(options.OutPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // The parent directory is checked while parsing, so reaching this is
            // a permission or a path problem: report it, do not dump a stack trace.
            stderr.WriteLine($"--out: cannot write to {options.OutPath}: {ex.Message}");
            return 1;
        }

        using (outFile)
        {
            // One timestamp for the whole run: the header and the footer of a
            // file must not disagree by the few seconds a long transcription
            // takes, so both read generated from here.
            var info = new TranscriptInfo(
                options.AudioPath,
                TimeSpan.FromSeconds(run.TotalSamples / (double)WindowPlanner.SampleRate),
                modelLabel, options.Language, options.Diarize, run.WindowSeconds, DateTime.Now);

            if (outFile is not null)
            {
                TranscriptWriter.WriteHeader(outFile, options.Format, info);
            }

            double audioTotalSec = run.TotalSamples / (double)WindowPlanner.SampleRate;
            for (int chunkIndex = 0; chunkIndex < windows.Count; chunkIndex++)
            {
                AudioWindow window = windows[chunkIndex];

                // This window and nothing else is in memory. The previous code
                // sliced the whole-file array here, which meant an hour of audio
                // (219 MiB) was resident from the load until the last window
                // finished; now the peak is one window, 19 MiB at 300 s.
                int read = pcmSource.ReadWindow(
                    window.OffsetSamples,
                    windowBuffer.AsSpan(0, window.LengthSamples));
                stdout.WriteLine($"\n=== window {chunkIndex + 1} @ {Fmt.Ts(window.StartMs)} ({Fmt.Samples(window.LengthSamples)} samples) ===");
                var windowSw = Stopwatch.StartNew();

                Transcript? transcript = TryTranscribeWindow(stderr, options, session, windowBuffer.AsSpan(0, read));
                if (transcript is null)
                {
                    return 1;
                }

                PrintTranscript(stdout, options, transcript);
                PrintTimings(stdout, windowSw, window, audioTotalSec);

                foreach (MergedSegment seg in merger.Add(window, transcript))
                {
                    WriteSegment(stdout, outFile, options.Format, lines, merged, seg);
                }
            }

            if (outFile is not null)
            {
                // The plain and VTT footers ignore the segment list, so passing
                // an empty one is what the non-JSON/HTML path now has.
                TranscriptWriter.WriteFooter(outFile, options.Format, info, lines ?? []);
                stdout.WriteLine($"\ntranscript written to: {TerminalText.Safe(options.OutPath ?? string.Empty)} ({FormatName(options.Format)})");
            }

            WriteSummary(stdout, options, overall, windows.Count, audioTotalSec);
        }

        stdout.WriteLine("\n=== merged transcript (speaker-attributed) ===");
        stdout.WriteLine(TerminalText.Safe(merged.ToString()));
        return 0;
    }

    /// <summary>Runs one window; null when the model failed and the reason is on stderr.</summary>
    private static Transcript? TryTranscribeWindow(TextWriter stderr, CliOptions options, Session session, ReadOnlySpan<float> chunk)
    {
        try
        {
            return session.Run(chunk, r =>
            {
                r.WithDiarize(options.Diarize);
                r.WithLanguage(options.Language);
                if (options.TranscriptStyle is { } style)
                {
                    r.WithTranscriptStyle(style);
                }
            });
        }
        catch (TranscribeException ex)
        {
            stderr.WriteLine($"  transcription failed: {TerminalText.Safe(ex.Message)}");
            return null;
        }
    }

    /// <summary>Prints the per-window transcript, including the raw text when it is kept.</summary>
    private static void PrintTranscript(TextWriter stdout, CliOptions options, Transcript transcript)
    {
        // Everything below is model output: it goes through TerminalText
        // so a transcript cannot drive the terminal it is printed to.
        stdout.WriteLine($"  lang   : {TerminalText.Safe(transcript.DetectedLanguage)}   aborted: {transcript.WasAborted}  truncated: {transcript.WasTruncated}");
        stdout.WriteLine($"  full   : {TerminalText.Safe(transcript.FullText.Trim())}");
        if (options.Diarize != DiarizeMode.DiarizeModeOff || transcript.RawText.Length > 0)
        {
            stdout.WriteLine($"  raw    : {TerminalText.Safe(transcript.RawText.Trim())}");
        }
    }

    /// <summary>Prints one window's timing and the estimate for the whole file.</summary>
    private static void PrintTimings(TextWriter stdout, Stopwatch windowSw, AudioWindow window, double audioTotalSec)
    {
        double windowSec = windowSw.Elapsed.TotalSeconds;
        double audioSec = window.LengthSamples / (double)WindowPlanner.SampleRate;
        double processedSec = (window.OffsetSamples + window.LengthSamples) / (double)WindowPlanner.SampleRate;
        double remainingSec = audioTotalSec - processedSec;
        double rtf = windowSec / audioSec;
        stdout.WriteLine($"  time   : {Fmt.Dur(windowSec)}/ {audioSec:0.0}s audio (RTF {rtf:0.0}x) | done {Fmt.Dur(processedSec)} / {Fmt.Dur(audioTotalSec)} | ETA ~{Fmt.Dur(remainingSec * rtf)}");
    }

    /// <summary>Writes one merged segment to the segment list, the file and the console.</summary>
    private static void WriteSegment(
        TextWriter stdout,
        StreamWriter? outFile,
        TranscriptFormat format,
        List<TranscriptLine>? lines,
        StringBuilder merged,
        MergedSegment seg)
    {
        var text = Fmt.Normalize(seg.Text);
        var start = (long)seg.Start.TotalMilliseconds;
        var end = (long)seg.End.TotalMilliseconds;
        var line = new TranscriptLine(start, end, seg.SpeakerId, text);
        lines?.Add(line);

        if (outFile is not null)
        {
            TranscriptWriter.WriteSegment(outFile, format, line);
            stdout.WriteLine($"  -> [{Fmt.Ts(start)} -> {Fmt.Ts(end)}] Speaker {seg.SpeakerId}: {TerminalText.Safe(text)}");
        }

        merged.AppendLine(CultureInfo.CurrentCulture, $"[{Fmt.Ts(start)} -> {Fmt.Ts(end)}] Speaker {seg.SpeakerId}: {TerminalText.Safe(text)}");
    }

    /// <summary>Prints the run summary: duration, real-time factor, window count, file.</summary>
    private static void WriteSummary(
        TextWriter stdout,
        CliOptions options,
        Stopwatch overall,
        int windowCount,
        double audioTotalSec)
    {
        double totalSec = overall.Elapsed.TotalSeconds;
        stdout.WriteLine("\n=== summary ===");
        stdout.WriteLine($"  total  : {Fmt.Dur(totalSec)} (RTF {totalSec / audioTotalSec:0.0}x) for {Fmt.Dur(audioTotalSec)} audio");
        stdout.WriteLine($"  windows: {windowCount}");
        if (options.OutPath is not null)
        {
            stdout.WriteLine($"  file   : {TerminalText.Safe(options.OutPath)} ({FormatName(options.Format)})");
        }
    }

    /// <summary>
    /// Runs the --vad model over the file and plans windows from the speech it
    /// found. Returns 0 on success, or the exit code the run should use.
    /// </summary>
    /// <remarks>
    /// Opt-in on purpose. Transcribing only the speech regions changes what the
    /// model sees (no context across a pause), so the text can differ from the
    /// normal path; the flag is documented as unmeasured rather than sold as an
    /// improvement.
    /// </remarks>
    private static int PlanFromSpeech(
        RunContext ctx,
        int windowMs,
        out IReadOnlyList<AudioWindow> windows)
    {
        windows = [];

        string vadPath;
        try
        {
            vadPath = ModelStore.Resolve(ctx.Options.VadSpec!, quant: null, ctx.Stderr);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            ctx.Stderr.WriteLine(ex.Message);
            return 1;
        }

        using var vadModel = Model.Load(vadPath, p => p.WithBackend(ctx.Choice.Backend));
        if (!vadModel.Roles.HasFlag(TranscribeRole.Vad))
        {
            ctx.Stderr.WriteLine($"--vad: {vadModel.Architecture}/{vadModel.Variant} does not serve the VAD role "
                + $"(roles: {DescribeRoles(vadModel.Roles)}). Use a VAD model such as silero-vad-v6.2.");
            return 1;
        }

        using var vadSession = vadModel.CreateVadSession();
        VadWindowing.VadRunResult run = VadWindowing.Run(vadSession, ctx.Audio, ctx.Options.ChunkSeconds);
        ctx.Stdout.WriteLine(
            $"vad   : {vadModel.Architecture}/{vadModel.Variant}, "
            + $"{run.Segments.Count} speech interval(s), {run.FrameCount} frame(s)");

        windows = SpeechWindows.Plan(
            run.Segments.Select(s => new SpeechInterval(s.StartSample, s.EndSample)).ToArray(),
            ctx.TotalSamples,
            windowMs);
        ctx.Stdout.WriteLine($"windows: {windows.Count} speech window(s) of at most {windowMs / 1000}s (silence skipped)");

        if (windows.Count == 0)
        {
            ctx.Stderr.WriteLine("--vad: the VAD model found no speech in this audio; nothing to transcribe.");
            return 1;
        }

        return 0;
    }

    /// <summary>The planned windows plus the two numbers the report header and summary need.</summary>
    private sealed record WindowRun(IReadOnlyList<AudioWindow> Windows, long TotalSamples, int WindowSeconds);
}
