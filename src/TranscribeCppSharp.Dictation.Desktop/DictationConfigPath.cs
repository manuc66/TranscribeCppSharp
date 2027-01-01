namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Platform family used for config path resolution.</summary>
internal enum ConfigOs
{
    Linux,
    Windows,
    MacOs,
    Other,
}

/// <summary>
/// Pure resolution of the dictation config file path. Explicit path wins,
/// otherwise the per-user config directory is used:
/// Linux/other: <c>$XDG_CONFIG_HOME/TranscribeCppSharp/dictation.json</c> when
/// the variable is an absolute path, else <c>~/.config/...</c>;
/// Windows: <c>%APPDATA%\TranscribeCppSharp\dictation.json</c>, falling back
/// to <c>%USERPROFILE%\AppData\Roaming\...</c>;
/// macOS: <c>~/Library/Application Support/TranscribeCppSharp/dictation.json</c>.
/// </summary>
internal static class DictationConfigPath
{
    internal const string DirectoryName = "TranscribeCppSharp";
    internal const string FileName = "dictation.json";

    internal static string Resolve(
        string? explicitPath,
        ConfigOs os,
        string? xdgConfigHome,
        string? homeDirectory,
        string? appData)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        if (os == ConfigOs.Windows)
        {
            string baseDirectory = !string.IsNullOrWhiteSpace(appData) && Path.IsPathFullyQualified(appData)
                ? appData
                : !string.IsNullOrWhiteSpace(homeDirectory)
                    ? Path.Combine(homeDirectory, "AppData", "Roaming")
                    : throw new InvalidOperationException(
                        "Cannot determine the configuration directory: neither APPDATA nor the user profile is set.");
            return Path.Combine(baseDirectory, DirectoryName, FileName);
        }

        if (os == ConfigOs.MacOs)
        {
            if (string.IsNullOrWhiteSpace(homeDirectory))
            {
                throw new InvalidOperationException(
                    "Cannot determine the configuration directory: the user profile is not set.");
            }

            return Path.Combine(homeDirectory, "Library", "Application Support", DirectoryName, FileName);
        }

        string baseDir = !string.IsNullOrWhiteSpace(xdgConfigHome) && Path.IsPathFullyQualified(xdgConfigHome)
            ? xdgConfigHome
            : !string.IsNullOrWhiteSpace(homeDirectory)
                ? Path.Combine(homeDirectory, ".config")
                : throw new InvalidOperationException(
                    "Cannot determine the configuration directory: neither XDG_CONFIG_HOME nor the user profile is set.");
        return Path.Combine(baseDir, DirectoryName, FileName);
    }

    internal static string ResolveDefault(string? explicitPath = null)
    {
        ConfigOs os = OperatingSystem.IsWindows()
            ? ConfigOs.Windows
            : OperatingSystem.IsMacOS()
                ? ConfigOs.MacOs
                : OperatingSystem.IsLinux()
                    ? ConfigOs.Linux
                    : ConfigOs.Other;

        return Resolve(
            explicitPath,
            os,
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("APPDATA"));
    }
}
