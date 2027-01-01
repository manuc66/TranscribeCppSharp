// The `transcribe` command: the flow is argument handling (CliOptions), the
// windowing math (WindowPlanner), audio loading (AudioLoader) and the
// transcript formats (TranscriptWriter), with the orchestration below.
//
// Console and stderr are injected so the whole command is unit testable: the
// entry point generated from Program.cs cannot be called from a test.

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;

using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Cli;

internal static partial class TranscribeCommand
{
    /// <summary>The name the tool is installed as.</summary>
    internal const string ToolName = "transcribe";

    // The README "All options" section is checked against this text by
    // ReadmeExamplesTest, so the two cannot drift apart.
    internal const string HelpText = """
        Transcribe audio with a speech-to-text model. Supports every model family
        that transcribe.cpp supports (Whisper, Moonshine, Parakeet, Canary, GigaAM,
        Voxtral, Qwen3-ASR, MOSS diarization, …).

        The model's role decides what runs (transcribe.cpp 0.4): an ASR model is
        transcribed, a diarization model (Sortformer) prints speaker turns, a
        language-identification model prints ranked languages, a voice-activity
        model prints speech segments.

        Usage: transcribe <audio> [model] [options]

          <audio>        WAV (16 kHz mono 16-bit) read directly; any other
                         format (ogg, mp3, m4a, …) is decoded with ffmpeg
                         (must be installed)
          [model]        a model file path, a known alias (default:
                         moss-transcribe-diarize), or a HuggingFace spec
                         '<owner>/<repo>/<file.gguf>[@<revision>]'.
                         Aliases and any other supported GGUF are downloaded
                         from HuggingFace on first use and cached.

          --model <m>    same as the [model] argument
          --quant <q>    quantization for a known alias (e.g. Q4_K_M, Q5_K_M,
                         Q8_0, F16); default is per model (see --list-models)
          --list-models  list the known model aliases and exit
          --model-info <alias>  show details (family, params, license, upstream catalog)
          --cache-size   how many models are cached, and how much they take
          --remove-model <alias>  delete a cached model's file and report what
                         was freed
          --backend <b>  compute backend: auto (default), cpu, cpu-accel,
                         metal, vulkan, cuda, rocm. 'auto' runs on the GPU
                         when one initializes (every discrete GPU is probed
                         before the integrated ones) and falls back to the CPU
                         otherwise; a forced backend fails instead of falling
                         back
          --device <n>   run on that exact device (index from --list-devices);
                         never falls back to another device
          --list-devices list the compute devices this build and machine can see
          --lang <code>  language code for the decoder (default: en)
          --transcript-style <s>  ASR models that support it (e.g. Cohere \
                         Transcribe 2): default, verbatim (keep fillers) or \
                         clean (drop fillers, repetitions, false starts).
                         Other models warn and keep their default
          --allowed <codes>  language-identification model only: comma-separated
                         codes to rank (e.g. en,fr,de); default is all labels
          --chunk <sec>  max per-transcription window in seconds (default: 300);
                         long audio is split with 1 s overlap and deduplicated
          --vad <model>  run a VAD model (e.g. silero-vad-v6.2) over the file
                         first and transcribe only the speech it finds, with
                         the original timestamps. Unmeasured: it changes what
                         the model sees, so the text can differ. Off by default
          --no-diarize   disable speaker diarization
          --out <file>   write the report to a file; format controlled
                         by --format (plain/vtt/json/html/srt/ass)
          --format <fmt> report file format: plain (default, timestamped
                         lines), vtt (WebVTT, speaker cues; ASR models only),
                         json, html (numbered paragraphs with timestamps and
                         speakers; ASR models only), srt or ass (subtitles,
                         ASR models only)
          --doctor       check the native library, ffmpeg and the compute devices,
                         and print what is missing (never downloads); with
                         --verify-cache it also re-hashes the cached models;
                         --json prints one object instead of the lines
          --version      print the tool and native library versions and exit
          --help         show this help

        Local dictation history (read-only, no model needed):

          transcribe history [list|search|show|delete]
                         list saved dictations, search words across raw and
                         delivered text, show one entry by id, or delete one
                         permanently with --yes; add --limit <n> (default 20)
                         or --json. Stored under TranscribeCppSharp/dictation-history
                         in the user data directory;
                         TRANSCRIBE_DICTATION_HISTORY_DIR overrides it
        """;

    /// <summary>
    /// Prints how many models are cached and how much they take.
    /// </summary>
    /// <remarks>
    /// Uses <see cref="ModelStore.IsCached"/> rather than the filesystem, so a
    /// cache holding a file whose name the manifest does not know is not counted.
    /// That is the same set the desktop app's Models tab shows.
    /// </remarks>
    private static void PrintCacheSize(TextWriter stdout)
    {
        ModelDescriptor[] cached = [.. ModelStore.Catalog.Where(ModelStore.IsCached)];
        long bytes = 0;
        foreach (ModelDescriptor descriptor in cached)
        {
            bytes += ModelStore.CachedSize(descriptor);
        }

        stdout.WriteLine(
            $"{cached.Length} model(s) cached, {ModelSizeFormat.Format(bytes)} in {ModelStore.CacheRoot()}");
    }

    /// <summary>
    /// Deletes one alias' cached file.
    /// </summary>
    /// <param name="alias">The alias to remove, as --list-models spells it.</param>
    /// <param name="stdout">Where the result is reported.</param>
    /// <param name="stderr">Where a refusal is reported.</param>
    /// <returns>0 when the file is gone (or was not there), 1 when it could not be removed.</returns>
    private static int RemoveCachedModel(string alias, TextWriter stdout, TextWriter stderr)
    {
        ModelDescriptor? descriptor = ModelStore.Find(alias);
        if (descriptor is null)
        {
            stderr.WriteLine($"Unknown alias '{alias}'. Run '{ToolName} --list-models' for the list, "
                + "or delete a HuggingFace spec's file from the cache directory by hand.");
            return 1;
        }

        long bytes = ModelStore.CachedSize(descriptor);
        if (!ModelStore.IsCached(descriptor))
        {
            // Idempotent: asking twice is not an error, and saying so is clearer
            // than a silent success.
            stdout.WriteLine($"{alias} is not cached.");
            return 0;
        }

        try
        {
            if (!ModelStore.Delete(descriptor))
            {
                stdout.WriteLine($"{alias} is not cached.");
                return 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"Could not remove {alias}: {ex.Message}");
            return 1;
        }

        stdout.WriteLine($"Removed {alias} ({descriptor.Quant}, {ModelSizeFormat.Format(bytes)}).");
        return 0;
    }

    /// <summary>This executable's version, with the commit when the build recorded one.</summary>
    internal static string ToolVersion
        => typeof(TranscribeCommand).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(TranscribeCommand).Assembly.GetName().Version?.ToString()
            ?? "unknown";

    /// <summary>
    /// Prints the tool version and the native library it loads.
    /// </summary>
    /// <remarks>
    /// Two numbers, because they answer different questions and can disagree: the
    /// package the user installed and the native library it found on the machine.
    /// A missing native library is reported as a sentence here rather than as the
    /// resolver's exception: <c>--version</c> is exactly the command someone runs
    /// when nothing works.
    /// </remarks>
    private static void WriteVersion(TextWriter stdout)
    {
        stdout.WriteLine($"{ToolName} {ToolVersion}");

        try
        {
            string version = Backends.Version;
            string commit = Backends.VersionCommit;
            string commitSuffix = string.IsNullOrEmpty(commit) ? string.Empty : $" ({commit})";
            stdout.WriteLine(string.IsNullOrEmpty(version)
                ? "transcribe.cpp: version not reported by the library"
                : $"transcribe.cpp {version}{commitSuffix}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            stdout.WriteLine(
                "transcribe.cpp: native library not found; add the TranscribeCppSharp.Native "
                + $"package for this platform (see '{ToolName} --help')");
        }
    }

    /// <summary>
    /// Prints what upstream's pinned catalog adds to what the manifest already said.
    /// </summary>
    /// <remarks>
    /// Its own section rather than more lines in <c>ModelStore.Info</c>, because
    /// the wrapper has no access to the catalog — it is embedded in this executable
    /// alone, deliberately, so the library never carries data only the two front
    /// ends display. Everything below is transcribe.cpp's own record: their
    /// published quantizations, their capability flags, their measurement. This
    /// project measures none of it, so the section says whose it is.
    /// <para>
    /// Nothing is printed when upstream has no record for the alias, and no
    /// placeholder stands in for one: an absent record is an absent record.
    /// </para>
    /// </remarks>
    private static void PrintUpstreamCatalog(string alias, TextWriter stdout)
    {
        UpstreamCatalog.Record? record = UpstreamCatalog.Read(alias);
        if (record is null)
        {
            return;
        }

        bool wroteHeader = false;
        WriteUpstreamQuantizations(record, stdout, ref wroteHeader);
        WriteUpstreamCapabilities(record, stdout, ref wroteHeader);
        WriteUpstreamAccuracy(alias, record, stdout, ref wroteHeader);
    }

    /// <summary>Writes upstream's published quantizations, when it has any.</summary>
    private static void WriteUpstreamQuantizations(
        UpstreamCatalog.Record record,
        TextWriter stdout,
        ref bool wroteHeader)
    {
        if (record.Downloads is { Count: > 0 } downloads)
        {
            WriteUpstreamLine(
                stdout,
                ref wroteHeader,
                "quantizations",
                string.Join(" \u00b7 ", downloads.Select(d => $"{d.Quant} {ModelSizeFormat.Format(d.SizeBytes)}")));
        }
    }

    /// <summary>Writes upstream's capability flags, when it lists supported ones.</summary>
    private static void WriteUpstreamCapabilities(
        UpstreamCatalog.Record record,
        TextWriter stdout,
        ref bool wroteHeader)
    {
        if (record.Capabilities is not { } caps)
        {
            return;
        }

        List<string> supported = caps.Where(kv => kv.Value.Supported).Select(kv => kv.Key).ToList();
        if (supported.Count == 0)
        {
            return;
        }

        bool anyVerified = caps.Any(kv => kv.Value.Supported && kv.Value.Verified);
        WriteUpstreamLine(
            stdout,
            ref wroteHeader,
            "capabilities",
            string.Join(", ", supported) + (anyVerified ? string.Empty : " (unverified upstream)"));
    }

    /// <summary>Writes the headline benchmark, matched to the quantization the manifest pins.</summary>
    private static void WriteUpstreamAccuracy(
        string alias,
        UpstreamCatalog.Record record,
        TextWriter stdout,
        ref bool wroteHeader)
    {
        UpstreamCatalog.Headline? headline = record.HeadlineBenchmark;
        if (headline is null)
        {
            return;
        }

        // The headline dataset, and the quantization this manifest pins — the one
        // the reader would actually download. Falling back to any quantization
        // rather than reporting nothing: upstream measures several, and the row
        // still says which one it is.
        UpstreamCatalog.Accuracy? row = FindHeadlineRow(alias, record, headline);

        // The headline is an error rate (WER/CER/DER) for a recognizer and an
        // accuracy for a language model; both are shown, each with its metric.
        string? figure = HeadlineFigure(row);
        if (row is null || figure is null)
        {
            return;
        }

        string provenance = row.MeasurementProvenance ?? "engine build not recorded upstream";
        WriteUpstreamLine(
            stdout,
            ref wroteHeader,
            "accuracy",
            $"{row.Metric?.ToUpperInvariant()} {figure} on {headline.Dataset} {headline.Split}, "
                + $"{headline.Language}, {row.Quant} \u2014 {provenance}");
    }

    /// <summary>The benchmark row for the headline, preferring the pinned quantization.</summary>
    private static UpstreamCatalog.Accuracy? FindHeadlineRow(
        string alias,
        UpstreamCatalog.Record record,
        UpstreamCatalog.Headline headline)
    {
        List<UpstreamCatalog.Accuracy> rows = record.AccuracyBenchmarks ?? new List<UpstreamCatalog.Accuracy>();
        return rows.FirstOrDefault(a => Same(a, headline) && a.Quant == PinnedQuant(alias))
            ?? rows.FirstOrDefault(a => Same(a, headline));
    }

    /// <summary>The headline figure, as an error rate when upstream reports one.</summary>
    private static string? HeadlineFigure(UpstreamCatalog.Accuracy? row)
    {
        if (row?.ErrPct is { } err)
        {
            return $"{err:0.##} %";
        }

        return row?.AccPct is { } acc ? $"{acc:0.##} %" : null;
    }

    /// <summary>
    /// Writes one upstream line, printing the section header before the first
    /// non-empty one.
    /// </summary>
    private static void WriteUpstreamLine(TextWriter stdout, ref bool wroteHeader, string label, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        if (!wroteHeader)
        {
            stdout.WriteLine();
            stdout.WriteLine("upstream catalog (transcribe.cpp, their measurements):");
            wroteHeader = true;
        }

        stdout.WriteLine($"    {label,-14}: {value}");
    }

    private static bool Same(UpstreamCatalog.Accuracy a, UpstreamCatalog.Headline h)
        => string.Equals(a.Dataset, h.Dataset, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Language, h.Language, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Metric, h.Metric, StringComparison.OrdinalIgnoreCase);

    private static string? PinnedQuant(string alias) => ModelStore.Find(alias)?.Quant;

    /// <summary>
    /// Runs one command. Returns the process exit code: 0 on success, 1 on a
    /// reported error (a message on stderr, never a stack trace).
    /// </summary>
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            return RunCore(args, stdout, stderr);
        }
        catch (Exception ex)
        {
            // The documented contract is a message on stderr and exit code 1, not
            // a .NET stack trace. Everything with a useful message is caught where
            // it can be explained; this is the last line of defence for the paths
            // that were not (a corrupt model reaching Model.Load, a backend that
            // fails to initialise, and so on).
            stderr.WriteLine(ex is TranscribeException or IOException or UnauthorizedAccessException
                ? ex.Message
                : $"{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int RunCore(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (TryRunImmediateCommand(args, stdout, stderr, out int immediateCode))
        {
            return immediateCode;
        }

        if (!CliOptions.TryParse(args, out CliOptions? options, out string? parseError))
        {
            stderr.WriteLine(parseError);
            return 1;
        }

        // Everything that can be checked without a model is checked before the
        // model is resolved: the input file and its flags (CliOptions), then the
        // compute choice. A mistyped path, a bad option or an unavailable forced
        // backend must not cost a 600+ MB download to find out.
        Backends.InitDefault();

        var devices = Backends.EnumerateDevices();
        DeviceChoice? choice = DeviceSelection.Resolve(devices, options.Backend, options.DeviceIndex, out var deviceError);
        if (choice is null)
        {
            stderr.WriteLine(deviceError);
            return 1;
        }

        if (!TryCheckCompute(devices, options, choice, stderr))
        {
            return 1;
        }

        string? modelPath = ResolveModelPath(options, stderr);
        if (modelPath is null)
        {
            return 1;
        }

        PcmSource? pcmSource = OpenAudio(options.AudioPath, stderr);
        if (pcmSource is null)
        {
            return 1;
        }

        // The audio is read one window at a time and never held whole: an hour
        // is 219 MiB as a single float[], and none of it is needed at once. The
        // source owns a temporary file when ffmpeg decoded the input, so it has
        // to outlive the loop below.
        using (pcmSource)
        {
            return RunWithAudio(stdout, stderr, options, modelPath, choice, pcmSource);
        }
    }

    /// <summary>
    /// Runs the commands answered before the options are parsed: version, doctor,
    /// the model catalog and the device list. Returns true when one ran, with its
    /// exit code.
    /// </summary>
    private static bool TryRunImmediateCommand(string[] args, TextWriter stdout, TextWriter stderr, out int exitCode)
    {
        // Local dictation history comes first: it needs no model, no network and
        // no native library, and must work even when one of those is unavailable.
        if (args.Length > 0 && args[0] == "history")
        {
            exitCode = HistoryCommand.Run(args[1..], stdout, stderr);
            return true;
        }

        // --version comes next, because it must work even when the native library
        // is missing or a backend fails to initialise: a bug report needs both
        // versions.
        if (Has(args, "--version"))
        {
            WriteVersion(stdout);
            exitCode = 0;
            return true;
        }

        if (Has(args, "--doctor"))
        {
            exitCode = Doctor.Run(
                stdout,
                stderr,
                json: Has(args, "--json"),
                verifyCache: Has(args, "--verify-cache"));
            return true;
        }

        // Flags answered without touching the model or the network.
        if (Has(args, "--list-models"))
        {
            ModelStore.List(stdout);
            exitCode = 0;
            return true;
        }

        if (Has(args, "--model-info"))
        {
            exitCode = PrintModelInfo(args, stdout, stderr);
            return true;
        }

        if (Has(args, "--cache-size"))
        {
            PrintCacheSize(stdout);
            exitCode = 0;
            return true;
        }

        if (Has(args, "--remove-model"))
        {
            string alias = CliOptions.ValueAfter(args, "--remove-model") ?? string.Empty;
            exitCode = RemoveCachedModel(alias, stdout, stderr);
            return true;
        }

        if (Has(args, "--list-devices"))
        {
            // Needs the backends registered, so it cannot be answered from the
            // manifest like --list-models. Handled before any model resolution so
            // it never triggers a download.
            Backends.InitDefault();
            stdout.WriteLine(DeviceSelection.FormatDevices(Backends.EnumerateDevices()));
            exitCode = 0;
            return true;
        }

        if (args.Length == 0 || Has(args, "--help") || Has(args, "-h"))
        {
            stdout.WriteLine(HelpText);
            exitCode = args.Length == 0 ? 1 : 0;
            return true;
        }

        exitCode = 0;
        return false;
    }

    /// <summary>Prints one alias' manifest entry, then what upstream's catalog adds.</summary>
    private static int PrintModelInfo(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string alias = CliOptions.ValueAfter(args, "--model-info") ?? string.Empty;
        if (!ModelStore.Info(alias, stdout, stderr))
        {
            return 1;
        }

        PrintUpstreamCatalog(alias, stdout);
        return 0;
    }

    /// <summary>
    /// Rejects a forced backend this build or machine does not have, rather than
    /// silently landing on another one.
    /// </summary>
    private static bool TryCheckCompute(
        IReadOnlyList<BackendDevice> devices,
        CliOptions options,
        DeviceChoice choice,
        TextWriter stderr)
    {
        // A forced backend that this build/machine does not have fails here rather
        // than silently landing on another one: the upstream returns ERR_BACKEND, and
        // quietly using the CPU would misreport what actually ran.
        if (choice.Device is not null
            || options.Backend == BackendRequest.BackendAuto
            || Backends.BackendAvailable(options.Backend))
        {
            return true;
        }

        stderr.WriteLine($"--backend {options.BackendName} is not available in this build or on this machine.");
        stderr.WriteLine(devices.Count == 0 ? "No compute device is registered." : DeviceSelection.FormatDevices(devices));
        return false;
    }

    /// <summary>Resolves the model, reporting a download or checksum failure.</summary>
    private static string? ResolveModelPath(CliOptions options, TextWriter stderr)
    {
        try
        {
            return ModelStore.Resolve(options.ModelSpec, options.Quant, stderr);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            // Unknown alias/spec, download failure, checksum mismatch: report and stop.
            stderr.WriteLine(ex.Message);
            return null;
        }
    }

    /// <summary>Opens the input, reporting an undecodable file or a missing ffmpeg.</summary>
    private static PcmSource? OpenAudio(string audioPath, TextWriter stderr)
    {
        try
        {
            return AudioLoader.Open(audioPath);
        }
        catch (Exception ex) when (ex is AudioLoadException or IOException or UnauthorizedAccessException)
        {
            // A file that is neither a readable WAV nor decodable by ffmpeg, or
            // no ffmpeg at all: one line, not a .NET stack trace.
            stderr.WriteLine(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Runs a model that does not serve ASR, through the session its role names.
    /// The audio is read whole (these roles are offline and have no windowing
    /// contract); the ASR path is the one that streams windows.
    /// </summary>
    private static int RunNonAsrRole(
        RunContext ctx,
        Model model,
        string modelLabel,
        TranscribeRole roles)
    {
        if (ctx.Options.Format is TranscriptFormat.Vtt or TranscriptFormat.Html
            or TranscriptFormat.Srt or TranscriptFormat.Ass)
        {
            ctx.Stderr.WriteLine($"--format {FormatName(ctx.Options.Format)} applies to a transcription (ASR) model; "
                + $"this model serves {DescribeRoles(roles)}. Use --format plain or json.");
            return 1;
        }

        if (roles.HasFlag(TranscribeRole.Diarize))
        {
            return RunDiarize(ctx.Stdout, ctx.Stderr, ctx.Options, model, modelLabel, ctx.Audio, ctx.TotalSamples);
        }

        if (roles.HasFlag(TranscribeRole.Langid))
        {
            return RunLangId(ctx.Stdout, ctx.Stderr, ctx.Options, model, modelLabel, ctx.Audio, ctx.TotalSamples);
        }

        if (roles.HasFlag(TranscribeRole.Vad))
        {
            return RunVad(ctx.Stdout, ctx.Stderr, ctx.Options, model, modelLabel, ctx.Audio, ctx.TotalSamples);
        }

        ctx.Stderr.WriteLine($"model {modelLabel} serves no role this tool can run (roles: {DescribeRoles(roles)}).");
        return 1;
    }

    private static int RunDiarize(
        TextWriter stdout, TextWriter stderr, CliOptions options, Model model,
        string modelLabel, PcmSource pcmSource, long totalSamples)
    {
        using var session = model.CreateDiarizeSession();
        var info = model.GetDiarizeInfo();
        double audioSec = totalSamples / (double)WindowPlanner.SampleRate;
        stdout.WriteLine($"diarize: {info.SampleRate} Hz, up to {info.MaxSpeakers} speakers");

        float[] pcm = ReadWhole(pcmSource, totalSamples);
        var sw = Stopwatch.StartNew();
        IReadOnlyList<SpeakerSegmentResult> segments;
        try
        {
            segments = session.Run(pcm);
        }
        catch (TranscribeException ex)
        {
            stderr.WriteLine($"diarization failed: {ex.Message}");
            return 1;
        }

        sw.Stop();

        stdout.WriteLine($"\n=== diarization === ({segments.Count} speaker segments)");
        foreach (var s in segments)
        {
            stdout.WriteLine($"[{Fmt.Ts(s.Start.TotalMilliseconds)} -> {Fmt.Ts(s.End.TotalMilliseconds)}] Speaker {s.SpeakerId}");
        }

        WriteRoleReport(options, stdout, w => RoleReportWriter.WriteDiarize(
            w, options.Format, options.AudioPath, modelLabel, TimeSpan.FromSeconds(audioSec), segments, DateTime.Now));

        stdout.WriteLine($"\n  total : {Fmt.Dur(sw.Elapsed.TotalSeconds)} for {Fmt.Dur(audioSec)} audio");
        return 0;
    }

    private static int RunLangId(
        TextWriter stdout, TextWriter stderr, CliOptions options, Model model,
        string modelLabel, PcmSource pcmSource, long totalSamples)
    {
        using var session = model.CreateLangIdSession();
        var info = model.GetLangIdInfo();

        // The model has a maximum clip; identify from the head of the audio when
        // the file is longer, and say so.
        long maxSamples = info.MaxAudioMs > 0 ? (long)info.MaxAudioMs * WindowPlanner.SampleRate / 1000 : totalSamples;
        long usedSamples = Math.Min(totalSamples, maxSamples);
        stdout.WriteLine($"langid: {info.LabelCount} labels, clip up to {info.MaxAudioMs / 1000.0:0.0}s");
        if (usedSamples < totalSamples)
        {
            stdout.WriteLine($"        using the first {Fmt.Dur(usedSamples / (double)WindowPlanner.SampleRate)} of the audio");
        }

        float[] pcm = pcmSource.ReadWindow(0, (int)usedSamples);
        LangIdSession.LangIdResult result;
        try
        {
            result = session.Run(pcm, p => WithAllowedLanguages(p, options.Allowed));
        }
        catch (TranscribeException ex)
        {
            stderr.WriteLine($"language identification failed: {ex.Message}");
            return 1;
        }

        // Unrestricted, the model ranks every label (107 for VoxLingua107); the
        // console shows the head of that list, the report carries it all.
        const int consoleTop = 5;
        stdout.WriteLine($"\n=== language identification === ({result.Candidates.Count} candidates)");
        foreach (var c in result.Candidates.Take(consoleTop))
        {
            stdout.WriteLine($"  {c.Code,-8} {c.Probability:0.000}  {c.Name}");
        }

        if (result.Candidates.Count > consoleTop)
        {
            stdout.WriteLine($"  … {result.Candidates.Count - consoleTop} more (see --out for the full list)");
        }

        stdout.WriteLine($"  allowed mass: {result.AllowedMass:0.000}");

        WriteRoleReport(options, stdout, w => RoleReportWriter.WriteLangId(
            w, options.Format, options.AudioPath, modelLabel,
            TimeSpan.FromSeconds(usedSamples / (double)WindowPlanner.SampleRate), result, DateTime.Now));

        return 0;
    }

    private static int RunVad(
        TextWriter stdout, TextWriter stderr, CliOptions options, Model model,
        string modelLabel, PcmSource pcmSource, long totalSamples)
    {
        using var session = model.CreateVadSession();
        var info = model.GetVadInfo();
        double audioSec = totalSamples / (double)WindowPlanner.SampleRate;
        stdout.WriteLine($"vad: {info.SampleRate} Hz, frame {info.FrameSamples} samples ({info.FrameSamples * 1000.0 / info.SampleRate:0} ms)");
        stdout.WriteLine($"      {Fmt.Dur(audioSec)} of audio, scored in {options.ChunkSeconds}s windows");

        var sw = Stopwatch.StartNew();
        VadWindowing.VadRunResult result;
        try
        {
            // Silero VAD is chunked-unbounded upstream, so the file is scored one
            // window at a time and the intervals merged, rather than held whole.
            result = VadWindowing.Run(session, pcmSource, options.ChunkSeconds);
        }
        catch (TranscribeException ex)
        {
            stderr.WriteLine($"voice activity detection failed: {ex.Message}");
            return 1;
        }

        sw.Stop();

        stdout.WriteLine($"\n=== speech activity === ({result.Segments.Count} segments, {result.FrameCount} frames)");
        foreach (var s in result.Segments)
        {
            double start = s.StartSample * 1000.0 / info.SampleRate;
            double end = s.EndSample * 1000.0 / info.SampleRate;
            stdout.WriteLine($"[{Fmt.Ts(start)} -> {Fmt.Ts(end)}] speech");
        }

        WriteRoleReport(options, stdout, w => RoleReportWriter.WriteVad(
            w, options.Format,
            new RoleReportWriter.VadRun(
                options.AudioPath, modelLabel, TimeSpan.FromSeconds(audioSec),
                result.Segments, result.FrameCount, info.SampleRate),
            DateTime.Now));

        stdout.WriteLine($"\n  total : {Fmt.Dur(sw.Elapsed.TotalSeconds)} for {Fmt.Dur(audioSec)} audio");
        return 0;
    }

    private static void WithAllowedLanguages(LangIdParamsBuilder p, string[]? allowed)
    {
        if (allowed is { Length: > 0 })
        {
            p.WithAllowed(allowed);
        }
    }

    /// <summary>Writes the role report to --out, reusing the console writer when there is none.</summary>
    private static void WriteRoleReport(CliOptions options, TextWriter stdout, Action<TextWriter> write)
    {
        if (options.OutPath is null)
        {
            return;
        }

        using StreamWriter outFile = OpenOutput(options.OutPath)!;
        write(outFile);
        stdout.WriteLine($"\nreport written to: {options.OutPath} ({FormatName(options.Format)})");
    }

    private static float[] ReadWhole(PcmSource source, long totalSamples)
        => source.ReadWindow(0, (int)totalSamples);

    private static string DescribeRoles(TranscribeRole roles)
    {
        if (roles == TranscribeRole.None)
        {
            return "none";
        }

        var names = new List<string>();
        if (roles.HasFlag(TranscribeRole.Asr))
        {
            names.Add("asr");
        }

        if (roles.HasFlag(TranscribeRole.Diarize))
        {
            names.Add("diarize");
        }

        if (roles.HasFlag(TranscribeRole.Langid))
        {
            names.Add("langid");
        }

        if (roles.HasFlag(TranscribeRole.Vad))
        {
            names.Add("vad");
        }

        if (roles.HasFlag(TranscribeRole.Turn))
        {
            names.Add("turn");
        }

        return string.Join(",", names);
    }

    /// <summary>The --format spelling, as accepted and as echoed back.</summary>
    internal static string FormatName(TranscriptFormat format) => format switch
    {
        TranscriptFormat.Vtt => "vtt",
        TranscriptFormat.Json => "json",
        TranscriptFormat.Html => "html",
        TranscriptFormat.Srt => "srt",
        TranscriptFormat.Ass => "ass",
        _ => "plain",
    };

    private static StreamWriter? OpenOutput(string? path)
        => path is null
            ? null
            : new StreamWriter(path, append: false, new UTF8Encoding(false)) { AutoFlush = true };

    private static bool Has(string[] args, string name)
        => args.Any(arg => string.Equals(arg, name, StringComparison.Ordinal));

    // Reports the backend the model ACTUALLY landed on (transcribe_model_backend
    // plus the resolved device), not the one that was requested, so "GPU active"
    // is a fact on screen and not an assumption. When the default auto selection
    // ends up on the CPU, that is spelled out: it means no GPU initialized here.
    internal static string DescribeCompute(DeviceChoice choice, Model model)
    {
        string actual = string.IsNullOrEmpty(model.Backend) ? "unknown" : model.Backend;
        BackendDevice? device = model.Device;
        string where = device is null ? string.Empty : $" on {DeviceSelection.Describe(device)}";
        // Only for an automatic choice: an explicit --device 2 (the CPU) is what
        // the user asked for and must not be reported as a fallback.
        string note = choice.Device is null
            && choice.Backend == BackendRequest.BackendAuto
            && string.Equals(device?.Kind, "cpu", StringComparison.OrdinalIgnoreCase)
                ? " (no GPU initialized, CPU fallback)"
                : string.Empty;

        return $"{actual}{where} [requested: {choice.Request}]{note}";
    }
}
