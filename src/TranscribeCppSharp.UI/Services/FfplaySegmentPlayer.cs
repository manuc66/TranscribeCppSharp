using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.UI.Services;

/// <summary>Plays one transcript segment's audio.</summary>
public interface ISegmentPlayer
{
    /// <summary>
    /// Starts playing <paramref name="audioPath"/> from <paramref name="start"/> to
    /// <paramref name="endTime"/>. Returns false with a message when it cannot.
    /// </summary>
    bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure);
}

/// <summary>
/// Optional playback lifecycle for an <see cref="ISegmentPlayer"/>.
/// </summary>
/// <remarks>
/// A player that only implements <see cref="ISegmentPlayer"/> still works; the
/// review panel can select the row it was asked to play but has no honest way to
/// know when the excerpt ended. <see cref="FfplaySegmentPlayer"/> implements this
/// from the <c>ffplay</c> process lifetime, not from an audio clock: the event
/// says the process ended (naturally or because it was stopped/replaced), not
/// where the playback head is.
/// </remarks>
public interface ISegmentPlaybackControl
{
    /// <summary>Raised when the current excerpt is no longer playing.</summary>
    event Action? PlaybackEnded;

    /// <summary>
    /// Raised with the media-timeline clock the player reports while an excerpt
    /// plays. It is the player's own clock, not a sample-accurate probe; a player
    /// that does not report one simply never raises this.
    /// </summary>
    event Action<TimeSpan>? PositionChanged;

    /// <summary>Whether an excerpt process is currently running.</summary>
    bool IsPlaying { get; }

    /// <summary>Stops the current excerpt, if any.</summary>
    void StopPlayback();
}

/// <summary>
/// Plays a segment with <c>ffplay</c>, the player that ships with ffmpeg.
/// </summary>
/// <remarks>
/// The app already depends on ffmpeg for non-WAV input and the microphone, but
/// <c>ffplay</c> is a separate executable: on a machine with only the encoder it
/// is absent, and the caller gets a sentence rather than a silent no-op. Starting
/// a second segment stops the first, so two excerpts never play over each other.
/// </remarks>
public sealed class FfplaySegmentPlayer : ISegmentPlayer, ISegmentPlaybackControl
{
    private static readonly Regex PositionPattern = new(
        @"(?<seconds>-?\d+(?:\.\d+)?)\s+M-A:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private Process? _process;

    /// <inheritdoc/>
    public event Action? PlaybackEnded;

    /// <inheritdoc/>
    public event Action<TimeSpan>? PositionChanged;

    /// <inheritdoc/>
    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                if (_process is null)
                {
                    return false;
                }

                try
                {
                    return !_process.HasExited;
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
                {
                    return false;
                }
            }
        }
    }

    /// <inheritdoc/>
    public bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure)
    {
        failure = null;

        if (!File.Exists(audioPath))
        {
            failure = $"the audio file is not there: {audioPath}";
            return false;
        }

        string? ffplay = ResolveFfplay();
        if (ffplay is null)
        {
            failure = "ffplay was not found in PATH (trusted locations only). Set TRANSCRIBE_FFPLAY to an absolute "
                + "path to a trusted executable; it ships with ffmpeg. Install ffmpeg to play excerpts.";
            return false;
        }

        StopPlayback();

        var info = new ProcessStartInfo(ffplay)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (string argument in BuildArguments(audioPath, start, endTime))
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            Process? started = Process.Start(info);
            if (started is null)
            {
                failure = "ffplay could not be started.";
                return false;
            }

            lock (_gate)
            {
                _process = started;
            }

            started.EnableRaisingEvents = true;
            started.Exited += (_, _) => OnProcessExited(started);

            // The process can end between Start and the subscription above; the
            // check closes that window rather than leaving a stale "playing".
            if (started.HasExited)
            {
                OnProcessExited(started);
            }

            StartPositionPump(started);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            failure = ex.Message;
            return false;
        }
    }

    /// <inheritdoc/>
    public void StopPlayback()
    {
        Process? process;
        lock (_gate)
        {
            process = _process;
            _process = null;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException)
        {
            // The process ended between the check and the kill: nothing to stop.
        }

        process.Dispose();
        PlaybackEnded?.Invoke();
    }

    /// <summary>
    /// The ffplay arguments for one excerpt. A list rather than a command line, so a
    /// path with spaces or quotes needs no escaping.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(string audioPath, TimeSpan start, TimeSpan endTime)
    {
        double from = Math.Max(0, start.TotalSeconds);
        double duration = Math.Max(0.1, (endTime - start).TotalSeconds);
        return
        [
            "-nodisp",
            "-autoexit",
            "-loglevel", "error",
            "-stats",
            "-protocol_whitelist", "file",
            "-ss", from.ToString("0.###", CultureInfo.InvariantCulture),
            "-t", duration.ToString("0.###", CultureInfo.InvariantCulture),
            audioPath,
        ];
    }

    /// <summary>
    /// Parses one ffplay status line for its media-timeline clock. Returns false
    /// for the header/other lines, which carry no <c>M-A:</c> field.
    /// </summary>
    internal static bool TryParsePosition(string line, out TimeSpan position)
    {
        position = default;
        Match match = PositionPattern.Match(line);
        if (!match.Success
            || !double.TryParse(
                match.Groups["seconds"].Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double seconds)
            || double.IsNaN(seconds)
            || double.IsInfinity(seconds))
        {
            return false;
        }

        // ffplay can print a tiny negative value before the clock starts; the
        // media timeline cannot go before the file.
        position = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return true;
    }

    private void StartPositionPump(Process process)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                StreamReader reader = process.StandardError;
                char[] buffer = new char[512];
                var line = new StringBuilder();
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    for (int i = 0; i < read; i++)
                    {
                        char c = buffer[i];
                        if (c is '\r' or '\n')
                        {
                            if (line.Length > 0)
                            {
                                HandlePositionLine(process, line.ToString());
                                line.Clear();
                            }
                        }
                        else if (line.Length < 4096)
                        {
                            line.Append(c);
                        }
                    }
                }

                if (line.Length > 0)
                {
                    HandlePositionLine(process, line.ToString());
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException
                                          or ObjectDisposedException or InvalidOperationException)
            {
                // The process ended or was stopped while the pump was reading.
            }
        });
    }

    private void HandlePositionLine(Process process, string line)
    {
        if (!TryParsePosition(line, out TimeSpan position))
        {
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_process, process))
            {
                return;
            }
        }

        PositionChanged?.Invoke(position);
    }

    private void OnProcessExited(Process process)
    {
        bool ended = false;
        lock (_gate)
        {
            if (ReferenceEquals(_process, process))
            {
                _process = null;
                ended = true;
            }
        }

        process.Dispose();
        if (ended)
        {
            PlaybackEnded?.Invoke();
        }
    }

    /// <summary>The trusted ffplay executable, or null when it is not installed.</summary>
    private static string? ResolveFfplay()
    {
        string executable = OperatingSystem.IsWindows() ? "ffplay.exe" : "ffplay";
        return SafeToolResolver.Resolve(executable, "TRANSCRIBE_FFPLAY");
    }
}
