// Local live dictation POC: microphone -> transcribe.cpp streaming -> clipboard.
//
// Push-to-talk, global hotkey and tray are NOT implemented here yet: this POC
// verifies the capture/stream/clipboard pipeline on Linux and Windows. On Linux
// Wayland, xdg-desktop-portal GlobalShortcuts requires a registered app id, so
// the hotkey belongs to the packaged app rather than a bare console project.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DictationPoc;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Services;

const int DefaultSeconds = 10;
const int DefaultUtteranceSeconds = 15;
const string DefaultModel = "test-models/moonshine-streaming-tiny-Q8_0.gguf";

string modelPath = DefaultModel;
double maxSeconds = DefaultSeconds;
int utteranceSeconds = DefaultUtteranceSeconds;
StreamCommitPolicy commitPolicy = StreamCommitPolicy.StreamCommitStablePrefix;
string? jsonPath = null;
bool copyToClipboard = true;
bool quiet = false;
bool cpuOnly = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--model" when i + 1 < args.Length:
            modelPath = args[++i];
            break;
        case "--seconds" when i + 1 < args.Length:
            if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out maxSeconds)
                || maxSeconds <= 0 || maxSeconds > 60)
            {
                return Fail("--seconds must be above 0 and at most 60 for this POC.");
            }

            break;
        case "--utterance" when i + 1 < args.Length:
            if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out utteranceSeconds)
                || utteranceSeconds < 0 || utteranceSeconds > 60)
            {
                return Fail("--utterance must be between 0 (disabled) and 60 seconds.");
            }

            break;
        case "--commit" when i + 1 < args.Length:
            commitPolicy = args[++i] switch
            {
                "auto" => StreamCommitPolicy.StreamCommitAuto,
                "finalize" => StreamCommitPolicy.StreamCommitOnFinalize,
                "stable-prefix" => StreamCommitPolicy.StreamCommitStablePrefix,
                _ => StreamCommitPolicy.StreamCommitStablePrefix,
            };
            break;
        case "--out" when i + 1 < args.Length:
            jsonPath = args[++i];
            break;
        case "--no-clipboard":
            copyToClipboard = false;
            break;
        case "--quiet":
            quiet = true;
            break;
        case "--cpu":
            cpuOnly = true;
            break;
        case "--help":
            PrintUsage();
            return 0;
        default:
            PrintUsage();
            return 2;
    }
}

if (!File.Exists(modelPath))
{
    return Fail($"Model not found: {modelPath}. Pass --model <path-to-streaming-gguf>.");
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

Backends.InitDefault();
Model model;
try
{
    model = Model.Load(modelPath, p =>
    {
        if (cpuOnly)
        {
            p.WithBackend(BackendRequest.BackendCpu);
        }
    });
}
catch (Exception ex) when (ex is TranscribeException or DllNotFoundException or InvalidOperationException)
{
    return Fail($"Could not load the model: {ex.Message}");
}

using (model)
{
    try
    {
        using var session = model.CreateSession();
        using var stream = session.CreateStream();
        using var microphone = new MicrophoneCapture();
        var rotation = new UtteranceRotation(utteranceSeconds);

        stream.Begin(null, sp => sp.WithCommitPolicy(commitPolicy));
        microphone.Start();

        string lastCommitted = string.Empty;
        string lastTentative = string.Empty;
        var wall = Stopwatch.StartNew();

        try
        {
            while (!cancel.IsCancellationRequested && wall.Elapsed.TotalSeconds < maxSeconds)
            {
                float[] samples = microphone.ReadAvailable();
                if (samples.Length > 0)
                {
                    stream.Feed(samples);
                }

                StreamTextResult current = stream.GetCurrentText();
                string committed = rotation.ClosedCommittedText + current.CommittedText;
                if (!quiet && (committed != lastCommitted || current.TentativeText != lastTentative))
                {
                    Console.WriteLine($"committed: {committed}");
                    Console.WriteLine($"tentative: {current.TentativeText}");
                    lastCommitted = committed;
                    lastTentative = current.TentativeText;
                }

                if (samples.Length > 0 && rotation.AddFed(samples.Length))
                {
                    stream.Complete();
                    rotation.Close(stream.GetCurrentText().CommittedText);
                    stream.Reset();
                    stream.Begin(null, sp => sp.WithCommitPolicy(commitPolicy));
                }

                await System.Threading.Tasks.Task.Delay(50);
            }

            stream.Complete();
        }
        finally
        {
            microphone.Stop();
        }

        string finalText = (rotation.ClosedCommittedText + stream.GetCurrentText().FullText).Trim();
        var payload = new
        {
            text = finalText,
            model = modelPath,
            audioSeconds = Math.Round(wall.Elapsed.TotalSeconds, 3),
            commitPolicy = commitPolicy.ToString(),
            utteranceSeconds,
            capturedAt = DateTimeOffset.UtcNow,
        };

        if (jsonPath is not null)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(jsonPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }

        Console.WriteLine($"final    : {finalText}");
        Console.WriteLine($"duration : {payload.audioSeconds.ToString("0.00", CultureInfo.InvariantCulture)} s");

        if (finalText.Length == 0)
        {
            Console.Error.WriteLine("No text was transcribed; nothing was copied to the clipboard.");
            return 1;
        }

        if (copyToClipboard)
        {
            try
            {
                ClipboardWriter.Write(finalText);
                Console.WriteLine("clipboard: copied");
            }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
            {
                Console.Error.WriteLine($"clipboard: {ex.Message}");
                return 1;
            }
        }

        return 0;
    }
    catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or OperationCanceledException)
    {
        return Fail($"Dictation failed: {ex.Message}");
    }
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

static void PrintUsage()
{
    Console.WriteLine("usage: DictationPoc [--model <gguf>] [--seconds N] [--utterance N]");
    Console.WriteLine("                    [--commit auto|finalize|stable-prefix] [--out result.json]");
    Console.WriteLine("                    [--cpu] [--no-clipboard] [--quiet]");
    Console.WriteLine();
    Console.WriteLine("The microphone source follows the app's TRANSCRIBE_MIC_FORMAT and");
    Console.WriteLine("TRANSCRIBE_MIC_DEVICE overrides; TRANSCRIBE_FFMPEG names a trusted ffmpeg.");
}
