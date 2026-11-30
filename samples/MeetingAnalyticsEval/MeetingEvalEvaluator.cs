namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using System.Linq;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.Voiceprint;

/// <summary>Evaluates resolved meeting speakers against corpus expectations.</summary>
public static class MeetingEvalEvaluator
{
    public static MeetingEvalResult Evaluate(
        MeetingEvalCase meeting,
        string meetingId,
        TimeSpan duration,
        MeetingAnalytics analytics,
        MeetingSpeakerResolution resolution,
        double resolveWallMs,
        double resolveCpuMs,
        MeetingEvalDiarizationResult? diarization = null,
        MeetingEvalDiarizationResult? identityDiarization = null)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        ArgumentNullException.ThrowIfNull(analytics);
        ArgumentNullException.ThrowIfNull(resolution);

        Dictionary<int, SpeakerIdentity> identities = resolution.Identities.ToDictionary(i => i.RunSpeakerId);
        Dictionary<int, MeetingSpeakerLabel> labels = analytics.SpeakerLabels.ToDictionary(l => l.SpeakerId);
        MeetingEvalDiarizationResult? mappingDiarization = identityDiarization ?? diarization;
        Dictionary<int, MeetingEvalSpeakerMapping> mappings = mappingDiarization?.Mappings.ToDictionary(m => m.RunSpeakerId) ?? [];
        Dictionary<int, string?> expectations = meeting.ExpectedSpeakers;
        if (meeting.ReferenceSegments.Count > 0 && mappingDiarization is not null)
        {
            expectations = new Dictionary<int, string?>();
            foreach (MeetingEvalSpeakerMapping mapping in mappingDiarization.Mappings)
            {
                if (mapping.ReferenceSpeakerId is null)
                {
                    // A spurious diarizer cluster must not be accepted as a known person.
                    expectations[mapping.RunSpeakerId] = null;
                }
                else if (meeting.ExpectedPersonIds.TryGetValue(mapping.ReferenceSpeakerId, out string? expected))
                {
                    expectations[mapping.RunSpeakerId] = expected;
                }
            }
        }

        var speakers = new List<MeetingEvalSpeakerResult>();

        foreach (SpeakerTalkStats stats in analytics.Speakers)
        {
            SpeakerIdentity identity = identities[stats.SpeakerId];
            MeetingSpeakerLabel label = labels[stats.SpeakerId];
            bool hasExpectation = expectations.TryGetValue(stats.SpeakerId, out string? expected);
            bool target = hasExpectation && expected is not null;
            bool nonTarget = hasExpectation && !target;
            bool personCorrect = target && string.Equals(expected, identity.PersonId, StringComparison.Ordinal);
            List<MeetingSpeakerSnippetDiagnostic> speakerDiagnostics = resolution.SnippetDiagnostics
                .Where(diagnostic => diagnostic.RunSpeakerId == stats.SpeakerId)
                .ToList();
            bool acceptancePolicyRejected = resolution.AcceptancePolicyRejectedSpeakerIds.Contains(stats.SpeakerId);

            speakers.Add(new MeetingEvalSpeakerResult(
                meetingId,
                meeting.Language,
                meeting.Condition,
                stats.SpeakerId,
                hasExpectation,
                expected,
                identity.PersonId,
                personCorrect,
                target,
                nonTarget,
                identity.Decision,
                identity.Match.EffectiveScore,
                identity.Match.NormalizedSecondBestScore ?? identity.Match.SecondBestScore,
                identity.Match.EffectiveMargin,
                identity.Match.ReverifiedCount,
                label.UnknownId,
                mappings.TryGetValue(stats.SpeakerId, out MeetingEvalSpeakerMapping? mapping) ? mapping.ReferenceSpeakerId : null,
                mappings.TryGetValue(stats.SpeakerId, out MeetingEvalSpeakerMapping? overlapMapping) ? overlapMapping.OverlapSeconds : 0,
                speakerDiagnostics,
                acceptancePolicyRejected,
                identity.Match.BestScore,
                identity.Match.SecondBestScore,
                identity.Match.Margin,
                identity.Match.CohortMean,
                identity.Match.CohortStdDev));
        }

        HashSet<int> analyzedSpeakerIds = analytics.Speakers.Select(speaker => speaker.SpeakerId).ToHashSet();
        HashSet<string> mappedReferenceSpeakers = mappingDiarization?.Mappings
            .Where(mapping => mapping.ReferenceSpeakerId is not null && analyzedSpeakerIds.Contains(mapping.RunSpeakerId))
            .Select(mapping => mapping.ReferenceSpeakerId!)
            .ToHashSet(StringComparer.Ordinal) ?? [];
        List<string> missedReferenceSpeakers = meeting.ReferenceSegments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.SpeakerId)
                && segment.End > segment.Start
                && segment.End > 0
                && segment.Start < duration.TotalSeconds
                && meeting.ExpectedPersonIds.ContainsKey(segment.SpeakerId)
                && !mappedReferenceSpeakers.Contains(segment.SpeakerId))
            .Select(segment => segment.SpeakerId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        for (int i = 0; i < missedReferenceSpeakers.Count; i++)
        {
            string referenceSpeakerId = missedReferenceSpeakers[i];
            string? expected = meeting.ExpectedPersonIds[referenceSpeakerId];
            bool target = expected is not null;
            speakers.Add(new MeetingEvalSpeakerResult(
                meetingId,
                meeting.Language,
                meeting.Condition,
                -i - 1,
                true,
                expected,
                null,
                false,
                target,
                !target,
                SpeakerIdentityDecision.Unknown,
                double.NaN,
                double.NaN,
                double.NaN,
                0,
                null,
                referenceSpeakerId,
                0,
                [],
                false,
                double.NaN,
                double.NaN,
                double.NaN,
                null,
                null,
                true));
        }

        List<MeetingEvalSpeakerResult> evaluated = speakers.Where(s => s.HasExpectation).ToList();
        int trueAccept = evaluated.Count(s => s.Decision == SpeakerIdentityDecision.Known && s.PersonCorrect);
        int falseAccept = evaluated.Count(s => s.Decision == SpeakerIdentityDecision.Known && s.NonTarget);
        int falseReject = evaluated.Count(s => s.Target && !(s.Decision == SpeakerIdentityDecision.Known && s.PersonCorrect));
        int trueReject = evaluated.Count(s => s.Decision != SpeakerIdentityDecision.Known && s.NonTarget);
        int unknownRejected = evaluated.Count(s => s.ExpectedPersonId is null && s.Decision != SpeakerIdentityDecision.Known);

        return new MeetingEvalResult(
            meetingId,
            meeting.Audio,
            meeting.Language,
            meeting.Condition,
            duration.TotalMilliseconds,
            analytics.Speakers.Count + missedReferenceSpeakers.Count,
            evaluated.Count,
            evaluated.Count(s => s.Target),
            evaluated.Count(s => s.NonTarget),
            evaluated.Count(s => s.ExpectedPersonId is null),
            evaluated.Count(s => s.PersonCorrect),
            trueAccept,
            falseAccept,
            falseReject,
            trueReject,
            unknownRejected,
            evaluated.Count(s => s.Decision == SpeakerIdentityDecision.Ambiguous),
            resolveWallMs,
            resolveCpuMs,
            speakers,
            diarization,
            identityDiarization);
    }

    public static MeetingEvalSummary Summarize(IReadOnlyList<MeetingEvalResult> meetings)
    {
        ArgumentNullException.ThrowIfNull(meetings);

        int totalMeetings = meetings.Count;
        int totalSpeakers = meetings.Sum(m => m.SpeakerCount);
        int evaluated = meetings.Sum(m => m.EvaluatedSpeakerCount);
        int target = meetings.Sum(m => m.TargetCount);
        int nonTarget = meetings.Sum(m => m.NonTargetCount);
        int unknown = meetings.Sum(m => m.UnknownCount);
        int personCorrect = meetings.Sum(m => m.PersonCorrectCount);
        int trueAccept = meetings.Sum(m => m.TrueAccept);
        int falseAccept = meetings.Sum(m => m.FalseAccept);
        int falseReject = meetings.Sum(m => m.FalseReject);
        int trueReject = meetings.Sum(m => m.TrueReject);
        int unknownRejected = meetings.Sum(m => m.UnknownRejected);
        int ambiguous = meetings.Sum(m => m.AmbiguousCount);
        int known = trueAccept + falseAccept;
        double audioSeconds = meetings.Sum(m => m.DurationMs / 1000.0);
        double resolveWall = meetings.Sum(m => m.ResolveWallMs);
        double resolveCpu = meetings.Sum(m => m.ResolveCpuMs);
        double far = falseAccept + trueReject == 0 ? double.NaN : (double)falseAccept / (falseAccept + trueReject);
        double frr = trueAccept + falseReject == 0 ? double.NaN : (double)falseReject / (trueAccept + falseReject);
        List<MeetingEvalDiarizationResult> diarizations = meetings
            .Where(meeting => meeting.Diarization is not null)
            .Select(meeting => meeting.Diarization!)
            .ToList();
        int diarizationMeetings = diarizations.Count;
        int referenceSpeakers = diarizations.Sum(result => result.ReferenceSpeakerCount);
        int hypothesisSpeakers = diarizations.Sum(result => result.HypothesisSpeakerCount);
        int missedSpeakers = diarizations.Sum(result => result.MissedSpeakerCount);
        int extraSpeakers = diarizations.Sum(result => result.ExtraSpeakerCount);
        double referenceSpeech = diarizations.Sum(result => result.ReferenceSpeechSeconds);
        double diarizationCorrect = diarizations.Sum(result => result.CorrectSeconds);
        double diarizationMissed = diarizations.Sum(result => result.MissedSpeechSeconds);
        double diarizationFalseAlarm = diarizations.Sum(result => result.FalseAlarmSeconds);
        double diarizationConfusion = diarizations.Sum(result => result.SpeakerConfusionSeconds);
        double diarizationDer = referenceSpeech <= 0
            ? double.NaN
            : (diarizationMissed + diarizationFalseAlarm + diarizationConfusion) / referenceSpeech;
        double diarizationJer = referenceSpeakers == 0
            ? double.NaN
            : 1.0 - diarizations
                .Where(result => result.ReferenceSpeakerCount > 0 && !double.IsNaN(result.Jer))
                .Sum(result => (1.0 - result.Jer) * result.ReferenceSpeakerCount) / referenceSpeakers;

        return new MeetingEvalSummary(
            totalMeetings,
            totalSpeakers,
            evaluated,
            target,
            nonTarget,
            unknown,
            personCorrect,
            trueAccept,
            falseAccept,
            falseReject,
            trueReject,
            unknownRejected,
            ambiguous,
            far,
            frr,
            unknown == 0 ? double.NaN : (double)unknownRejected / unknown,
            target == 0 ? double.NaN : (double)personCorrect / target,
            evaluated == 0 ? double.NaN : (double)(trueAccept + trueReject) / evaluated,
            (far + frr) / 2.0,
            evaluated == 0 ? double.NaN : (double)known / evaluated,
            audioSeconds,
            resolveWall,
            resolveCpu,
            audioSeconds <= 0 ? double.NaN : resolveCpu / audioSeconds,
            diarizationMeetings,
            referenceSpeakers,
            hypothesisSpeakers,
            missedSpeakers,
            extraSpeakers,
            referenceSpeech,
            diarizationCorrect,
            diarizationMissed,
            diarizationFalseAlarm,
            diarizationConfusion,
            diarizationDer,
            diarizationJer);
    }
}
