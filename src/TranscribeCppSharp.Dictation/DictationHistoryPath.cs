namespace TranscribeCppSharp.Dictation;

/// <summary>Platform family used to resolve the history directory.</summary>
public enum HistoryOs
{
    /// <summary>Linux and other Unix-like platforms using XDG directories.</summary>
    Linux,

    /// <summary>Windows using LOCALAPPDATA.</summary>
    Windows,

    /// <summary>Other platforms, resolved like Linux.</summary>
    Other,
}

/// <summary>
/// Pure resolution of the dictation history directory. An explicit directory
/// or the environment override wins; otherwise the per-user data directory is
/// used: Linux/other <c>$XDG_DATA_HOME/TranscribeCppSharp/dictation-history</c>
/// when the variable is absolute, else <c>~/.local/share/...</c>; Windows
/// <c>%LOCALAPPDATA%\TranscribeCppSharp\dictation-history</c>, else
/// <c>%USERPROFILE%\AppData\Local\...</c>.
/// </summary>
public static class DictationHistoryPath
{
    /// <summary>Application directory under the user's data directory.</summary>
    public const string AppDirectoryName = "TranscribeCppSharp";

    /// <summary>History directory name.</summary>
    public const string DirectoryName = "dictation-history";

    /// <summary>Environment variable that overrides the history directory.</summary>
    public const string OverrideEnvironmentVariable = "TRANSCRIBE_DICTATION_HISTORY_DIR";

    /// <summary>Resolves the history directory from explicit values, without reading the environment.</summary>
    /// <param name="explicitDirectory">An explicit directory, or null.</param>
    /// <param name="os">The platform family.</param>
    /// <param name="xdgDataHome">The <c>XDG_DATA_HOME</c> value, or null.</param>
    /// <param name="homeDirectory">The user profile directory, or null.</param>
    /// <param name="localAppData">The Windows <c>LOCALAPPDATA</c> value, or null.</param>
    /// <param name="environmentDirectory">The override environment variable's value, or null.</param>
    /// <returns>The absolute history directory path.</returns>
    public static string Resolve(
        string? explicitDirectory,
        HistoryOs os,
        string? xdgDataHome,
        string? homeDirectory,
        string? localAppData,
        string? environmentDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            return Path.GetFullPath(explicitDirectory);
        }

        if (!string.IsNullOrWhiteSpace(environmentDirectory))
        {
            return Path.GetFullPath(environmentDirectory);
        }

        if (os == HistoryOs.Windows)
        {
            string baseDirectory = !string.IsNullOrWhiteSpace(localAppData) && Path.IsPathFullyQualified(localAppData)
                ? localAppData
                : !string.IsNullOrWhiteSpace(homeDirectory)
                    ? Path.Combine(homeDirectory, "AppData", "Local")
                    : throw new InvalidOperationException(
                        "Cannot determine the history directory: neither LOCALAPPDATA nor the user profile is set.");
            return Path.Combine(baseDirectory, AppDirectoryName, DirectoryName);
        }

        string baseDir = !string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathFullyQualified(xdgDataHome)
            ? xdgDataHome
            : !string.IsNullOrWhiteSpace(homeDirectory)
                ? Path.Combine(homeDirectory, ".local", "share")
                : throw new InvalidOperationException(
                    "Cannot determine the history directory: neither XDG_DATA_HOME nor the user profile is set.");
        return Path.Combine(baseDir, AppDirectoryName, DirectoryName);
    }

    /// <summary>Resolves the history directory for this process from the environment.</summary>
    /// <returns>The absolute history directory path.</returns>
    public static string ResolveDefault()
    {
        HistoryOs os = OperatingSystem.IsWindows()
            ? HistoryOs.Windows
            : OperatingSystem.IsLinux()
                ? HistoryOs.Linux
                : HistoryOs.Other;

        return Resolve(
            null,
            os,
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Environment.GetEnvironmentVariable(OverrideEnvironmentVariable));
    }
}
