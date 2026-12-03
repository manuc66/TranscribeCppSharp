using System.Text;
using TranscribeCppSharp.Audio;

namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Renders the segments finished so far as the live preview shown while a run
/// is in flight: one line per segment, each starting with its position in the
/// file.
/// </summary>
/// <remarks>
/// Display only. The result's <see cref="Models.TranscriptionResult.FullText"/>
/// stays the plain space-joined text the merger builds; this preview is cleared
/// when the result takes over. Speaker ids are shown only once the run reports
/// more than one of them, because an undiarized run would otherwise label every
/// line "Speaker 0".
/// </remarks>
internal static class TranscriptPreview
{
    /// <summary>
    /// One line per segment: <c>[hh:mm:ss] text</c>, or
    /// <c>[hh:mm:ss] Speaker N: text</c> once the run has several speakers.
    /// </summary>
    /// <param name="segments">The segments kept so far, in file order.</param>
    /// <returns>The preview text, or an empty string when no segment is kept yet.</returns>
    public static string Build(IReadOnlyList<MergedSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        if (segments.Count == 0)
        {
            return string.Empty;
        }

        bool labelSpeakers = segments.Any(segment => segment.SpeakerId != segments[0].SpeakerId);

        var text = new StringBuilder();
        foreach (MergedSegment segment in segments)
        {
            text.Append('[').Append(Clock(segment.Start)).Append("] ");
            if (labelSpeakers)
            {
                text.Append("Speaker ").Append(segment.SpeakerId).Append(": ");
            }

            text.Append(segment.Text.Trim()).Append('\n');
        }

        return text.ToString(0, text.Length - 1);
    }

    private static string Clock(TimeSpan time)
        => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
}
