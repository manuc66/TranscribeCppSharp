namespace TranscribeCppSharp.SharedSource;

using System;
using System.IO;

/// <summary>
/// Keeps a path derived from data inside a directory the caller already chose.
/// </summary>
/// <remarks>
/// This is a lexical containment check: <see cref="Path.GetFullPath(string)"/>
/// normalises ".." but does not follow symbolic links. It is for paths taken
/// from a corpus manifest or a persisted entry, not for paths typed by the user
/// in a file picker or on the command line, which are allowed to name any file.
/// </remarks>
internal static class ContainedPath
{
    /// <summary>
    /// Resolves <paramref name="relativePath"/> against <paramref name="root"/>
    /// and refuses rooted paths and paths that climb out of the root.
    /// </summary>
    internal static string Resolve(string root, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException(
                $"refusing to use rooted path '{relativePath}': expected a path under '{root}'.",
                nameof(relativePath));
        }

        string fullRoot = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return RequireUnder(fullRoot, Path.Combine(fullRoot, relativePath));
    }

    /// <summary>
    /// Returns <paramref name="candidate"/> in full form, or throws when it is
    /// outside <paramref name="root"/>. Unlike <see cref="Resolve"/>, the
    /// candidate may be absolute (for example a stored history file path).
    /// </summary>
    internal static string RequireUnder(string root, string candidate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate);

        string full = Path.GetFullPath(candidate);
        string fullRoot = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string prefix = fullRoot + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (full.Length <= prefix.Length
            || !full.StartsWith(prefix, comparison))
        {
            throw new ArgumentException(
                $"refusing to use '{candidate}': it resolves outside '{root}'.",
                nameof(candidate));
        }

        return full;
    }
}
