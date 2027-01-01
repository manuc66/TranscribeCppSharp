using TranscribeCppSharp.Interop;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Loaded speech-to-text engine used by the controller for one model. Kept
/// behind an interface so the controller orchestration can be tested without a
/// native model or microphone.
/// </summary>
internal interface IDictationEngine : IDisposable
{
    /// <summary>Whether this model honours a configured vocabulary list.</summary>
    bool SupportsVocabulary { get; }

    /// <summary>Captures until <paramref name="cancellationToken"/> is cancelled and returns the text.</summary>
    Task<string> DictateAsync(
        int utteranceSeconds,
        Action<float>? onLevel,
        IReadOnlyList<string> vocabulary,
        string? language,
        CancellationToken cancellationToken);
}

/// <summary>Loads an <see cref="IDictationEngine"/> for a model path.</summary>
internal interface IDictationEngineLoader
{
    IDictationEngine Load(string modelPath, bool cpuOnly);
}

/// <summary>Loads the real transcribe.cpp model and wraps it in the live dictation engine.</summary>
internal sealed class NativeDictationEngineLoader : IDictationEngineLoader
{
    public IDictationEngine Load(string modelPath, bool cpuOnly)
    {
        Backends.InitDefault();
        Model model = Model.Load(modelPath, p =>
        {
            if (cpuOnly)
            {
                p.WithBackend(BackendRequest.BackendCpu);
            }
        });
        try
        {
            return new NativeDictationEngine(model);
        }
        catch
        {
            model.Dispose();
            throw;
        }
    }
}

/// <summary>Real engine backed by a loaded native <see cref="Model"/>.</summary>
internal sealed class NativeDictationEngine : IDictationEngine
{
    private readonly Model model;

    internal NativeDictationEngine(Model model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
    }

    public bool SupportsVocabulary => model.Supports(Feature.FeatureVocabulary);

    public Task<string> DictateAsync(
        int utteranceSeconds,
        Action<float>? onLevel,
        IReadOnlyList<string> vocabulary,
        string? language,
        CancellationToken cancellationToken)
        => new DictationEngine(model).DictateAsync(
            StreamCommitPolicy.StreamCommitStablePrefix,
            utteranceSeconds,
            cancellationToken,
            onLevel: onLevel,
            vocabulary: vocabulary,
            language: language);

    public void Dispose() => model.Dispose();
}
