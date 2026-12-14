namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using TranscribeCppSharp;

/// <summary>Slices diarized turns out of local PCM for speaker embedding. No invented attribution.</summary>
public static class SpeakerSnippetExtractor
{
    /// <summary>
    /// Extracts snippets for turns with <c>SpeakerId != 0</c>. Padding is clamped;
    /// too-short turns are skipped. Original diarization probability is preserved (NaN allowed).
    /// </summary>
    public static IReadOnlyList<SpeakerSnippet> Extract(
        ReadOnlySpan<float> pcm16kMono,
        IReadOnlyList<SpeakerSegmentResult> turns,
        int sampleRate = 16_000,
        int minTurnMs = 0,
        int paddingMs = 0,
        int maxSnippetMs = 0,
        AudioQualityPolicy? audioQualityPolicy = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentOutOfRangeException.ThrowIfNegative(minTurnMs);
        ArgumentOutOfRangeException.ThrowIfNegative(paddingMs);
        ArgumentOutOfRangeException.ThrowIfNegative(maxSnippetMs);
        audioQualityPolicy?.Validate();

        int effectiveMinTurnMs = Math.Max(minTurnMs, audioQualityPolicy?.MinTurnMs ?? 0);
        int effectiveMaxSnippetMs = ResolveMaxSnippetMs(maxSnippetMs, audioQualityPolicy?.MaxSnippetMs ?? 0);

        var snippets = new List<SpeakerSnippet>();
        foreach (SpeakerSegmentResult turn in turns)
        {
            SpeakerSnippet? snippet = ExtractSnippet(
                turn,
                pcm16kMono,
                sampleRate,
                effectiveMinTurnMs,
                paddingMs,
                effectiveMaxSnippetMs,
                audioQualityPolicy);
            if (snippet is not null)
            {
                snippets.Add(snippet);
            }
        }

        return snippets;
    }

    private static int ResolveMaxSnippetMs(int maxSnippetMs, int policyMaxSnippetMs)
    {
        if (maxSnippetMs <= 0)
        {
            return policyMaxSnippetMs;
        }

        if (policyMaxSnippetMs > 0)
        {
            return Math.Min(maxSnippetMs, policyMaxSnippetMs);
        }

        return maxSnippetMs;
    }

    private static SpeakerSnippet? ExtractSnippet(
        SpeakerSegmentResult turn,
        ReadOnlySpan<float> pcm16kMono,
        int sampleRate,
        int effectiveMinTurnMs,
        int paddingMs,
        int effectiveMaxSnippetMs,
        AudioQualityPolicy? audioQualityPolicy)
    {
        if (!IsEligibleTurn(turn, effectiveMinTurnMs))
        {
            return null;
        }

        long totalSamples = pcm16kMono.Length;
        long startMs = (long)Math.Round(turn.Start.TotalMilliseconds) - paddingMs;
        long endMs = (long)Math.Round(turn.End.TotalMilliseconds) + paddingMs;
        long startSample = Math.Clamp(MsToSample(startMs, sampleRate), 0, totalSamples);
        long endSample = Math.Clamp(MsToSample(endMs, sampleRate), startSample, totalSamples);

        int maxSamples = effectiveMaxSnippetMs > 0 ? MsToSample(effectiveMaxSnippetMs, sampleRate) : int.MaxValue;
        int length = (int)Math.Min(endSample - startSample, maxSamples);
        if (length <= 0)
        {
            return null;
        }

        if (!PassesSpeakerProbability(turn, audioQualityPolicy))
        {
            return null;
        }

        float[] slice = pcm16kMono.Slice((int)startSample, length).ToArray();
        AudioQuality? quality = MeasureQuality(
            slice,
            sampleRate,
            audioQualityPolicy,
            effectiveMinTurnMs,
            effectiveMaxSnippetMs);
        if (quality is { Passed: false })
        {
            return null;
        }

        return new SpeakerSnippet(
            turn.SpeakerId,
            turn.Start,
            turn.End,
            slice,
            turn.Probability,
            quality)
        {
            ExtractedStart = TimeSpan.FromMilliseconds(startSample * 1000.0 / sampleRate),
            ExtractedEnd = TimeSpan.FromMilliseconds((startSample + length) * 1000.0 / sampleRate),
        };
    }

    private static bool IsEligibleTurn(SpeakerSegmentResult turn, int effectiveMinTurnMs)
    {
        if (turn is null || turn.SpeakerId == 0 || turn.End <= turn.Start)
        {
            return false;
        }

        double durationMs = (turn.End - turn.Start).TotalMilliseconds;
        return durationMs >= effectiveMinTurnMs;
    }

    private static bool PassesSpeakerProbability(SpeakerSegmentResult turn, AudioQualityPolicy? audioQualityPolicy)
    {
        double minimum = audioQualityPolicy?.MinSpeakerProbability ?? double.NaN;
        if (double.IsNaN(minimum))
        {
            return true;
        }

        return float.IsFinite(turn.Probability) && turn.Probability >= minimum;
    }

    private static AudioQuality? MeasureQuality(
        float[] slice,
        int sampleRate,
        AudioQualityPolicy? audioQualityPolicy,
        int effectiveMinTurnMs,
        int effectiveMaxSnippetMs)
    {
        if (audioQualityPolicy is null)
        {
            return null;
        }

        return AudioQualityAnalyzer.Analyze(
            slice,
            sampleRate,
            audioQualityPolicy,
            channels: 1,
            bitDepth: 16,
            isPcm: true,
            minTurnMs: effectiveMinTurnMs,
            maxSnippetMs: effectiveMaxSnippetMs);
    }

    private static int MsToSample(long ms, int sampleRate)
        => checked((int)Math.Clamp((long)Math.Round(ms * (sampleRate / 1000.0)), int.MinValue, int.MaxValue));
}
