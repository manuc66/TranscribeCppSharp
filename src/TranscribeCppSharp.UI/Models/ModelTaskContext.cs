namespace TranscribeCppSharp.UI.Models;

/// <summary>
/// Another model slot a task may need beside its primary model.
/// </summary>
/// <param name="RoleKey">Catalogue role the companion must carry.</param>
/// <param name="ContextLabel">
/// Name the Models tab shows while browsing this companion slot.
/// </param>
/// <param name="Hint">One line saying when the companion is needed.</param>
public sealed record ModelTaskCompanion(string RoleKey, string ContextLabel, string Hint)
{
    /// <summary>Text of the button that switches the Models tab to this slot.</summary>
    public string ActionText => $"Show {ModelRole.LabelOf(RoleKey)} models";
}

/// <summary>
/// The task the Models tab was opened for.
/// </summary>
/// <remarks>
/// A task is not always one role: the "speech to text + speakers" outcome can
/// use a model that diarizes itself, or pair a transcriber with a dedicated
/// diarizer, and Skip silence adds a VAD model. This carries the primary role
/// plus the constraints a role alone cannot express — language, speaker
/// capability, a capability filter — and names any companion slots so the
/// reader can reach them without browsing all 70-odd rows.
/// </remarks>
/// <param name="Label">Name of the task for the banner.</param>
/// <param name="RoleKey">Catalogue role the primary model must carry.</param>
/// <param name="Language">Language code the model must serve, if any.</param>
/// <param name="RequiresSpeakers">Whether the primary model must diarize or report timestamps.</param>
/// <param name="RequiredFeature">Upstream capability the primary model must record, if any.</param>
/// <param name="Companions">Other model slots the task may need.</param>
public sealed record ModelTaskContext(
    string Label,
    string RoleKey,
    string? Language = null,
    bool RequiresSpeakers = false,
    string? RequiredFeature = null,
    IReadOnlyList<ModelTaskCompanion>? Companions = null)
{
    /// <summary>One line explaining what the banner is filtering on.</summary>
    public string Description
    {
        get
        {
            var parts = new List<string>(4)
            {
                $"role {ModelRole.LabelOf(RoleKey)}",
            };
            if (!string.IsNullOrWhiteSpace(Language))
            {
                parts.Add($"language {Language}");
            }

            if (RequiresSpeakers)
            {
                parts.Add("speaker attribution or timestamps");
            }

            if (!string.IsNullOrWhiteSpace(RequiredFeature))
            {
                parts.Add($"capability {RequiredFeature}");
            }

            return $"Showing models for {Label}: {string.Join(", ", parts)}.";
        }
    }
}
