namespace VoiceprintEval;

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return 2;
        }

        if (string.Equals(args[0], "eval", StringComparison.OrdinalIgnoreCase))
        {
            return await RunEvalAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "calibrate", StringComparison.OrdinalIgnoreCase))
        {
            return await RunCalibrateAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "enroll", StringComparison.OrdinalIgnoreCase))
        {
            return await RunEnrollAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "identify", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIdentifyAsync(args).ConfigureAwait(false);
        }

        Usage();
        return 2;
    }

    private static async Task<int> RunEvalAsync(string[] args)
    {
        string? model = GetOption(args, "--model");
        string? manifest = GetOption(args, "--manifest");
        string? outPath = GetOption(args, "--out");
        int numThreads = ParseIntOption(args, "--num-threads", 1);

        if (model is null || manifest is null)
        {
            Usage();
            return 2;
        }

        string modelId = GetOption(args, "--model-id")
            ?? Path.GetFileNameWithoutExtension(model) + "@sherpa-onnx-1.13.8";
        var runner = new VoiceprintEvalRunner(model, modelId: modelId, numThreads: numThreads);
        VoiceprintEvalResults results = await runner.RunAsync(manifest).ConfigureAwait(false);
        string json = JsonSerializer.Serialize(results, JsonOptions);

        if (outPath is null)
        {
            Console.WriteLine(json);
        }
        else
        {
            await File.WriteAllTextAsync(outPath, json).ConfigureAwait(false);
            Console.WriteLine($"wrote {outPath}");
            Console.WriteLine(JsonSerializer.Serialize(results.Summary, JsonOptions));
        }

        return 0;
    }

    private static async Task<int> RunCalibrateAsync(string[] args)
    {
        string? resultsPath = GetOption(args, "--results");
        string? outPath = GetOption(args, "--out");

        if (resultsPath is null)
        {
            Usage();
            return 2;
        }

        string json = await File.ReadAllTextAsync(resultsPath).ConfigureAwait(false);
        VoiceprintEvalResults results = JsonSerializer.Deserialize<VoiceprintEvalResults>(json, JsonOptions)
            ?? throw new InvalidDataException("Empty results.");
        bool byLanguage = args.Any(a => string.Equals(a, "--by-language", StringComparison.Ordinal));
        string output = byLanguage
            ? JsonSerializer.Serialize(ThresholdCalibrator.CalibrateByLanguage(results.Results), JsonOptions)
            : JsonSerializer.Serialize(ThresholdCalibrator.Calibrate(results), JsonOptions);

        if (outPath is null)
        {
            Console.WriteLine(output);
        }
        else
        {
            await File.WriteAllTextAsync(outPath, output).ConfigureAwait(false);
            Console.WriteLine($"wrote {outPath}");
        }

        return 0;
    }

    private static async Task<int> RunEnrollAsync(string[] args)
    {
        string? model = GetOption(args, "--model");
        string? manifest = GetOption(args, "--manifest");
        string? storePath = GetOption(args, "--store");
        int numThreads = ParseIntOption(args, "--num-threads", 1);

        if (model is null || manifest is null || storePath is null)
        {
            Usage();
            return 2;
        }

        string modelId = GetOption(args, "--model-id")
            ?? Path.GetFileNameWithoutExtension(model) + "@sherpa-onnx-1.13.8";
        string? modelSha256 = GetOption(args, "--model-sha256");
        string schemaVersion = GetOption(args, "--schema-version") ?? "1";
        string json = await File.ReadAllTextAsync(manifest).ConfigureAwait(false);
        VoiceprintEvalCorpus corpus = JsonSerializer.Deserialize<VoiceprintEvalCorpus>(json, JsonOptions) ?? new VoiceprintEvalCorpus();
        string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(manifest)) ?? Directory.GetCurrentDirectory();
        var store = new TranscribeCppSharp.Voiceprint.JsonVoiceprintStore(storePath);
        ISpeakerEmbedder embedder = CreateSpeakerEmbedder(GetOption(args, "--backend"), model, modelId, numThreads, modelSha256);
        using var embedderLifetime = embedder as IDisposable;

        foreach (VoiceprintEvalPerson person in corpus.Persons)
        {
            var embeddings = new List<float[]>();
            foreach (string enrollment in person.Enrollment)
            {
                string path = VoiceprintEvalRunner.ResolvePath(baseDirectory, enrollment);
                float[] pcm = TranscribeCppSharp.PcmExtensions.ReadWavToPcm(path);
                embeddings.Add(await embedder.EmbedAsync(pcm).ConfigureAwait(false));
            }

            var voiceprint = new TranscribeCppSharp.Voiceprint.Voiceprint(
                person.Id,
                string.IsNullOrWhiteSpace(person.DisplayName) ? person.Id : person.DisplayName,
                modelId,
                embedder.Dimension,
                embeddings,
                DateTimeOffset.UtcNow,
                embeddings.Count,
                schemaVersion,
                modelSha256);

            await store.AddOrUpdateAsync(voiceprint).ConfigureAwait(false);
        }

        Console.WriteLine($"wrote {storePath}");
        return 0;
    }

    private static async Task<int> RunIdentifyAsync(string[] args)
    {
        string? model = GetOption(args, "--model");
        string? audio = GetOption(args, "--audio");
        string? storePath = GetOption(args, "--store");
        int numThreads = ParseIntOption(args, "--num-threads", 1);

        if (model is null || audio is null || storePath is null)
        {
            Usage();
            return 2;
        }

        string modelId = GetOption(args, "--model-id")
            ?? Path.GetFileNameWithoutExtension(model) + "@sherpa-onnx-1.13.8";
        string? modelSha256 = GetOption(args, "--model-sha256");
        double minScore = ParseDoubleOption(args, "--min-score", 0.75);
        double minMargin = ParseDoubleOption(args, "--min-margin", 0.0);
        int maxRechecks = ParseIntOption(args, "--max-rechecks", 0);
        var policy = new TranscribeCppSharp.Voiceprint.AmbiguityPolicy(minScore, minMargin, maxRechecks);

        ISpeakerEmbedder embedder = CreateSpeakerEmbedder(GetOption(args, "--backend"), model, modelId, numThreads, modelSha256);
        using var embedderLifetime = embedder as IDisposable;
        float[] pcm = TranscribeCppSharp.PcmExtensions.ReadWavToPcm(audio);
        float[] embedding = await embedder.EmbedAsync(pcm).ConfigureAwait(false);
        List<float[]> recheckEmbeddings = await BuildRecheckEmbeddingsAsync(embedder, GetOption(args, "--recheck-audio")).ConfigureAwait(false);

        var store = new TranscribeCppSharp.Voiceprint.JsonVoiceprintStore(storePath);
        var voiceprints = await store.LoadAsync().ConfigureAwait(false);
        var match = TranscribeCppSharp.Voiceprint.VoiceprintMatcher.MatchWithRechecks(
            embedding,
            modelId,
            voiceprints,
            policy,
            recheckEmbeddings);
        string output = JsonSerializer.Serialize(match, JsonOptions);

        if (GetOption(args, "--out") is { } outPath)
        {
            await File.WriteAllTextAsync(outPath, output).ConfigureAwait(false);
            Console.WriteLine($"wrote {outPath}");
        }
        else
        {
            Console.WriteLine(output);
        }

        return 0;
    }

    private static async Task<List<float[]>> BuildRecheckEmbeddingsAsync(ISpeakerEmbedder embedder, string? recheckAudio)
    {
        var recheckEmbeddings = new List<float[]>();
        if (recheckAudio is null)
        {
            return recheckEmbeddings;
        }

        foreach (string recheckPath in recheckAudio.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            float[] recheckPcm = TranscribeCppSharp.PcmExtensions.ReadWavToPcm(recheckPath);
            recheckEmbeddings.Add(await embedder.EmbedAsync(recheckPcm).ConfigureAwait(false));
        }

        return recheckEmbeddings;
    }

    private static ISpeakerEmbedder CreateSpeakerEmbedder(string? backend, string model, string modelId, int numThreads, string? modelSha256)
        => backend?.ToLowerInvariant() switch
        {
            null or "sherpa" => new SherpaOnnxSpeakerEmbedder(model, modelId, numThreads, modelSha256),
            "redimnet" => new ReDimNet2SpeakerEmbedder(model, modelId, numThreads, modelSha256),
            _ => throw new ArgumentException("--backend must be sherpa or redimnet."),
        };

    private static int ParseIntOption(string[] args, string name, int fallback)
        => int.TryParse(GetOption(args, name), out int parsed) ? parsed : fallback;

    private static double ParseDoubleOption(string[] args, string name, double fallback)
        => GetOption(args, name) is { } text && double.TryParse(text, out double parsed) ? parsed : fallback;

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static void Usage()
    {
        Console.Error.WriteLine("VoiceprintEval eval --model model.onnx --manifest corpus.json [--out results.json] [--num-threads N] [--model-id ID]");
        Console.Error.WriteLine("VoiceprintEval enroll --model model.onnx --manifest corpus.json --store voiceprints.json [--backend sherpa|redimnet]\nVoiceprintEval identify --model model.onnx --store voiceprints.json --audio test.wav [--backend sherpa|redimnet]\nVoiceprintEval calibrate --results results.json [--out thresholds.json]");
        Console.Error.WriteLine("WAV input: 16-bit PCM, 16 kHz, mono or stereo. No diarization, no recheck, no UI.");
    }
}
