namespace TranscribeCppSharp.Server;

using System.Globalization;

/// <summary>
/// What the server was started with. Parsed from the command line, with the API
/// key also readable from the environment.
/// </summary>
/// <remarks>
/// Every default here is stated in <see cref="HelpText"/> and in the docs page,
/// because a server that silently accepts more than it was asked to (downloads,
/// open access, gigabytes of upload) is a server nobody can reason about.
/// </remarks>
internal sealed class ServerOptions
{
    /// <summary>
    /// Largest <c>--max-upload-mb</c> whose byte count still fits in a long.
    /// </summary>
    /// <remarks>
    /// The value is multiplied by 1024 * 1024 to become <see cref="MaxUploadBytes"/>.
    /// An unchecked overflow turned that negative, and Kestrel then refused to start
    /// with an <c>ArgumentOutOfRangeException</c> and a stack trace — an operator
    /// typo should be a one-line error, not a crash.
    /// </remarks>
    internal const long MaxUploadMbLimit = long.MaxValue / (1024 * 1024);

    /// <summary>Environment variable read when <c>--api-key</c> is absent.</summary>
    internal const string ApiKeyVariable = "TRANSCRIBE_SERVER_API_KEY";

    /// <summary>The help text, printed by <c>--help</c> and quoted by the docs.</summary>
    internal const string HelpText = """
        An OpenAI-compatible speech-to-text endpoint over transcribe.cpp.

        Usage: transcribe-server --model <alias|path> [options]

          --model <m>          required: a GGUF file path or a curated alias
                               (an alias is downloaded only with --allow-download)
          --backend <b>        auto (default), cpu, cpu-accel, metal, vulkan,
                               cuda, rocm. 'auto' uses a GPU when one initializes
          --chunk <sec>        max window per native call (default 300); longer
                               audio is split with a 1 s overlap and the seam is
                               deduplicated. The model's own limit wins when lower
          --diarize            request speaker attribution (default off). With
                               --diarizer it runs as a second pass; otherwise the
                               ASR model is asked, and may not support it
          --diarizer <m>       a DIARIZE-role model (e.g. a Sortformer GGUF) run
                               over the whole file after the transcript, then
                               joined to the segments. Both models stay loaded
          --api-key <k>        require 'Authorization: Bearer <k>'. Prefer
                               TRANSCRIBE_SERVER_API_KEY: a command line is
                               visible in 'ps'. Without a key, anyone who can
                               reach the port can transcribe
          --insecure-bind      allow an unauthenticated non-loopback listen
                               address; without this flag or an API key the
                               server refuses to bind beyond loopback
          --allow-download     let a request fetch the alias when it is not cached
          --max-upload-mb <n>  refuse uploads larger than n MiB (default 1024)
          --max-pending <n>    refuse with 429 when n requests are already
                               being handled (default 4), before the upload is
                               written to disk
          --allowed-host <h>   also refuse requests whose Host is not h (repeat
                               or separate with ';'); the defense against DNS
                               rebinding, off by default because a reverse proxy
                               forwards its own name
          --urls <u>           listen address (default http://127.0.0.1:8080)
          --help               show this help

        Endpoints:
          POST /v1/audio/transcriptions  multipart: file, model, language,
                                         response_format (json|text|verbose_json|
                                         srt|vtt),
                                         timestamp_granularities[] (segment|word),
                                         diarize
          POST /v1/audio/translations    the same fields; runs transcribe.cpp's
                                         translate task
          GET  /v1/models                the single model this server serves
          GET  /health                   liveness and whether the model is loaded

        Requests are serialized: transcribe.cpp allows one run per model at a
        time, so a second request waits instead of corrupting the first.

        Refused with a 400 rather than silently ignored: prompt, temperature,
        and every field not listed above. verbose_json carries the fields this
        library has; OpenAI's avg_logprob, compression_ratio and token arrays
        are not produced because transcribe.cpp does not return them.
        """;

    /// <summary>GGUF path or curated alias to serve.</summary>
    internal required string Model { get; init; }

    /// <summary>Compute backend name; <c>auto</c> by default.</summary>
    internal string Backend { get; init; } = "auto";

    /// <summary>Largest window handed to one native call, in seconds.</summary>
    internal int ChunkSeconds { get; init; } = 300;

    /// <summary>Bearer token required on every endpoint but <c>/health</c>.</summary>
    internal string? ApiKey { get; init; }

    /// <summary>
    /// Whether <see cref="ApiKey"/> came from <c>--api-key</c> rather than the
    /// environment, so the banner can say it is visible to other local users.
    /// </summary>
    internal bool ApiKeyFromCommandLine { get; init; }

    /// <summary>Whether an unauthenticated non-loopback listen was explicitly allowed.</summary>
    internal bool InsecureBind { get; init; }

    /// <summary>Whether a request may trigger a model download.</summary>
    internal bool AllowDownloads { get; init; }

    /// <summary>Default speaker attribution for a request that does not say.</summary>
    internal bool Diarize { get; init; }

    /// <summary>
    /// A DIARIZE-role model run as a second pass, or null to rely on the ASR
    /// model's own attribution.
    /// </summary>
    internal string? Diarizer { get; init; }

    /// <summary>Upload cap, in bytes.</summary>
    internal long MaxUploadBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>
    /// How many requests may be in flight before new ones are refused with 429.
    /// </summary>
    /// <remarks>
    /// The native library allows one run at a time, so every extra request is a
    /// queued upload on disk. This is the bound on that queue: a client that
    /// ignores it gets a 429 instead of a gigabyte staged in the temp directory.
    /// </remarks>
    internal int MaxPendingRequests { get; init; } = 4;

    /// <summary>
    /// Host names accepted in the <c>Host</c> header, or empty for any.
    /// </summary>
    /// <remarks>
    /// Off by default: <c>curl http://127.0.0.1:8080</c> and a reverse proxy
    /// forwarding its own name both work, and only the operator knows which names
    /// are legitimate. Setting it is what closes DNS rebinding, which the
    /// <c>Origin</c> check cannot see (the browser thinks the rebound name is the
    /// origin it asked for).
    /// </remarks>
    internal string[] AllowedHosts { get; init; } = [];

    /// <summary>Listen addresses.</summary>
    internal string[] Urls { get; init; } = ["http://127.0.0.1:8080"];

    /// <summary>
    /// Parses the command line. Returns false with a message the caller prints;
    /// <paramref name="help"/> is true when <c>--help</c> was the request.
    /// </summary>
    internal static bool TryParse(
        string[] args,
        Func<string, string?>? environment,
        out ServerOptions? options,
        out string? error,
        out bool help)
    {
        environment ??= Environment.GetEnvironmentVariable;
        options = null;
        error = null;
        help = false;
        var pending = new PendingOptions();

        for (int i = 0; i < args.Length; i++)
        {
            if (!TryTakeArgument(args, ref i, pending, ref help, out error))
            {
                return false;
            }

            if (help)
            {
                return true;
            }
        }

        return TryBuild(pending, environment, out options, out error);
    }

    /// <summary>Reads the argument at <paramref name="index"/>, consuming its value when it has one.</summary>
    private static bool TryTakeArgument(
        string[] args,
        ref int index,
        PendingOptions pending,
        ref bool help,
        out string? error)
    {
        error = null;
        string argument = args[index];

        switch (argument)
        {
            case "--help" or "-h":
                help = true;
                return true;

            case "--model":
                return TakeExpectedValue(
                    args, ref index, argument, "a model path or alias", out pending.model, out error);

            case "--backend":
                return TakeExpectedValue(
                    args, ref index, argument, "one of: auto, cpu, cpu-accel, metal, vulkan, cuda, rocm",
                    out pending.backend, out error);

            case "--chunk":
                return TakeChunk(args, ref index, argument, pending, out error);

            case "--api-key":
                return TakeExpectedValue(args, ref index, argument, "a token", out pending.apiKey, out error);

            case "--insecure-bind":
                pending.insecureBind = true;
                return true;

            case "--allow-download":
                pending.allowDownloads = true;
                return true;

            case "--diarize":
                pending.diarize = true;
                return true;

            case "--diarizer":
                return TakeExpectedValue(
                    args, ref index, argument, "a model path or alias", out pending.diarizer, out error);

            case "--max-upload-mb":
                return TakeMaxUploadMb(args, ref index, argument, pending, out error);

            case "--max-pending":
                return TakeMaxPending(args, ref index, argument, pending, out error);

            case "--allowed-host":
                return TakeAllowedHosts(args, ref index, argument, pending, out error);

            case "--urls":
                return TakeUrls(args, ref index, argument, pending, out error);

            default:
                error = $"unknown argument '{argument}' (see --help)";
                return false;
        }
    }

    /// <summary>Takes the value that follows <paramref name="name"/>, or reports what the flag expects.</summary>
    private static bool TakeExpectedValue(
        string[] args,
        ref int index,
        string name,
        string expectation,
        out string value,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out value))
        {
            error = $"{name} expects {expectation}";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TakeChunk(
        string[] args,
        ref int index,
        string name,
        PendingOptions pending,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out string chunkText)
            || !int.TryParse(chunkText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int chunkSeconds)
            || chunkSeconds < 2)
        {
            error = $"{name} expects a whole number of seconds, at least 2";
            return false;
        }

        error = null;
        pending.chunkSeconds = chunkSeconds;
        return true;
    }

    private static bool TakeMaxUploadMb(
        string[] args,
        ref int index,
        string name,
        PendingOptions pending,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out string sizeText)
            || !long.TryParse(sizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long maxUploadMb)
            || maxUploadMb < 1
            || maxUploadMb > MaxUploadMbLimit)
        {
            error = $"{name} expects a whole number of MiB between 1 and {MaxUploadMbLimit}";
            return false;
        }

        error = null;
        pending.maxUploadMb = maxUploadMb;
        return true;
    }

    private static bool TakeMaxPending(
        string[] args,
        ref int index,
        string name,
        PendingOptions pending,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out string pendingText)
            || !int.TryParse(pendingText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxPending)
            || maxPending < 1)
        {
            error = $"{name} expects a whole number of requests, at least 1";
            return false;
        }

        error = null;
        pending.maxPending = maxPending;
        return true;
    }

    private static bool TakeAllowedHosts(
        string[] args,
        ref int index,
        string name,
        PendingOptions pending,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out string hostText)
            || hostText.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is not { Length: > 0 } hosts)
        {
            error = $"{name} expects a host name such as 127.0.0.1 or transcribe.example.com";
            return false;
        }

        error = null;
        pending.allowedHosts.AddRange(hosts);
        return true;
    }

    private static bool TakeUrls(
        string[] args,
        ref int index,
        string name,
        PendingOptions pending,
        out string? error)
    {
        if (!TakeValue(args, ref index, name, out string urlText))
        {
            error = $"{name} expects a listen address such as http://127.0.0.1:8080";
            return false;
        }

        pending.urls.Clear();
        pending.urls.AddRange(urlText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (pending.urls.Count == 0)
        {
            error = $"{name} expects at least one address";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Validates what was read and builds the options.</summary>
    private static bool TryBuild(
        PendingOptions pending,
        Func<string, string?> environment,
        out ServerOptions? options,
        out string? error)
    {
        options = null;
        error = null;

        if (string.IsNullOrWhiteSpace(pending.model))
        {
            error = "--model is required: pass a GGUF path or a curated alias (see --help)";
            return false;
        }

        bool keyFromCommandLine = !string.IsNullOrWhiteSpace(pending.apiKey);
        string? apiKey = string.IsNullOrWhiteSpace(pending.apiKey) ? environment(ApiKeyVariable) : pending.apiKey;
        string? normalizedKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        if (normalizedKey is null && !pending.insecureBind && HasNonLoopbackUrl(pending.urls))
        {
            error = "non-loopback --urls require --api-key (or TRANSCRIBE_SERVER_API_KEY); "
                + "pass --insecure-bind to allow unauthenticated network access explicitly";
            return false;
        }

        var candidate = new ServerOptions
        {
            Model = pending.model.Trim(),
            Backend = pending.backend.Trim().ToLowerInvariant(),
            ChunkSeconds = pending.chunkSeconds,
            ApiKey = normalizedKey,
            ApiKeyFromCommandLine = keyFromCommandLine,
            InsecureBind = pending.insecureBind,
            AllowDownloads = pending.allowDownloads,
            Diarize = pending.diarize,
            Diarizer = string.IsNullOrWhiteSpace(pending.diarizer) ? null : pending.diarizer.Trim(),
            MaxUploadBytes = pending.maxUploadMb * 1024 * 1024,
            MaxPendingRequests = pending.maxPending,
            AllowedHosts = [.. pending.allowedHosts],
            Urls = [.. pending.urls],
        };

        if (!TryParseBackendName(candidate.Backend, out _))
        {
            error = $"unknown --backend '{pending.backend}' (expected one of: auto, cpu, cpu-accel, metal, vulkan, cuda, rocm)";
            return false;
        }

        options = candidate;
        return true;
    }

    /// <summary>
    /// Maps a <c>--backend</c> value to the native request. Kept free of native
    /// calls so it is testable on a machine with no GPU.
    /// </summary>
    internal static bool TryParseBackendName(string name, out TranscribeCppSharp.Interop.BackendRequest request)
    {
        TranscribeCppSharp.Interop.BackendRequest? parsed = name switch
        {
            "auto" => TranscribeCppSharp.Interop.BackendRequest.BackendAuto,
            "cpu" => TranscribeCppSharp.Interop.BackendRequest.BackendCpu,
            "cpu-accel" => TranscribeCppSharp.Interop.BackendRequest.BackendCpuAccel,
            "metal" => TranscribeCppSharp.Interop.BackendRequest.BackendMetal,
            "vulkan" => TranscribeCppSharp.Interop.BackendRequest.BackendVulkan,
            "cuda" => TranscribeCppSharp.Interop.BackendRequest.BackendCuda,
            "rocm" => TranscribeCppSharp.Interop.BackendRequest.BackendRocm,
            _ => null,
        };

        request = parsed ?? TranscribeCppSharp.Interop.BackendRequest.BackendAuto;
        return parsed is not null;
    }

    private static bool HasNonLoopbackUrl(IReadOnlyList<string> urls)
    {
        foreach (string url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                || (!uri.IsLoopback && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TakeValue(string[] args, ref int index, string name, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return !(name == "--model" && string.IsNullOrWhiteSpace(value));
    }

    /// <summary>
    /// What the command line held, as it was read. A mutable buffer rather than a
    /// dozen out parameters: the flags are collected in one pass and validated
    /// once the whole line has been seen.
    /// </summary>
    private sealed class PendingOptions
    {
        internal string model = string.Empty;
        internal string backend = "auto";
        internal int chunkSeconds = 300;
        internal string apiKey = string.Empty;
        internal bool insecureBind;
        internal bool allowDownloads;
        internal bool diarize;
        internal string diarizer = string.Empty;
        internal long maxUploadMb = 1024;
        internal int maxPending = 4;
        internal List<string> allowedHosts = [];

        // Local-only is the deliberate default: the server is not exposed to the
        // network until an operator passes --host explicitly.
        // The default bind address is the loopback interface on a fixed port:
        // a server the caller can reach without opening it to the network.
        internal List<string> urls = ["http://127.0.0.1:8080"]; // NOSONAR S1075
    }
}
