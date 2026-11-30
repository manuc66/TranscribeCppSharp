namespace TranscribeCppSharp.Voiceprint;

/// <summary>How multiple enrollment embeddings for one person are scored.</summary>
public enum SpeakerEnrollmentAggregation
{
    /// <summary>Use the best cosine across enrollment embeddings.</summary>
    Max,

    /// <summary>Use the mean cosine across enrollment embeddings.</summary>
    Mean,

    /// <summary>Use the median cosine across enrollment embeddings.</summary>
    Median,
}
