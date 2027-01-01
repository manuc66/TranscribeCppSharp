using System.Text;

namespace TranscribeCppSharp.Dictation;

/// <summary>Formatting helpers shared by the CLI and the desktop history window.</summary>
public static class DictationHistoryFormat
{
    /// <summary>
    /// Collapses whitespace to single spaces, trims, and shortens to
    /// <paramref name="maxLength"/> characters with a trailing ellipsis.
    /// </summary>
    /// <param name="text">The text to preview.</param>
    /// <param name="maxLength">Maximum length, at least 1.</param>
    /// <returns>A single-line preview.</returns>
    public static string Preview(string? text, int maxLength = 80)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        bool inWhitespace = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inWhitespace)
                {
                    builder.Append(' ');
                    inWhitespace = true;
                }
            }
            else
            {
                builder.Append(c);
                inWhitespace = false;
            }
        }

        string collapsed = builder.ToString().Trim();
        return collapsed.Length <= maxLength
            ? collapsed
            : collapsed[..(maxLength - 1)] + "…";
    }
}
