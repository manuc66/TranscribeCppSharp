namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Terms to pass to the model, plus a warning when the model ignores them.</summary>
internal sealed record VocabularyPlan(IReadOnlyList<string> Terms, string? Warning);

/// <summary>
/// Decides whether configured vocabulary terms are passed to the model. A model
/// that does not support <c>FeatureVocabulary</c> gets no terms and a warning
/// instead of the app implying the vocabulary took effect.
/// </summary>
internal static class VocabularyPolicy
{
    internal static VocabularyPlan Decide(IReadOnlyList<string> configured, bool modelSupportsVocabulary)
    {
        ArgumentNullException.ThrowIfNull(configured);

        if (configured.Count == 0)
        {
            return new VocabularyPlan([], null);
        }

        if (modelSupportsVocabulary)
        {
            return new VocabularyPlan(configured, null);
        }

        return new VocabularyPlan(
            [],
            $"Vocabulary config has {configured.Count} term(s) but this model ignores it (FeatureVocabulary unsupported).");
    }
}
