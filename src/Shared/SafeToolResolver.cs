namespace TranscribeCppSharp.SharedSource;

using System;
using System.IO;

/// <summary>
/// Resolves an external tool from a trusted location instead of the first name
/// found on PATH. An explicit absolute override may be supplied by environment
/// variable. On Unix, PATH entries and executables writable by other users are
/// ignored.
/// </summary>
/// <remarks>
/// PATH is process input just like an argument: a relative entry, the current
/// directory, or a world-writable directory lets another local account choose
/// which binary this process runs. The resolver refuses those entries. The
/// explicit override is for deployments that install ffmpeg somewhere else; it
/// is trusted because the caller's environment is already part of the process
/// boundary, but it must still be an absolute path to a non-world-writable file.
/// </remarks>
internal static class SafeToolResolver
{
    internal static string? Resolve(string executableName, string? overrideEnvironmentVariable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableName);

        if (!string.IsNullOrEmpty(overrideEnvironmentVariable))
        {
            string? configured = Environment.GetEnvironmentVariable(overrideEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return IsTrustedExecutable(configured) ? Path.GetFullPath(configured) : null;
            }
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(entry))
            {
                continue;
            }

            string candidate = Path.Combine(entry, executableName);
            if (IsTrustedExecutable(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static bool IsTrustedExecutable(string candidate)
    {
        try
        {
            if (!Path.IsPathFullyQualified(candidate) || !File.Exists(candidate) || Directory.Exists(candidate))
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                return true;
            }

            UnixFileMode mode = File.GetUnixFileMode(candidate);
            UnixFileMode forbiddenFile =
                UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.SetUser | UnixFileMode.SetGroup;
            if ((mode & forbiddenFile) != 0
                || (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            {
                return false;
            }

            string? directory = Path.GetDirectoryName(Path.GetFullPath(candidate));
            if (string.IsNullOrEmpty(directory))
            {
                return false;
            }

            UnixFileMode directoryMode = File.GetUnixFileMode(directory);
            return (directoryMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
