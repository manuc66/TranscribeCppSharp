namespace TranscribeCppSharp.MeetingAnalytics.Voiceprint;

using System.Collections.Generic;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.Voiceprint;

/// <summary>Analytics plus optional identity labels. Raw transcript is not rewritten.</summary>
public sealed record MeetingSpeakerResolution(
    MeetingAnalytics Analytics,
    IReadOnlyList<SpeakerIdentity> Identities,
    IReadOnlyList<UnknownSpeaker> UnknownSpeakers,
    IReadOnlyDictionary<int, string> SpeakerNames)
{
    /// <summary>Bounded per-snippet diagnostics; empty for callers that do not need them.</summary>
    public IReadOnlyList<MeetingSpeakerSnippetDiagnostic> SnippetDiagnostics { get; init; } = [];

    /// <summary>Speaker ids downgraded by an acceptance policy, not by raw snippet scores.</summary>
    public IReadOnlySet<int> AcceptancePolicyRejectedSpeakerIds { get; init; } = new HashSet<int>();
}
