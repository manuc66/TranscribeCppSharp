namespace TranscribeCppSharp.MeetingAnalytics.Voiceprint;

/// <summary>How evaluated query snippets are combined before final voiceprint matching.</summary>
public enum SpeakerQueryAggregation
{
    /// <summary>Keep the existing best-snippet decision.</summary>
    Best,

    /// <summary>Match the coordinate-wise mean embedding.</summary>
    Mean,

    /// <summary>Match the coordinate-wise median embedding.</summary>
    Median,
}
