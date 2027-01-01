using TranscribeCppSharp.Dictation;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Everything the controller needs from the outside world. The default factory
/// wires the real shortcut backend, engine loader, output pipeline, focused-app
/// detector and history store; tests pass fakes explicitly.
/// </summary>
internal sealed record DictationControllerDependencies(
    IGlobalShortcut Shortcut,
    IDictationEngineLoader EngineLoader,
    DictationOutput Output,
    TextPipeline Pipeline,
    IFocusedAppProvider? FocusProvider,
    DictationHistoryStore? HistoryStore,
    IReadOnlyList<string> StartupWarnings)
{
    internal static DictationControllerDependencies CreateDefault(DictationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var warnings = new List<string>();

        TextPipeline pipeline = TextPipeline.FromFile(options.ConfigPath, out string? configWarning);
        if (configWarning is not null)
        {
            warnings.Add(configWarning);
        }

        IFocusedAppProvider? focusProvider = FocusedAppDetector.Create(
            pipeline.Config.Apps.Count > 0,
            out string? focusWarning);
        if (focusWarning is not null)
        {
            warnings.Add(focusWarning);
        }

        DictationHistoryStore? historyStore = null;
        if (options.History)
        {
            try
            {
                historyStore = new DictationHistoryStore(DictationHistoryPath.ResolveDefault());
            }
            catch (InvalidOperationException ex)
            {
                warnings.Add($"Dictation history disabled: {ex.Message}");
            }
        }

        DictationOutput output = DictationOutput.Create(options.AutoPaste);
        IGlobalShortcut shortcut = ShortcutFactory.Create(options.Mode);
        return new DictationControllerDependencies(
            shortcut,
            new NativeDictationEngineLoader(),
            output,
            pipeline,
            focusProvider,
            historyStore,
            warnings);
    }
}
