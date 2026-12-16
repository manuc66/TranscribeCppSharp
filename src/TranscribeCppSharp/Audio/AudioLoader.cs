// Audio loading: a 16 kHz mono 16-bit WAV is read directly, anything else
// (ogg, mp3, m4a, …) is decoded by ffmpeg, which must be on PATH. The fallback
// exists because the native library only takes raw 16 kHz mono float PCM.

namespace TranscribeCppSharp.Audio;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TranscribeCppSharp.SharedSource;

/// <summary>
/// Opens the input audio as a random-access source of 16 kHz mono float PCM.
/// Throws <see cref="AudioLoadException"/> when the file is neither a readable WAV nor decodable
/// by ffmpeg.
/// </summary>
public static class AudioLoader
{
    /// <summary>
    /// Opens the input audio as a random-access source of 16 kHz mono float PCM.
    /// </summary>
    public static PcmSource Open(string path)
    {
        try
        {
            WavPcmSource? wav = WavPcmSource.TryOpen(path);
            if (wav is not null)
            {
                return wav;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException
                                      or UnauthorizedAccessException)
        {
            // Not a 16 kHz mono 16-bit WAV (or not readable at all): any other
            // format is decoded with ffmpeg.
        }

        return DecodeToSourceWithFfmpeg(path);
    }

    /// <summary>
    /// Loads the whole input as 16 kHz mono float PCM.
    /// </summary>
    public static float[] Load(string path)
    {
        using PcmSource source = Open(path);
        return source.ReadWindow(0, (int)Math.Min(source.LengthSamples, int.MaxValue));
    }

    /// <summary>
    /// Decodes <paramref name="path"/> with ffmpeg into 16 kHz mono f32 PCM,
    /// bypassing the direct WAV reader.
    /// </summary>
    /// <remarks>
    /// Public rather than private so tests can drive the decode path directly:
    /// <see cref="Load"/> short-circuits a 16 kHz mono WAV to the direct reader,
    /// which is the comparison these tests need and is otherwise unreachable
    /// from outside this class.
    /// </remarks>
    public static float[] DecodeWithFfmpeg(string path)
    {
        using FfmpegPcmSource source = DecodeToSourceWithFfmpeg(path);
        return source.ReadWindow(0, (int)Math.Min(source.LengthSamples, int.MaxValue));
    }

    private const string FfmpegOverrideVariable = "TRANSCRIBE_FFMPEG";

    private static string ResolveTool(string name)
    {
        string executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return SafeToolResolver.Resolve(executable, FfmpegOverrideVariable)
            ?? throw new AudioLoadException(
                $"'{name}' was not found in PATH (trusted locations only). Set {FfmpegOverrideVariable} to an absolute "
                + "path to a trusted executable, install ffmpeg, or convert the audio first: "
                + "ffmpeg -i input.mp3 -ar 16000 -ac 1 output.wav");
    }

    private static FfmpegPcmSource DecodeToSourceWithFfmpeg(string path)
    {
        // Before creating anything: remove what a previous run could not. The
        // decoded PCM is the audio itself, so debris is not just disk usage.
        StagingFile.SweepOnce();

        string temp = StagingFile.NewPath();

        try
        {
            // Reserve the file owner-only before ffmpeg opens it: "-y" truncates
            // the existing file in place and keeps its mode, so the decoded
            // audio is never readable by another local user.
            using (FileStream reserved = PrivateTempFile.Create(temp))
            {
                // Nothing to write: creating the file here is what fixes its 0600
                // mode, and ffmpeg's "-y" below truncates it in place.
            }

            var psi = new ProcessStartInfo(ResolveTool("ffmpeg"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string argument in BuildDecodeArguments(path, temp))
            {
                psi.ArgumentList.Add(argument);
            }

            Process proc;
            try
            {
                proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start ffmpeg.");
            }
            catch (Exception ex) when (ex is not AudioLoadException)
            {
                throw new AudioLoadException($"Could not start ffmpeg: {ex.Message}", ex);
            }

            using (proc)
            {
                proc.WaitForExit();

                if (proc.ExitCode != 0)
                {
                    throw new AudioLoadException(
                        $"could not decode {path}: it is not a 16 kHz mono 16-bit WAV and ffmpeg could not decode it either. "
                        + "Convert it first (ffmpeg -i input -ar 16000 -ac 1 output.wav) or install ffmpeg.");
                }
            }

            return OpenF32File(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StagingFile.Release(temp);
            throw new AudioLoadException($"could not decode {path}: ffmpeg ran but its output could not be staged in the temporary directory ({temp}): {ex.Message}", ex);
        }
        catch
        {
            StagingFile.Release(temp);
            throw;
        }
    }

    /// <summary>
    /// The ffmpeg arguments that decode <paramref name="input"/> to raw f32 PCM.
    /// </summary>
    /// <remarks>
    /// A list rather than a command line: the input and the output are paths,
    /// and a path is not something to quote by hand. A name containing a quote
    /// used to end the quoted argument, and on Windows the quoting rules of
    /// <see cref="ProcessStartInfo.Arguments"/> let a crafted name move the
    /// following arguments; <see cref="ProcessStartInfo.ArgumentList"/> passes
    /// each element as one argument, with no parsing on either side.
    /// </remarks>
    /// <param name="input">The audio file to decode.</param>
    /// <param name="output">Where the raw f32 PCM goes.</param>
    /// <returns>The arguments, in order.</returns>
    internal static IReadOnlyList<string> BuildDecodeArguments(string input, string output) =>
    [
        "-nostdin",
        "-protocol_whitelist", "file",
        "-v", "error",
        "-y",
        "-i", input,
        "-ar", "16000",
        "-ac", "1",
        "-f", "f32le",
        output,
    ];

    private static FfmpegPcmSource OpenF32File(string temp, string source)
    {
        var info = new FileInfo(temp);
        if (!info.Exists)
        {
            StagingFile.Release(temp);
            throw new AudioLoadException($"ffmpeg reported success but produced no output for {source}.");
        }

        long length = info.Length;
        if (length % sizeof(float) != 0)
        {
            StagingFile.Release(temp);
            throw new AudioLoadException($"ffmpeg returned a truncated PCM stream for {source}.");
        }

        if (length / sizeof(float) > int.MaxValue)
        {
            StagingFile.Release(temp);
            throw new AudioLoadException(
                $"{source} decodes to {length / sizeof(float)} samples, which is more than this tool can index.");
        }

        // Register before opening: on Unix the open removes the name, so a later
        // registration by path would have nothing to find.
        StagingFile.RegisterCleanup(temp);
        FileStream stream = StagingFile.OpenForReading(temp);
        return new FfmpegPcmSource(temp, stream, length / sizeof(float));
    }
}
