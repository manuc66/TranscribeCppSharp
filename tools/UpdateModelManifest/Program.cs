// Regenerates the CLI model manifest (src/TranscribeCppSharp.Cli/models.json)
// from the official GGUF repositories published on HuggingFace. One alias per
// repository, using a default quantization; every entry pins the repository
// revision and the file's sha256 (from the HF LFS "oid") and records the
// upstream license reported by the model card.
//
// Usage: dotnet run --project tools/UpdateModelManifest [-- --author <org>] [--quant <Q>] [--out <path>]
//        dotnet run --project tools/UpdateModelManifest -- --from-catalog <path> --zip <catalog.zip>
//        dotnet run --project tools/UpdateModelManifest -- --languages-only <path>
// BCL only (HttpClient + System.Text.Json).

using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using TranscribeCppSharp.SharedSource;
using TranscribeCppSharp.Tools.UpdateModelManifest;

const string GgufSuffix = "-gguf";

// Every path this tool touches is a repository file: the manifest it rewrites,
// the pinned catalog zip it reads, a mode's input. The repository root is the
// boundary, so a mistyped or file-provided value cannot land elsewhere.
string repoRoot = FindRepoRoot();
string author = ArgAfter("--author") ?? "handy-computer";
string quant = ArgAfter("--quant") ?? "Q5_K_M";
string outPath = BuildPath.Contain(repoRoot, ArgAfter("--out") ?? Path.Combine(repoRoot, "src", "TranscribeCppSharp", "models.json"));

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("TranscribeCppSharp.UpdateModelManifest/1.0");

// Identity fields from upstream's own catalog come first, for the same reason:
// re-listing the catalogue to add columns would re-pin every revision, size and
// checksum. This reads an existing manifest and writes back only what it names.
string? fromCatalog = ArgAfter("--from-catalog");
if (fromCatalog is not null)
{
    await EnrichFromCatalogAsync(
        BuildPath.Contain(repoRoot, ArgAfter("--zip")!),
        BuildPath.Contain(repoRoot, fromCatalog));
    return;
}

// Languages first, because they are a separate question from the catalogue: the
// pins, the sizes and the checksums are what a manifest exists for, and re-listing
// them just to add a display column would re-pin 72 revisions. This reads an
// existing manifest and writes back only the language lists.
string? languagesOnly = ArgAfter("--languages-only");
if (languagesOnly is not null)
{
    await EnrichLanguagesAsync(http, BuildPath.Contain(repoRoot, languagesOnly));
    return;
}

await Console.Error.WriteLineAsync($"Listing GGUF repositories for author '{author}'...");
List<string> repos = await ListGgufReposAsync(http, author);
await Console.Error.WriteLineAsync($"Found {repos.Count} '-gguf' repositories.");

var models = new SortedDictionary<string, ModelEntry>(StringComparer.Ordinal);
foreach (string repo in repos)
{
    ModelEntry? entry = await BuildEntryAsync(http, repo, quant);
    if (entry is null)
    {
        await Console.Error.WriteLineAsync($"  ! {repo}: no usable .gguf file, skipped");
        continue;
    }

    string alias = repo[(repo.LastIndexOf('/') + 1)..];
    if (alias.EndsWith(GgufSuffix, StringComparison.Ordinal))
    {
        alias = alias[..^GgufSuffix.Length];
    }

    alias = alias.ToLowerInvariant();
    models[alias] = entry;
    await Console.Error.WriteLineAsync($"  + {alias}  ({repo}, {entry.Quant})");
}

var manifest = new Manifest { DefaultQuant = quant, Models = models };
await WriteManifestAsync(outPath, manifest);
await Console.Error.WriteLineAsync($"Wrote {models.Count} models to {outPath}");

static async Task<List<string>> ListGgufReposAsync(HttpClient http, string author)
{
    string url = $"https://huggingface.co/api/models?author={Uri.EscapeDataString(author)}&limit=1000";
    using JsonDocument doc = JsonDocument.Parse(await http.GetStringAsync(url));
    var repos = new List<string>();
    foreach (JsonElement model in doc.RootElement.EnumerateArray())
    {
        string? id = model.GetProperty("id").GetString();
        if (id is not null && id.EndsWith(GgufSuffix, StringComparison.OrdinalIgnoreCase))
        {
            repos.Add(id);
        }
    }

    repos.Sort(StringComparer.Ordinal);
    return repos;
}

static async Task<ModelEntry?> BuildEntryAsync(HttpClient http, string repo, string quant)
{
    string modelUrl = $"https://huggingface.co/api/models/{repo}";
    using JsonDocument modelDoc = JsonDocument.Parse(await http.GetStringAsync(modelUrl));
    JsonElement model = modelDoc.RootElement;

    string revision = model.GetProperty("sha").GetString()!;
    string license = ExtractLicense(model);
    string[] languages = ExtractLanguages(model);

    string treeUrl = $"https://huggingface.co/api/models/{repo}/tree/{revision}?recursive=true&expand=true";
    using JsonDocument treeDoc = JsonDocument.Parse(await http.GetStringAsync(treeUrl));

    List<HfFile> files = ReadHfFiles(treeDoc.RootElement);
    if (files.Count == 0)
    {
        return null;
    }

    HfFile? chosen = Pick(files, quant);
    if (chosen is null)
    {
        return null;
    }

    return new ModelEntry
    {
        Repo = repo,
        Revision = revision,
        License = license,
        LicenseUrl = $"https://huggingface.co/{repo}",
        Quant = chosen.Quant,
        File = chosen.Path,
        Sha256 = chosen.Sha256,
        Size = chosen.Size,
        Languages = languages.Length > 0 ? languages : null,
    };

    static List<HfFile> ReadHfFiles(JsonElement tree)
    {
        var files = new List<HfFile>();
        foreach (JsonElement file in tree.EnumerateArray())
        {
            string? path = file.GetProperty("path").GetString();
            if (path is null || !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? sha256 = LfsProperty(file, "oid")?.GetString();
            JsonElement? sizeValue = LfsProperty(file, "size");
            if (sizeValue is null && file.TryGetProperty("size", out JsonElement plainSize))
            {
                sizeValue = plainSize;
            }

            long size = sizeValue?.GetInt64() ?? 0;
            if (sha256 is not null)
            {
                files.Add(new HfFile(path, sha256, size));
            }
        }

        return files;
    }

    static JsonElement? LfsProperty(JsonElement file, string name)
        => file.TryGetProperty("lfs", out JsonElement lfs) && lfs.TryGetProperty(name, out JsonElement value)
            ? value
            : null;
}

static HfFile? Pick(List<HfFile> files, string preferredQuant)
{
    // Preferred quantization, then sensible fallbacks, then anything. Match on
    // the file name suffix so files nested in a sub folder (e.g. bundle/…) work.
    string[] order = { preferredQuant, "Q5_K_M", "Q8_0", "Q4_K_M", "F16", "F32", "Q6_K" };
    foreach (string q in order)
    {
        HfFile? match = files.FirstOrDefault(f => f.Name.EndsWith($"-{q}.gguf", StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match;
        }
    }

    return files[0];
}

/// <summary>
/// Adds the identity fields upstream records for each model, and nothing else.
/// </summary>
/// <remarks>
/// Read from their pinned catalog rather than derived from the repository name,
/// which is what the family field did before this and got wrong for at least one
/// model: SenseVoiceSmall-gguf yields "sensvoicesmall" and no family at all.
/// Matching is by alias, with the one name this project derives differently
/// spelled out rather than guessed at every call site.
/// </remarks>
static async Task EnrichFromCatalogAsync(string zipPath, string outPath)
{
    Manifest existing = JsonSerializer.Deserialize<Manifest>(
        await File.ReadAllTextAsync(outPath), ManifestJson.Read)
        ?? throw new InvalidDataException($"{outPath} is not a model manifest.");

    var records = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
    using (ZipArchive zip = await ZipFile.OpenReadAsync(zipPath))
    {
        foreach (ZipArchiveEntry entry in zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)))
        {
            using StreamReader reader = new(await entry.OpenAsync());
            CatalogEntry? record = JsonSerializer.Deserialize<CatalogEntry>(
                await reader.ReadToEndAsync(), ManifestJson.ReadCatalog);
            if (record is not null)
            {
                records[entry.Name[..^".json".Length]] = record;
            }
        }
    }

    await Console.Error.WriteLineAsync($"Read {records.Count} catalog records from {zipPath}.");

    var ordinal = new SortedDictionary<string, ModelEntry>(StringComparer.Ordinal);
    int matched = 0;
    foreach (KeyValuePair<string, ModelEntry> pair in existing.Models)
    {
        ordinal[pair.Key] = pair.Value;
        if (!records.TryGetValue(UpstreamName(pair.Key), out CatalogEntry? record))
        {
            continue;
        }

        matched++;
        pair.Value.Family = record.Family;
        pair.Value.Params = record.Params;
        pair.Value.UpstreamRepo = record.UpstreamRepo;
        pair.Value.UpstreamCommit = record.UpstreamCommit;
    }

    await WriteManifestAsync(outPath,
        new Manifest { DefaultQuant = existing.DefaultQuant, Models = ordinal });
    await Console.Error.WriteLineAsync(
        $"Wrote {existing.Models.Count} models to {outPath} ({matched} enriched from upstream).");
}

/// <summary>Our alias, as upstream spells it. Two aliases differ in case or punctuation.</summary>
static string UpstreamName(string alias)
    => alias switch
    {
        "sensevoicesmall" => "sensevoice-small",
        "nemotron-3-diarization" => "Nemotron-3-Diarization",
        _ => alias,
    };


/// <summary>
/// Reads a model card's <c>language</c> list out of an existing manifest.
/// </summary>
/// <remarks>
/// Separate from the catalogue pass on purpose: adding a display column must not
/// re-pin a single revision, sha256 or size. Everything else in the file is read
/// and written back untouched, through the same DTO and the same serializer the
/// catalogue pass uses, so the formatting cannot drift from it.
/// </remarks>
static async Task EnrichLanguagesAsync(HttpClient http, string path)
{
    Manifest existing = JsonSerializer.Deserialize<Manifest>(
        await File.ReadAllTextAsync(path), ManifestJson.Read)
        ?? throw new InvalidDataException($"{path} is not a model manifest.");

    // SortedDictionary deserializes with its default comparer, which is
    // culture-sensitive, while the catalogue pass writes with StringComparer.Ordinal.
    // Writing it back as loaded would reorder keys that merely happen to be written
    // the other way round — churn in a file whose whole point is stable pins.
    var ordinal = new SortedDictionary<string, ModelEntry>(StringComparer.Ordinal);
    foreach (KeyValuePair<string, ModelEntry> pair in existing.Models)
    {
        ordinal[pair.Key] = pair.Value;
    }

    existing = new Manifest { DefaultQuant = existing.DefaultQuant, Models = ordinal };

    await Console.Error.WriteLineAsync($"Reading languages for {existing.Models.Count} entries...");

    int withLanguages = 0;
    foreach (KeyValuePair<string, ModelEntry> pair in existing.Models)
    {
        string[] languages = await FetchLanguagesAsync(http, pair.Value.Repo);
        pair.Value.Languages = languages.Length > 0 ? languages : null;
        withLanguages += languages.Length > 0 ? 1 : 0;
        await Console.Error.WriteLineAsync(
            $"  + {pair.Key}  ({languages.Length} languages){(languages.Length == 0 ? "  ! none declared" : string.Empty)}");
    }

    await WriteManifestAsync(path, existing);
    await Console.Error.WriteLineAsync(
        $"Wrote {existing.Models.Count} models to {path} ({withLanguages} declare at least one language).");
}

/// <summary>
/// The languages the model card declares.
/// </summary>
/// <remarks>
/// Read from <c>cardData.language</c>, not the top-level <c>language</c>: the HF
/// API leaves that null for every repository this project tracks, while the card
/// carries the codes. The card is documentation about the model, not a guarantee
/// about what it accepts — the loaded model answers that, and the manifest is only
/// what a reader can see before downloading.
/// </remarks>
static async Task<string[]> FetchLanguagesAsync(HttpClient http, string repo)
{
    using JsonDocument doc = JsonDocument.Parse(await http.GetStringAsync($"https://huggingface.co/api/models/{repo}"));
    return ExtractLanguages(doc.RootElement);
}

static string[] ExtractLanguages(JsonElement model)
{
    if (!model.TryGetProperty("cardData", out JsonElement card)
        || !card.TryGetProperty("language", out JsonElement lang)
        || lang.ValueKind != JsonValueKind.Array)
    {
        return Array.Empty<string>();
    }

    return lang.EnumerateArray()
        .Select(e => e.GetString())
        .Where(s => !string.IsNullOrEmpty(s))
        .Select(s => s!)
        .ToArray();
}

static async Task WriteManifestAsync(string path, Manifest manifest)
{
    string json = JsonSerializer.Serialize(manifest, ManifestJson.Write);
    await File.WriteAllTextAsync(path, json + Environment.NewLine);
}

static string ExtractLicense(JsonElement model)
{
    if (!model.TryGetProperty("cardData", out JsonElement card) || !card.TryGetProperty("license", out JsonElement lic))
    {
        return ManifestConstants.Unknown;
    }

    if (lic.ValueKind == JsonValueKind.String)
    {
        return lic.GetString() ?? ManifestConstants.Unknown;
    }

    if (lic.ValueKind == JsonValueKind.Array)
    {
        return string.Join(",", lic.EnumerateArray().Select(e => e.GetString()));
    }

    return ManifestConstants.Unknown;
}

static string? ArgAfter(string flag)
{
    for (int i = 0; i < Environment.GetCommandLineArgs().Length - 1; i++)
    {
        if (Environment.GetCommandLineArgs()[i] == flag)
        {
            return Environment.GetCommandLineArgs()[i + 1];
        }
    }

    return null;
}

static string FindRepoRoot()
{
    string? dir = AppContext.BaseDirectory;
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir, "TranscribeCppSharp.slnx")))
        {
            return dir;
        }

        dir = Path.GetDirectoryName(dir);
    }

    throw new DirectoryNotFoundException("Could not find repo root (TranscribeCppSharp.slnx)");
}

// The manifest DTOs live in a named namespace rather than the global one
// (SonarCloud rule S3903). A block-scoped namespace is used because a
// file-scoped one would have to precede the top-level statements.
namespace TranscribeCppSharp.Tools.UpdateModelManifest
{
    internal static class ManifestConstants
    {
        internal const string Unknown = "unknown";
    }

    /// <summary>Shared so neither pass allocates them per manifest write.</summary>
    internal static class ManifestJson
    {
        public static readonly JsonSerializerOptions Read = new() { PropertyNameCaseInsensitive = true };

        /// <summary>
        /// Their records are snake_case (upstream_repo, upstream_commit), ours are
        /// camelCase. Case-insensitivity alone does not bridge an underscore, and the
        /// two fields silently arriving null — then vanishing under
        /// WhenWritingNull — is how that mistake passes unnoticed.
        /// </summary>
        public static readonly JsonSerializerOptions ReadCatalog = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };

        public static readonly JsonSerializerOptions Write = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
    }

    internal sealed class Manifest
    {
        public string DefaultQuant { get; set; } = string.Empty;

        public SortedDictionary<string, ModelEntry> Models { get; set; } = new(StringComparer.Ordinal);
    }

    internal sealed class ModelEntry
    {
        public string Repo { get; set; } = string.Empty;

        public string Revision { get; set; } = string.Empty;

        public string License { get; set; } = string.Empty;

        public string LicenseUrl { get; set; } = string.Empty;

        public string Quant { get; set; } = string.Empty;

        public string File { get; set; } = string.Empty;

        public string Sha256 { get; set; } = string.Empty;

        public long Size { get; set; }

        /// <summary>Languages the model card declares, or null when it declares none.</summary>
        public string[]? Languages { get; set; }

        /// <summary>Model family, from upstream's catalog — not derived from the repo name.</summary>
        public string? Family { get; set; }

        /// <summary>Parameter count, from upstream's catalog. 0 when not stated.</summary>
        public long Params { get; set; }

        /// <summary>Checkpoint the GGUF was converted from.</summary>
        public string? UpstreamRepo { get; set; }

        /// <summary>Exact commit of that checkpoint.</summary>
        public string? UpstreamCommit { get; set; }
    }

    /// <summary>Just the fields this reads; their records carry far more.</summary>
    internal sealed class CatalogEntry
    {
        public string? Family { get; set; }

        public long Params { get; set; }

        public string? UpstreamRepo { get; set; }

        public string? UpstreamCommit { get; set; }
    }

    internal sealed record HfFile(string Path, string Sha256, long Size)
    {
        public string Name => Path[(Path.LastIndexOf('/') + 1)..];

        public string Quant
        {
            get
            {
                int dash = Name.LastIndexOf('-');
                return dash >= 0 && Name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
                    ? Name[(dash + 1)..^".gguf".Length]
                    : ManifestConstants.Unknown;
            }
        }
    }
}
