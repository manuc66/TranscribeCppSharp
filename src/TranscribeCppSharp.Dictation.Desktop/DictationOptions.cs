namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Parsed command-line options of the desktop dictation app.</summary>
internal sealed record DictationOptions(
    string ModelPath,
    bool CpuOnly,
    int UtteranceSeconds,
    ShortcutMode Mode,
    bool AutoPaste,
    string? ConfigPath = null,
    bool History = true,
    bool VadEnabled = false,
    string? VadModel = null)
{
    internal const string DefaultModelPath = "test-models/moonshine-streaming-tiny-Q8_0.gguf";
    internal const int DefaultUtteranceSeconds = 15;
    internal const string DefaultVadModel = "silero-vad-v6.2";

    /// <summary>
    /// Parses the flags accepted by the tray app. Unknown flags and missing
    /// values are ignored; <paramref name="modelEnvironment"/> (the
    /// <c>TRANSCRIBE_DICTATION_MODEL</c> variable) wins over <c>--model</c>
    /// when it is not null, matching the previous behaviour.
    /// </summary>
    internal static DictationOptions Parse(string?[]? args, string? modelEnvironment = null)
    {
        string modelPath = DefaultModelPath;
        bool cpuOnly = false;
        int utteranceSeconds = DefaultUtteranceSeconds;
        ShortcutMode mode = ShortcutMode.Toggle;
        bool autoPaste = true;
        bool history = true;
        string? configPath = null;
        bool vadEnabled = false;
        string? vadModel = null;

        string?[] actualArgs = args ?? [];
        for (int i = 0; i < actualArgs.Length; i++)
        {
            switch (actualArgs[i])
            {
                case "--model" when HasValue(actualArgs, i):
                    modelPath = actualArgs[++i]!;
                    break;
                case "--cpu":
                    cpuOnly = true;
                    break;
                case "--utterance" when HasValue(actualArgs, i):
                    utteranceSeconds = int.TryParse(actualArgs[++i], out int parsed)
                        && parsed >= 0
                        && parsed <= 60
                            ? parsed
                            : DefaultUtteranceSeconds;
                    break;
                case "--mode" when HasValue(actualArgs, i):
                    string modeText = actualArgs[++i]!;
                    if (string.Equals(modeText, "hold", StringComparison.OrdinalIgnoreCase))
                    {
                        mode = ShortcutMode.Hold;
                    }
                    else if (string.Equals(modeText, "toggle", StringComparison.OrdinalIgnoreCase))
                    {
                        mode = ShortcutMode.Toggle;
                    }

                    break;
                case "--no-paste":
                    autoPaste = false;
                    break;
                case "--config" when HasValue(actualArgs, i):
                    configPath = actualArgs[++i]!;
                    break;
                case "--no-history":
                    history = false;
                    break;
                case "--vad":
                    vadEnabled = true;
                    break;
                case "--vad-model" when HasValue(actualArgs, i):
                    vadModel = actualArgs[++i]!;
                    vadEnabled = true;
                    break;
            }
        }

        return new DictationOptions(
            modelEnvironment ?? modelPath,
            cpuOnly,
            utteranceSeconds,
            mode,
            autoPaste,
            configPath,
            history,
            vadEnabled,
            vadModel);
    }

    private static bool HasValue(string?[] args, int flagIndex)
        => flagIndex + 1 < args.Length
            && args[flagIndex + 1] is { } value
            && !value.StartsWith("--", StringComparison.Ordinal);
}
