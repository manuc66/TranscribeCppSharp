// Parsing and validation of the command line, kept free of native calls, of the
// network and of model resolution so every rule can be unit tested on any
// machine (CI has no GPU and no model).
//
// The parsed result is the single source of truth for the rest of the run: the
// flags are read once here instead of being re-scanned while transcribing.

using System.Diagnostics.CodeAnalysis;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;

namespace TranscribeCppSharp.Cli;

/// <summary>Transcript file format selected by --format.</summary>
internal enum TranscriptFormat
{
    /// <summary>Header comments + timestamped lines (the default).</summary>
    Plain,

    /// <summary>WebVTT cues, each with a speaker cue.</summary>
    Vtt,

    /// <summary>Whisper-style JSON: language, full text, segments.</summary>
    Json,

    /// <summary>Standalone HTML: numbered paragraphs, timestamps, speakers.</summary>
    Html,

    /// <summary>SubRip subtitles: numbered cues, <c>HH:MM:SS,mmm</c>.</summary>
    Srt,

    /// <summary>Advanced SubStation Alpha: one script with a Default style.</summary>
    Ass,
}

/// <summary>One transcript line, with its position on the original timeline.</summary>
internal readonly record struct TranscriptLine(double StartMs, double EndMs, int Speaker, string Text);

/// <summary>Every option of one run, validated. See <see cref="TryParse"/>.</summary>
internal sealed record CliOptions
{
    /// <summary>Default model alias: the diarization model (see --list-models).</summary>
    internal const string DefaultModel = "moss-transcribe-diarize";

    /// <summary>Default decoder language, overridable with --lang.</summary>
    internal const string DefaultLanguage = "en";

    /// <summary>Default window length in seconds, overridable with --chunk.</summary>
    internal const int DefaultChunkSeconds = 300;

    /// <summary>Absolute path of the input audio.</summary>
    internal required string AudioPath { get; init; }

    /// <summary>Model as given: a file path, a curated alias or a HuggingFace spec.</summary>
    internal required string ModelSpec { get; init; }

    /// <summary>--quant, or null for the alias' own quantization.</summary>
    internal string? Quant { get; init; }

    internal string Language { get; init; } = DefaultLanguage;

    internal int ChunkSeconds { get; init; } = DefaultChunkSeconds;

    /// <summary>--no-diarize turns attribution off; otherwise it is requested.</summary>
    internal DiarizeMode Diarize { get; init; } = DiarizeMode.DiarizeModeOn;

    /// <summary>--transcript-style, or null when the flag is not given.</summary>
    internal TranscriptStyle? TranscriptStyle { get; init; }

    /// <summary>
    /// --vad: a VAD model used to skip non-speech before transcription, as given
    /// (path, alias or HuggingFace spec). Null means the whole file is windowed.
    /// </summary>
    internal string? VadSpec { get; init; }

    /// <summary>Absolute path of the --out file, or null to print only.</summary>
    internal string? OutPath { get; init; }

    internal TranscriptFormat Format { get; init; } = TranscriptFormat.Plain;

    /// <summary>
    /// --allowed: language codes a language-identification model may answer with,
    /// or null to let it rank every label. Ignored by the other roles.
    /// </summary>
    internal string[]? Allowed { get; init; }

    internal BackendRequest Backend { get; init; } = BackendRequest.BackendAuto;

    /// <summary>--backend as typed, for the error messages.</summary>
    internal string BackendName { get; init; } = "auto";

    /// <summary>--device index, or null to let the backend choose.</summary>
    internal int? DeviceIndex { get; init; }

    internal bool WritesFile => OutPath is not null;

    /// <summary>
    /// Parses the arguments. <paramref name="args"/> must not contain the flags
    /// handled before parsing (--help, --list-models, --model-info,
    /// --list-devices).
    /// </summary>
    internal static bool TryParse(string[] args, [NotNullWhen(true)] out CliOptions? options, out string? error)
    {
        options = null;
        var pending = new PendingArguments();

        for (int i = 0; i < args.Length; i++)
        {
            if (!TryTakeArgument(args, ref i, pending, out error))
            {
                return false;
            }
        }

        return TryBuild(pending, out options, out error);
    }

    /// <summary>Reads the argument at <paramref name="i"/>, consuming its value when it has one.</summary>
    private static bool TryTakeArgument(string[] args, ref int i, PendingArguments pending, out string? error)
    {
        bool? valueTaken = TryTakeValueArgument(args, ref i, pending, out error);
        if (valueTaken is not null)
        {
            return valueTaken.Value;
        }

        return TryTakeOtherArgument(args, ref i, pending, out error);
    }

    /// <summary>
    /// Takes the flag and the value that follows it; null when <c>args[i]</c> is
    /// not one of the flags that take a value.
    /// </summary>
    private static bool? TryTakeValueArgument(string[] args, ref int i, PendingArguments pending, out string? error)
    {
        error = null;

        switch (args[i])
        {
            case "--model":
                return TakeValue(args, ref i, args[i], out pending.model, out error);
            case "--quant":
                return TakeValue(args, ref i, args[i], out pending.quant, out error);
            case "--lang":
                return TakeValue(args, ref i, args[i], out pending.languageArg, out error);
            case "--transcript-style":
                return TakeValue(args, ref i, args[i], out pending.transcriptStyleArg, out error);
            case "--chunk":
                return TakeValue(args, ref i, args[i], out pending.chunkArg, out error);
            case "--out":
                return TakeValue(args, ref i, args[i], out pending.outArg, out error);
            case "--format":
                return TakeValue(args, ref i, args[i], out pending.formatArg, out error);
            case "--allowed":
                return TakeValue(args, ref i, args[i], out pending.allowedArg, out error);
            case "--backend":
                return TakeValue(args, ref i, args[i], out pending.backendArg, out error);
            case "--device":
                return TakeValue(args, ref i, args[i], out pending.deviceArg, out error);
            case "--vad":
                return TakeValue(args, ref i, args[i], out pending.vadArg, out error);
            default:
                return null;
        }
    }

    /// <summary>Takes the flags that carry no value, and records a positional argument.</summary>
    private static bool TryTakeOtherArgument(string[] args, ref int i, PendingArguments pending, out string? error)
    {
        error = null;

        switch (args[i])
        {
            case "--no-diarize":
                pending.noDiarize = true;
                return true;
            case "--help" or "-h" or "--version" or "--list-models" or "--list-devices"
                or "--cache-size" or "--doctor" or "--json" or "--verify-cache":
                // Answered before parsing; accepted here so a stray one is
                // never reported as an unknown option.
                return true;
            case "--model-info":
            case "--remove-model":
                // Also answered before parsing, but they take a value that
                // must not be mistaken for a positional argument.
                return TakeValue(args, ref i, args[i], out _, out error);
            default:
                return AddPositional(args[i], pending, out error);
        }
    }

    /// <summary>Records a positional argument; an unknown flag is reported instead.</summary>
    private static bool AddPositional(string argument, PendingArguments pending, out string? error)
    {
        if (argument.Length > 1 && argument[0] == '-')
        {
            // An unknown flag used to be ignored, so a typo silently ran with a
            // different setting (e.g. --formt json wrote the plain format). It is
            // reported instead.
            error = $"unknown option: {argument} (see '{TranscribeCommand.ToolName} --help').";
            return false;
        }

        pending.positional.Add(argument);
        error = null;
        return true;
    }

    /// <summary>
    /// Validates what was read, in the order the flags are documented, and builds
    /// the options.
    /// </summary>
    private static bool TryBuild(PendingArguments pending, [NotNullWhen(true)] out CliOptions? options, out string? error)
    {
        options = null;

        if (!TryResolveInput(pending, out string audioPath, out error))
        {
            return false;
        }

        if (!TryParseFormat(pending.formatArg, out TranscriptFormat format, out error))
        {
            return false;
        }

        if (!TryResolveCompute(
            pending.backendArg, pending.deviceArg, out BackendRequest backend, out int? deviceIndex, out error))
        {
            return false;
        }

        if (!TryParseChunk(pending.chunkArg, out int chunkSeconds, out error))
        {
            return false;
        }

        if (!TryParseLanguage(pending.languageArg, out string language, out error))
        {
            return false;
        }

        if (!TryParseTranscriptStyle(pending.transcriptStyleArg, out TranscribeCppSharp.Interop.TranscriptStyle? transcriptStyle, out error))
        {
            return false;
        }

        if (!TryParseAllowed(pending.allowedArg, out string[]? allowedCodes, out error))
        {
            return false;
        }

        if (!TryResolveOutput(pending.outArg, out string? outFile, out error))
        {
            return false;
        }

        options = new CliOptions
        {
            AudioPath = audioPath,
            ModelSpec = pending.model ?? (pending.positional.Count > 1 ? pending.positional[1] : DefaultModel),
            Quant = pending.quant,
            Language = language,
            ChunkSeconds = chunkSeconds,
            Diarize = pending.noDiarize ? DiarizeMode.DiarizeModeOff : DiarizeMode.DiarizeModeOn,
            TranscriptStyle = transcriptStyle,
            VadSpec = string.IsNullOrWhiteSpace(pending.vadArg) ? null : pending.vadArg,
            OutPath = outFile,
            Format = format,
            Allowed = allowedCodes,
            Backend = backend,
            BackendName = DeviceSelection.Name(backend),
            DeviceIndex = deviceIndex,
        };

        return true;
    }

    /// <summary>Checks the positional arguments and the input file.</summary>
    private static bool TryResolveInput(PendingArguments pending, out string audioPath, out string? error)
    {
        audioPath = string.Empty;

        if (pending.positional.Count == 0)
        {
            error = $"no audio file given (see '{TranscribeCommand.ToolName} --help').";
            return false;
        }

        if (pending.positional.Count > 2)
        {
            error = $"unexpected argument: {pending.positional[2]} (the usage is <audio> [model] [options], "
                + $"see '{TranscribeCommand.ToolName} --help').";
            return false;
        }

        audioPath = Path.GetFullPath(pending.positional[0]);
        return TryCheckInput(audioPath, out error);
    }

    /// <summary>Resolves --backend and --device, which name one compute device.</summary>
    private static bool TryResolveCompute(
        string? backendName,
        string? device,
        out BackendRequest backend,
        out int? deviceIndex,
        out string? error)
    {
        if (!DeviceSelection.TryParseBackend(backendName, out backend, out var backendError))
        {
            deviceIndex = null;
            error = backendError;
            return false;
        }

        return TryParseDevice(device, out deviceIndex, out error);
    }

    /// <summary>Resolves --out, rejecting a directory that does not exist.</summary>
    private static bool TryResolveOutput(string? outPath, out string? outFile, out string? error)
    {
        error = null;
        outFile = outPath is null ? null : Path.GetFullPath(outPath);
        if (outFile is not null && !Directory.Exists(Path.GetDirectoryName(outFile)!))
        {
            // Checked here, not when the file is opened: this is the last thing
            // that can be checked before the model is downloaded.
            error = $"--out: no such directory: {Path.GetDirectoryName(outFile)}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// The value that follows a flag, or null when there is none. Used for the
    /// flags answered before parsing (--model-info); the flags handled by
    /// <see cref="TryParse"/> consume their value as they walk the arguments.
    /// </summary>
    internal static string? ValueAfter(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal)
                && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>Reads the value that follows a flag, if there is one.</summary>
    private static bool TakeValue(string[] args, ref int i, string name, out string? value, out string? error)
    {
        error = null;
        // A value starting with "--" is the next flag, not a value: a missing
        // value is reported instead of silently ignored.
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = null;
            error = $"missing value for {name}.";
            return false;
        }

        value = args[++i];
        return true;
    }

    private static bool TryParseFormat(string? name, out TranscriptFormat format, out string? error)
    {
        format = TranscriptFormat.Plain;
        error = null;

        switch (name)
        {
            case null or "plain":
                return true;
            case "vtt":
                format = TranscriptFormat.Vtt;
                return true;
            case "json":
                format = TranscriptFormat.Json;
                return true;
            case "html":
                format = TranscriptFormat.Html;
                return true;
            case "srt":
                format = TranscriptFormat.Srt;
                return true;
            case "ass":
                format = TranscriptFormat.Ass;
                return true;
            default:
                error = $"unknown --format: {name} (expected plain, vtt, json, html, srt or ass)";
                return false;
        }
    }

    private static bool TryParseTranscriptStyle(
        string? name,
        out TranscribeCppSharp.Interop.TranscriptStyle? style,
        out string? error)
    {
        style = null;
        error = null;

        switch (name)
        {
            case null:
                return true;
            case "default":
                style = TranscribeCppSharp.Interop.TranscriptStyle.TranscriptStyleDefault;
                return true;
            case "verbatim":
                style = TranscribeCppSharp.Interop.TranscriptStyle.TranscriptStyleVerbatim;
                return true;
            case "clean":
                style = TranscribeCppSharp.Interop.TranscriptStyle.TranscriptStyleClean;
                return true;
            default:
                error = $"unknown --transcript-style: {name} (expected default, verbatim or clean)";
                return false;
        }
    }

    private static bool TryParseDevice(string? name, out int? index, out string? error)
    {
        index = null;
        error = null;

        if (name is null)
        {
            return true;
        }

        if (!int.TryParse(name, out int parsed) || parsed < 0)
        {
            error = $"invalid --device: '{name}' (expected a non-negative index from --list-devices)";
            return false;
        }

        index = parsed;
        return true;
    }

    private static bool TryParseChunk(string? name, out int seconds, out string? error)
    {
        seconds = DefaultChunkSeconds;
        error = null;

        if (name is null)
        {
            return true;
        }

        if (!int.TryParse(name, out int parsed) || parsed < 1)
        {
            // A silent fallback to the default would leave the user believing
            // they had set the window.
            error = $"invalid --chunk: '{name}' (expected a whole number of seconds, {DefaultChunkSeconds} by default)";
            return false;
        }

        if (parsed <= WindowPlanner.OverlapMs / 1000)
        {
            // Long audio is split with a 1 s overlap, so a window of 1 s could
            // never advance: rejected here instead of looping forever.
            error = $"invalid --chunk: {parsed}s is not longer than the {WindowPlanner.OverlapMs / 1000}s overlap "
                + $"between two windows (use {WindowPlanner.OverlapMs / 1000 + 1} or more).";
            return false;
        }

        seconds = parsed;
        return true;
    }

    private static bool TryParseLanguage(string? name, out string language, out string? error)
    {
        language = DefaultLanguage;
        error = null;

        if (name is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            error = $"invalid --lang: '{name}' (expected a language code, e.g. en, fr, de)";
            return false;
        }

        language = name;
        return true;
    }

    /// <summary>
    /// Parses --allowed (a comma-separated list of language codes) for the langid
    /// role. A missing or empty entry is reported rather than silently dropped.
    /// </summary>
    private static bool TryParseAllowed(string? name, out string[]? codes, out string? error)
    {
        codes = null;
        error = null;

        if (name is null)
        {
            return true;
        }

        string[] parts = name.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(string.IsNullOrEmpty))
        {
            error = $"invalid --allowed: '{name}' (expected a comma-separated list of language codes, e.g. en,fr,de)";
            return false;
        }

        codes = parts;
        return true;
    }

    private static bool TryCheckInput(string path, out string? error)    {
        error = null;

        if (Directory.Exists(path))
        {
            error = $"not a file: {path} (a directory was given; the CLI transcribes one file per run)";
            return false;
        }

        if (!File.Exists(path))
        {
            error = $"no such file: {path}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// What the command line held, as it was read. A mutable buffer rather than a
    /// dozen out parameters: the flags are collected in one pass and validated
    /// once the whole line has been seen.
    /// </summary>
    private sealed class PendingArguments
    {
        internal string? model;
        internal string? quant;
        internal string? languageArg;
        internal string? transcriptStyleArg;
        internal string? chunkArg;
        internal string? outArg;
        internal string? formatArg;
        internal string? allowedArg;
        internal string? backendArg;
        internal string? deviceArg;
        internal string? vadArg;
        internal bool noDiarize;
        internal List<string> positional = [];
    }
}
