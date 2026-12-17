using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.UI.Models;

/// <summary>
/// Whether a catalogue model can serve a task's language or speaker requirement,
/// according to upstream's records.
/// </summary>
/// <remarks>
/// The loaded model is the authority at run time; this is what the pickers and
/// the Models tab can know before a download. Unknown is never treated as "no":
/// a model with no record, or with no declared languages, is kept because hiding
/// it on a guess would hide one that works.
/// </remarks>
public static class ModelSuitability
{
    private const string DiarizeCapability = "diarize";
    private const string LanguageDetectCapability = "lang_detect";
    private const string TimestampsCapability = "timestamps";

    /// <summary>Upstream's capability key for models that can stream.</summary>
    public const string StreamingCapability = "streaming";

    /// <summary>
    /// Whether a model can produce speaker labels for the
    /// "speech to text + speakers" goal: either it attributes speakers itself or
    /// it reports segment timings that a dedicated diarizer can be joined to.
    /// </summary>
    /// <param name="alias">Catalogue alias.</param>
    /// <returns>True when it serves speakers, or when nothing is recorded to say no.</returns>
    public static bool ServesSpeakers(string alias)
    {
        var record = UpstreamCatalog.Read(alias);
        if (record?.Capabilities is null)
        {
            return true;
        }

        bool diarizes = record.Capabilities.TryGetValue(DiarizeCapability, out var diarize)
            && diarize.Supported;
        bool timestamps = record.Capabilities.TryGetValue(TimestampsCapability, out var timing)
            && timing.Supported;
        return diarizes || timestamps;
    }

    /// <summary>
    /// Whether a model can serve the chosen language according to the upstream
    /// catalogue.
    /// </summary>
    /// <remarks>
    /// <c>auto</c> is kept only for models that declare language detection. An
    /// unknown model or one declaring no languages is kept, because the probe
    /// validates it at run time.
    /// </remarks>
    /// <param name="alias">Catalogue alias.</param>
    /// <param name="language">Language code, or <c>auto</c>.</param>
    /// <returns>True when the model may serve that language.</returns>
    public static bool ServesLanguage(string alias, string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return true;
        }

        var record = UpstreamCatalog.Read(alias);
        if (record is null)
        {
            return true;
        }

        var languages = record.Languages;
        if (languages is null || languages.Length == 0)
        {
            return true;
        }

        if (string.Equals(language, "auto", StringComparison.Ordinal))
        {
            return record.Capabilities is not null
                && record.Capabilities.TryGetValue(LanguageDetectCapability, out var cap)
                && cap.Supported;
        }

        return languages.Contains(language, StringComparer.Ordinal);
    }
}
