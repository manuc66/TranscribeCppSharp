// Real-time factor bench for a transcribe.cpp streaming model.
//
// Measures what a live pipeline actually needs, which RTF alone does not say:
//   - RTF                 : total compute / audio duration. Must be < 1 to keep up.
//   - max feed latency    : the WORST single feed, against the chunk's own audio
//                           duration. A single commit spike longer than the
//                           chunk it is fed from underruns the buffer, even at
//                           a good average RTF.
//   - time to first text  : wall time until GetCurrentText() returns anything.
//                           This is the latency a user perceives at stream start.
//   - time to first commit: wall time until CommittedText is non-empty. This is
//                           when the first stable word appears.
//
// Nothing here is a benchmark claim until it is run; the output IS the claim.
//
// This exists because the wrapper had no real-time number at all. `docs/cli.md`
// deliberately omits the timing lines, and every streaming test in the suite is
// a SkippableFact that returns early on Status.ErrNotImplemented, so nothing
// verified that a stream keeps up with live audio. Run this on your own
// hardware before designing a live pipeline around it; the numbers in
// docs/streaming-bench.md are one machine and are not portable.
//
// The --repeat flag tiles the source clip. That is enough to build up enough
// context to see the per-feed cost trend, but it is degenerate audio and is
// NOT a substitute for a real recording of the length you intend to stream.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using StreamingBench;
using Task = System.Threading.Tasks.Task;

const int SampleRate = 16000;

// Chunk sizes to try when none are given: sub-second for a responsive UI, and
// one second to compare against the models' own internal framing.
var defaultChunks = new List<int> { 200, 500, 1000 };

// Flush every line. One of the things this bench exists to observe is a native
// abort, and an abort discards whatever the runtime had buffered — without this
// a crashing run produces an empty log and no evidence at all.
Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true });

if (args.Length < 2)
{
    await PrintUsageAsync();
    return 2;
}

var options = ParseArguments(args, defaultChunks);

// Pin the thread count when asked, so a run is comparable with the next one.
var backend = ConfigureThreads(options.Threads, options.Backend);

var pcm = await LoadAudioAsync(options.ModelPath, options.AudioPath);
if (pcm is null)
{
    return 2;
}

// Tile the source so a short clip still gives a stable RTF over enough chunks.
var tiled = Tile(pcm, options.Repeat);

var audioSeconds = (double)tiled.Length / SampleRate;
PrintHeader(options, backend, audioSeconds, SampleRate);

var swLoad = Stopwatch.StartNew();
using var model = Model.Load(options.ModelPath, p => p.WithBackend(ParseBackend(backend)));
swLoad.Stop();

var caps = model.GetCapabilities();
PrintModelInfo(model, caps, swLoad);

Console.WriteLine("chunk   feeds   wall      audio    RTF    maxFeed   budget  verdict   firstTxt  firstCommit");
Console.WriteLine("------  -----   -------   ------  -----   -------   ------  --------  --------  -----------");

var overallOk = true;
foreach (var chunkMs in options.ChunkSizes)
{
    var result = RunOne(model, tiled, chunkMs, options);
    overallOk &= result.UnderBudget;
    PrintChunkResult(chunkMs, result, audioSeconds);
}

Console.WriteLine();
Console.WriteLine(overallOk
    ? "Every configured chunk kept up with its own audio duration (max feed < budget)."
    : "AT LEAST ONE CHUNK SIZE COULD NOT KEEP UP: max feed exceeded the chunk's audio duration.");
return overallOk ? 0 : 1;

static async Task PrintUsageAsync()
{
    await Console.Error.WriteLineAsync("usage: StreamingBench <model.gguf> <audio.wav> [chunkMs,chunkMs,...] [options]");
    await Console.Error.WriteLineAsync("  --repeat=N                 tile the source clip N times to build context");
    await Console.Error.WriteLineAsync("  --min-decode-interval=MS   Moonshine ext: ms between decodes");
    await Console.Error.WriteLineAsync("  --commit=auto|finalize|stable-prefix");
    await Console.Error.WriteLineAsync("  --context=N                session KV context size");
    await Console.Error.WriteLineAsync("  --threads=N                session inference threads");
    await Console.Error.WriteLineAsync("  --backend=auto|cpu|vulkan|metal");
    await Console.Error.WriteLineAsync("  --trace                    print every per-feed latency");
}

static BenchOptions ParseArguments(string[] args, List<int> defaultChunks)
{
    var options = new BenchOptions { ModelPath = args[0], AudioPath = args[1] };
    foreach (var argument in args.Skip(2))
    {
        ParseOption(argument, options);
    }

    if (options.ChunkSizes.Count == 0)
    {
        options.ChunkSizes = defaultChunks;
    }

    return options;
}

static void ParseOption(string argument, BenchOptions options)
{
    if (!argument.StartsWith("--", StringComparison.Ordinal))
    {
        AddChunkSizes(argument, options.ChunkSizes);
        return;
    }

    var separator = argument.IndexOf('=');
    var name = separator < 0 ? argument : argument[..separator];
    var value = separator < 0 ? null : argument[(separator + 1)..];
    ApplyNamedOption(name, value, argument, options);
}

static void ApplyNamedOption(string name, string? value, string argument, BenchOptions options)
{
    if (ApplyNumericOption(name, value ?? argument, options))
    {
        return;
    }

    ApplyTextOption(name, value, options);
}

static bool ApplyNumericOption(string name, string value, BenchOptions options)
{
    switch (name)
    {
        case "--repeat":
            options.Repeat = int.Parse(value, CultureInfo.InvariantCulture);
            return true;
        case "--min-decode-interval":
            options.MinDecodeInterval = int.Parse(value, CultureInfo.InvariantCulture);
            return true;
        case "--threads":
            options.Threads = int.Parse(value, CultureInfo.InvariantCulture);
            return true;
        case "--context":
            options.ContextSize = int.Parse(value, CultureInfo.InvariantCulture);
            return true;
        default:
            return false;
    }
}

static void ApplyTextOption(string name, string? value, BenchOptions options)
{
    switch (name)
    {
        case "--trace" when value is null:
            options.Trace = true;
            return;
        case "--commit" when value is not null:
            options.Commit = value;
            return;
        case "--backend" when value is not null:
            options.Backend = value;
            return;
        default:
            throw new FormatException($"unrecognised option '{name}'");
    }
}

static void AddChunkSizes(string argument, List<int> chunkSizes)
{
    if (argument.Contains(','))
    {
        foreach (var part in argument.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            chunkSizes.Add(int.Parse(part, CultureInfo.InvariantCulture));
        }

        return;
    }

    chunkSizes.Add(int.Parse(argument, CultureInfo.InvariantCulture));
}

static string? ConfigureThreads(int? threads, string? backend)
{
    if (threads is not { } t)
    {
        return backend;
    }

    ThreadPool.SetMinThreads(t + 4, t + 4);
    Console.WriteLine($"thread pool min = {t + 4}");
    if (backend is null)
    {
        backend = "cpu";
    }

    return backend;
}

static async Task<float[]?> LoadAudioAsync(string modelPath, string audioPath)
{
    if (!File.Exists(modelPath))
    {
        await Console.Error.WriteLineAsync($"model not found: {modelPath}");
        return null;
    }

    if (!File.Exists(audioPath))
    {
        await Console.Error.WriteLineAsync($"audio not found: {audioPath}");
        return null;
    }

    var pcm = PcmExtensions.ReadWavToPcm(audioPath);
    if (pcm.Length == 0)
    {
        await Console.Error.WriteLineAsync("audio is empty");
        return null;
    }

    return pcm;
}

static float[] Tile(float[] pcm, int repeat)
{
    var total = pcm.Length * repeat;
    var tiled = new float[total];
    for (var i = 0; i < repeat; i++)
    {
        Array.Copy(pcm, 0, tiled, i * pcm.Length, pcm.Length);
    }

    return tiled;
}

static void PrintHeader(BenchOptions options, string? backend, double audioSeconds, int sampleRate)
{
    Console.WriteLine($"model      : {Path.GetFileName(options.ModelPath)}");
    Console.WriteLine($"audio      : {Path.GetFileName(options.AudioPath)} x{options.Repeat} = {audioSeconds:F2}s @ {sampleRate}Hz mono");
    Console.WriteLine($"backend    : {backend ?? "auto"}");
    Console.WriteLine($"min decode : {(options.MinDecodeInterval is null ? "(model default)" : options.MinDecodeInterval + "ms")}");
    Console.WriteLine($"machine    : {Environment.ProcessorCount} logical CPUs, load {LoadAverage()}, utc {DateTime.UtcNow:yyyy-MM-dd HH:mm}");
    Console.WriteLine($"             (a loaded machine inflates every figure below; compare runs only at a similar load)");
    Console.WriteLine();
}

static void PrintModelInfo(Model model, Model.ModelCapabilities caps, Stopwatch swLoad)
{
    Console.WriteLine($"load       : {swLoad.ElapsedMilliseconds} ms");
    Console.WriteLine($"arch       : {model.Architecture} / {model.Variant}");
    Console.WriteLine($"backend    : {model.Backend}");
    Console.WriteLine($"device     : {model.Device?.Name ?? "(none)"}");
    Console.WriteLine($"supportsStream : {caps.SupportsStreaming}");
    Console.WriteLine($"nativeSampleRate: {caps.NativeSampleRate} Hz   <-- must be 16000");
    Console.WriteLine($"maxTimestampKind: {caps.MaxTimestampKind}   <-- gate 3 for any time-based UI");
    Console.WriteLine($"maxAudioMs      : {caps.MaxAudioMs}");
    Console.WriteLine();
}

static void PrintChunkResult(int chunkMs, Result result, double audioSeconds)
{
    var chunkSeconds = chunkMs / 1000.0;
    Console.WriteLine(
        $"{chunkMs,6} ms  {result.Feeds,5}  {result.Wall,6:F2} s  {audioSeconds,6:F2} s  {result.Rtf,5:F3}  " +
        $"{result.MaxFeedMs,6:F1} ms  {chunkSeconds * 1000,6:F0} ms  {result.Verdict,-8}  " +
        $"{result.FirstTextMs,7:F0} ms  {result.FirstCommitMs,10:F0} ms");
}

static BackendRequest ParseBackend(string? backend) => backend switch
{
    null => BackendRequest.BackendAuto,
    "cpu" => BackendRequest.BackendCpu,
    "vulkan" => BackendRequest.BackendVulkan,
    "metal" => BackendRequest.BackendMetal,
    _ => throw new ArgumentException($"unknown backend '{backend}'"),
};

static StreamCommitPolicy ParseCommitPolicy(string commit) => commit switch
{
    "auto" => StreamCommitPolicy.StreamCommitAuto,
    "finalize" => StreamCommitPolicy.StreamCommitOnFinalize,
    "stable-prefix" => StreamCommitPolicy.StreamCommitStablePrefix,
    _ => throw new ArgumentException($"unknown commit policy '{commit}'"),
};

static Result RunOne(Model model, float[] pcm, int chunkMs, BenchOptions options)
{
    const int ChunkRate = 16000;
    var input = new BenchInput(pcm, ComputeChunkSamples(chunkMs, ChunkRate), ChunkRate);

    using var session = model.CreateSession(p => ConfigureSession(p, options.Threads, options.ContextSize));
    using var stream = session.CreateStream();

    stream.Begin(streamConfig: sp => ConfigureStream(sp, options.MinDecodeInterval, options.Commit));

    var state = new BenchState { Trace = options.Trace };
    var maxFeed = FeedChunks(stream, input, state);

    return CompleteRun(stream, input, state, maxFeed, chunkMs);
}

static int ComputeChunkSamples(int chunkMs, int sampleRate)
{
    var chunkSamples = chunkMs * sampleRate / 1000;
    if (chunkSamples <= 0)
    {
        throw new ArgumentException("chunk size produced zero samples");
    }

    return chunkSamples;
}

static void ConfigureSession(SessionParamsBuilder sessionParams, int? threads, int? contextSize)
{
    if (threads is { } n)
    {
        sessionParams.WithThreads(n);
    }

    if (contextSize is { } cs)
    {
        sessionParams.WithContextSize(cs);
    }
}

static void ConfigureStream(StreamParamsBuilder streamParams, int? minDecodeInterval, string? commit)
{
    if (minDecodeInterval is { } mdi)
    {
        streamParams.WithMoonshineExt(new MoonshineExtBuilder().WithMinDecodeIntervalMs(mdi));
    }

    if (commit is not null)
    {
        streamParams.WithCommitPolicy(ParseCommitPolicy(commit));
    }
}

static double FeedChunks(StreamSession stream, BenchInput input, BenchState state)
{
    var maxFeed = 0.0;
    var feeds = 0;

    for (var offset = 0; offset < input.Pcm.Length; offset += input.ChunkSamples)
    {
        var length = Math.Min(input.ChunkSamples, input.Pcm.Length - offset);
        var swFeedOne = Stopwatch.StartNew();
        var update = stream.Feed(input.Pcm.AsSpan(offset, length));
        swFeedOne.Stop();

        var ms = swFeedOne.Elapsed.TotalMilliseconds;
        state.TraceSamples.Add(ms);
        if (ms > maxFeed)
        {
            maxFeed = ms;
        }

        feeds++;

        // Emit the per-feed latency as it happens rather than at the end. A
        // native abort discards the rest of the run, and the interesting feed
        // is the one that aborted — which a trace printed on exit never shows.
        TraceFeed(state.Trace, feeds, offset / input.SampleRate, ms);

        // Poll the text the way a live UI would, and record when it first
        // becomes non-empty. Polling costs a native call, so it is part of the
        // cost and is included in the wall time on purpose.
        RecordFirstText(state.Result, stream, state.SwFeed);

        _ = update;
    }

    state.Result.Feeds = feeds;
    return maxFeed;
}

static void TraceFeed(bool doTrace, int feeds, int offsetSeconds, double ms)
{
    if (!doTrace)
    {
        return;
    }

    Console.WriteLine($"  feed {feeds,4} @ {offsetSeconds,5:F1}s  {ms,7:F1} ms");
}

static void RecordFirstText(Result result, StreamSession stream, Stopwatch swFeed)
{
    if (double.IsNaN(result.FirstTextMs) || double.IsNaN(result.FirstCommitMs))
    {
        var text = stream.GetCurrentText();
        if (double.IsNaN(result.FirstTextMs) && text.FullText.Length > 0)
        {
            result.FirstTextMs = swFeed.Elapsed.TotalMilliseconds;
        }

        if (double.IsNaN(result.FirstCommitMs) && text.CommittedText.Length > 0)
        {
            result.FirstCommitMs = swFeed.Elapsed.TotalMilliseconds;
        }
    }
}

static Result CompleteRun(StreamSession stream, BenchInput input, BenchState state, double maxFeed, int chunkMs)
{
    var swFinal = Stopwatch.StartNew();
    var final = stream.Complete();
    swFinal.Stop();
    var textFinal = stream.GetCurrentText();

    state.SwFeed.Stop();

    var result = state.Result;
    result.Wall = state.SwFeed.Elapsed.TotalSeconds;
    result.Rtf = result.Wall / input.AudioSeconds;

    // The final flush is bounded by the audio still buffered, not by the chunk,
    // so it is reported but excluded from the per-chunk budget check.
    result.MaxFeedMs = maxFeed;
    result.UnderBudget = maxFeed < chunkMs;

    var over = maxFeed - chunkMs;
    result.Verdict = result.UnderBudget
        ? "ok"
        : $"OVER +{over:F0}ms";

    Console.WriteLine($"  [{chunkMs}ms] maxFeed {maxFeed:F1}ms (budget {chunkMs}ms) | " +
                      $"finalize {swFinal.ElapsedMilliseconds}ms | isFinal={final.IsFinal} " +
                      $"| words={stream.CommittedWordCount} segs={stream.CommittedSegmentCount} rev={stream.Revision}");
    Console.WriteLine($"  [{chunkMs}ms] committed: {Truncate(textFinal.CommittedText, 90)}");
    Console.WriteLine($"  [{chunkMs}ms] tentative: {Truncate(textFinal.TentativeText, 90)}");

    if (state.Trace)
    {
        Console.WriteLine($"  [{chunkMs}ms] per-feed ms: {string.Join(" ", state.TraceSamples.Select(x => x.ToString("F0", CultureInfo.InvariantCulture)))}");
    }

    Console.WriteLine();

    return result;
}

static string Truncate(string s, int n) =>
    s.Length <= n ? s : s[..n] + " ...";

// Printed next to the results so a figure can be judged against the load it was
// taken under. A real-time factor measured on a busy box is not a property of
// the model, and that is exactly the mistake these numbers exist to prevent.
static string LoadAverage() =>
    File.Exists("/proc/loadavg")
        ? string.Join(" ", File.ReadAllText("/proc/loadavg").Split(' ')[..3])
        : "unavailable";

// Top-level statements cannot live inside a namespace, so the aggregated result
// stays at the end of the global statements as the one type this file needs.
namespace StreamingBench
{
    sealed class Result
    {
        public int Feeds;
        public double Wall;
        public double Rtf;
        public double MaxFeedMs;
        public bool UnderBudget;
        public string Verdict = "?";
        public double FirstTextMs = double.NaN;
        public double FirstCommitMs = double.NaN;
    }

    /// <summary>One chunked run's audio, and how it is cut.</summary>
    readonly record struct BenchInput(float[] Pcm, int ChunkSamples, int SampleRate)
    {
        public double AudioSeconds => (double)Pcm.Length / SampleRate;
    }

    /// <summary>One run's mutable bookkeeping, shared by the feed and complete steps.</summary>
    sealed class BenchState
    {
        public Stopwatch SwFeed { get; } = Stopwatch.StartNew();
        public Result Result { get; } = new();
        public List<double> TraceSamples { get; } = [];
        public bool Trace { get; init; }
    }

    sealed class BenchOptions
    {
        public string ModelPath { get; set; } = string.Empty;
        public string AudioPath { get; set; } = string.Empty;
        public List<int> ChunkSizes { get; set; } = [];
        public int Repeat { get; set; } = 1;
        public int? MinDecodeInterval { get; set; }
        public int? Threads { get; set; }
        public string? Backend { get; set; }
        public bool Trace { get; set; }
        public string? Commit { get; set; }
        public int? ContextSize { get; set; }
    }
}
