using System.Diagnostics;
using System.Globalization;
using System.Text;
using TranscribeCppSharp.SharedSource;

namespace SystemAudioCapturePoc;

/// <summary>
/// Captures the Linux playback monitor with ffmpeg, writing raw f32le PCM to
/// stdout at 16 kHz mono.
/// </summary>
/// <remarks>
/// The default input is PulseAudio/PipeWire's <c>@DEFAULT_MONITOR@</c> source.
/// <c>TRANSCRIBE_SYSTEM_AUDIO_FORMAT</c> and <c>TRANSCRIBE_SYSTEM_AUDIO_DEVICE</c>
/// override the ffmpeg input format and device; <c>TRANSCRIBE_FFMPEG</c> names an
/// absolute trusted ffmpeg path. Device discovery stays outside the POC: the
/// monitor source name is whatever the running Pulse/PipeWire server exposes.
/// </remarks>
internal sealed class FfmpegSystemAudioCapture : ISystemAudioCapture
{
    private const int SampleRate = 16000;
    private const int MaxPendingBytes = 1 << 20;
    private const string FfmpegOverrideVariable = "TRANSCRIBE_FFMPEG";

    private readonly object _gate = new();
    private readonly List<byte> _pending = [];
    private readonly StringBuilder _errors = new();
    private Process? _ffmpeg;
    private CancellationTokenSource? _pumpCts;
    private bool _disposed;

    public string Description => $"ffmpeg ({Format()} input: {Device()})";

    public void StartCapture()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ffmpeg is not null)
        {
            return;
        }

        lock (_gate)
        {
            _pending.Clear();
            _errors.Clear();
        }

        var psi = new ProcessStartInfo
        {
            FileName = ResolveFfmpeg(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        foreach (string argument in Arguments())
        {
            psi.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start ffmpeg for system audio capture.");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"Could not start ffmpeg for system audio capture: {ex.Message}", ex);
        }

        var cts = new CancellationTokenSource();
        _ffmpeg = process;
        _pumpCts = cts;

        // Both pumps end when the process ends or the token is cancelled; failures
        // are reported from ReadAvailable via the exit code and stderr.
        _ = PumpAsync(process.StandardOutput.BaseStream, cts.Token);
        _ = ReadErrorsAsync(process.StandardError, cts.Token);
    }

    public void StopCapture()
    {
        Process? process = _ffmpeg;
        _ffmpeg = null;
        if (process is null)
        {
            return;
        }

        _pumpCts?.Cancel();
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process ended between the check and the kill.
        }

        process.WaitForExit((int)TimeSpan.FromSeconds(2).TotalMilliseconds);
        process.Dispose();
        _pumpCts?.Dispose();
        _pumpCts = null;

        lock (_gate)
        {
            _pending.Clear();
            _errors.Clear();
        }
    }

    public float[] ReadAvailable()
    {
        ThrowIfCaptureFailed();

        lock (_gate)
        {
            int usable = _pending.Count - (_pending.Count % sizeof(float));
            if (usable == 0)
            {
                return [];
            }

            var bytes = new byte[usable];
            _pending.CopyTo(0, bytes, 0, usable);
            _pending.RemoveRange(0, usable);

            var samples = new float[usable / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, samples, 0, usable);
            return samples;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopCapture();
        GC.SuppressFinalize(this);
    }

    private static string Format()
        => Environment.GetEnvironmentVariable("TRANSCRIBE_SYSTEM_AUDIO_FORMAT") ?? "pulse";

    private static string Device()
        => Environment.GetEnvironmentVariable("TRANSCRIBE_SYSTEM_AUDIO_DEVICE") ?? "@DEFAULT_MONITOR@";

    private static string[] Arguments()
        =>
        [
            "-nostdin", "-hide_banner", "-v", "error",
            "-f", Format(), "-i", Device(),
            "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "f32le", "-",
        ];

    private static string ResolveFfmpeg()
    {
        string? resolved = SafeToolResolver.Resolve("ffmpeg", FfmpegOverrideVariable);
        if (resolved is not null)
        {
            return resolved;
        }

        throw new InvalidOperationException(
            $"'ffmpeg' was not found in a trusted PATH location. Set {FfmpegOverrideVariable} to an absolute path "
            + "to a trusted executable.");
    }

    private async Task PumpAsync(Stream stdout, CancellationToken token)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                int read = await stdout.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                lock (_gate)
                {
                    _pending.AddRange(buffer.AsSpan(0, read));
                    int excess = _pending.Count - MaxPendingBytes;
                    if (excess > 0)
                    {
                        _pending.RemoveRange(0, excess);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Stop cancelled the pump, or ffmpeg ended and the stream was disposed.
            // ThrowIfCaptureFailed reports a nonzero exit from the code and stderr.
        }
    }

    private async Task ReadErrorsAsync(StreamReader stderr, CancellationToken token)
    {
        try
        {
            string text = await stderr.ReadToEndAsync(token).ConfigureAwait(false);
            lock (_gate)
            {
                _errors.Append(text);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Stop cancelled the read, or ffmpeg ended and the reader was disposed.
        }
    }

    private void ThrowIfCaptureFailed()
    {
        Process? process = _ffmpeg;
        if (process is null)
        {
            return;
        }

        bool exited;
        try
        {
            exited = process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (!exited || process.ExitCode == 0)
        {
            return;
        }

        string stderr;
        lock (_gate)
        {
            stderr = _errors.ToString().Trim();
        }

        throw new InvalidOperationException(
            $"system audio capture stopped: ffmpeg exited with code {process.ExitCode}"
            + (stderr.Length == 0 ? string.Empty : $" ({stderr})")
            + ". Check TRANSCRIBE_SYSTEM_AUDIO_FORMAT/TRANSCRIBE_SYSTEM_AUDIO_DEVICE and that a playback monitor source exists.");
    }
}
