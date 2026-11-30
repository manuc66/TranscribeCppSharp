namespace TranscribeCppSharp.Voiceprint;

/// <summary>Optional open-set score normalization over the enrolled-person cohort.</summary>
public enum VoiceprintScoreNormalization
{
    /// <summary>Use raw cosine scores.</summary>
    None,

    /// <summary>Leave-one-out AS-Norm style z-score mapped to (0,1) with a logistic function.</summary>
    ASNorm,
}
