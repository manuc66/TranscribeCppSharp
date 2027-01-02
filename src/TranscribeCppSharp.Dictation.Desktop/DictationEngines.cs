using TranscribeCppSharp.Dictation.Vad;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>VAD model loading settings for one dictation engine load.</summary>
internal sealed record VadLoadSettings(bool Enabled, string ModelSpec, VadEndpointOptions? EndpointOptions = null);

/// <summary>
/// Loaded speech-to-text engine used by the controller for one model. Kept
/// behind an interface so the controller orchestration can be tested without a
/// native model or microphone.
/// </summary>
internal interface IDictationEngine : IDisposable
{
    /// <summary>Whether this model honours a configured vocabulary list.</summary>
    bool SupportsVocabulary { get; }

    /// <summary>Non-fatal warning produced while loading optional components (VAD).</summary>
    string? LoadWarning { get; }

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
    IDictationEngine Load(string modelPath, bool cpuOnly, VadLoadSettings? vad = null);
}

/// <summary>Loads the real transcribe.cpp model and wraps it in the live dictation engine.</summary>
internal sealed class NativeDictationEngineLoader : IDictationEngineLoader
{
    public IDictationEngine Load(string modelPath, bool cpuOnly, VadLoadSettings? vad = null)
    {
        Backends.InitDefault();
        Model model = Model.Load(modelPath, p =>
        {
            if (cpuOnly)
            {
                p.WithBackend(BackendRequest.BackendCpu);
            }
        });

        Model? vadModel = null;
        VadSession? vadSession = null;
        IVoiceEndpointDetector? endpointDetector = null;
        string? vadWarning = null;

        if (vad is { Enabled: true })
        {
            try
            {
                string vadPath = ModelStore.Resolve(vad.ModelSpec, quant: null, TextWriter.Null);
                vadModel = Model.Load(vadPath, p =>
                {
                    if (cpuOnly)
                    {
                        p.WithBackend(BackendRequest.BackendCpu);
                    }
                });
                if (!vadModel.Roles.HasFlag(TranscribeRole.Vad))
                {
                    throw new InvalidOperationException($"{vad.ModelSpec} does not serve the VAD role.");
                }

                VadSession.VadInfo info = vadModel.GetVadInfo();
                vadSession = vadModel.CreateVadSession();
                endpointDetector = new SileroVadEndpointDetector(
                    vadSession,
                    info.FrameSamples,
                    info.SampleRate,
                    vad.EndpointOptions ?? new VadEndpointOptions());
            }
            catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or DllNotFoundException or FileNotFoundException or IOException or UnauthorizedAccessException)
            {
                // VAD is optional: dictation keeps working with the time-based
                // utterance rotation, and the user gets a truthful warning.
                vadWarning = $"VAD endpointing unavailable ({ex.Message}); using timed utterance boundaries.";
                vadSession?.Dispose();
                vadModel?.Dispose();
                vadSession = null;
                vadModel = null;
                endpointDetector = null;
            }
        }

        try
        {
            return new NativeDictationEngine(model, endpointDetector, vadSession, vadModel, vadWarning);
        }
        catch
        {
            vadSession?.Dispose();
            vadModel?.Dispose();
            model.Dispose();
            throw;
        }
    }
}

/// <summary>Real engine backed by a loaded native <see cref="Model"/>.</summary>
internal sealed class NativeDictationEngine : IDictationEngine
{
    private readonly Model model;
    private readonly VadSession? vadSession;
    private readonly Model? vadModel;
    private readonly IVoiceEndpointDetector? endpointDetector;

    internal NativeDictationEngine(
        Model model,
        IVoiceEndpointDetector? endpointDetector = null,
        VadSession? vadSession = null,
        Model? vadModel = null,
        string? loadWarning = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        this.endpointDetector = endpointDetector;
        this.vadSession = vadSession;
        this.vadModel = vadModel;
        LoadWarning = loadWarning;
    }

    public bool SupportsVocabulary => model.Supports(Feature.FeatureVocabulary);

    public string? LoadWarning { get; }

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
            language: language,
            endpointDetector: endpointDetector);

    public void Dispose()
    {
        vadSession?.Dispose();
        vadModel?.Dispose();
        model.Dispose();
    }
}
