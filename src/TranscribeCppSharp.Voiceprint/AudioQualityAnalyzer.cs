namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;

/// <summary>Basic audio gate for speaker snippets. Not noise reduction, VAD, speech recognition, or identity.</summary>
public static class AudioQualityAnalyzer
{
    private const double SilenceThreshold = 0.0001;

    /// <summary>Computes finite/RMS/peak/clipping/silence + structural checks.</summary>
    // Public API: the parameters describe the container the samples came from
    // (rate, channels, bit depth, PCM-or-not, overlap, turn limits). All but the
    // buffer and the rate are optional, so a caller supplies only what it knows;
    // a parameter object would break existing callers for no behavioural gain.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S107:Methods should not have too many parameters",
        Justification = "Public API: optional container/context parameters; callers pass only what they know.")]
    public static AudioQuality Analyze(
        ReadOnlySpan<float> pcm,
        int sampleRate,
        AudioQualityPolicy? policy = null,
        int channels = 1,
        int bitDepth = 16,
        bool isPcm = true,
        bool? overlap = null,
        double minTurnMs = 0.0,
        double maxSnippetMs = 0.0)
    {
        policy ??= new AudioQualityPolicy();
        policy.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(bitDepth);

        int sampleCount = pcm.Length;
        double durationMs = sampleCount / ((double)sampleRate * channels) * 1000.0;

        PcmStats stats = Measure(pcm);
        int finiteCount = stats.Finite ? sampleCount : CountFinite(pcm);
        double rms = finiteCount == 0 ? 0.0 : Math.Sqrt(stats.SumSquares / finiteCount);
        double clippingRatio = sampleCount == 0 ? 1.0 : (double)stats.Clipping / sampleCount;
        double silenceRatio = sampleCount == 0 ? 1.0 : (double)stats.Silent / sampleCount;
        double nonSilenceRatio = 1.0 - silenceRatio;
        TimeSpan duration = TimeSpan.FromMilliseconds(durationMs);

        var reasons = new List<string>();
        AddPresenceReasons(reasons, sampleCount, stats.Finite, policy);
        AddLengthReasons(reasons, durationMs, policy, minTurnMs, maxSnippetMs);
        AddSampleRateReasons(reasons, sampleRate, policy);
        AddChannelReasons(reasons, channels, bitDepth, isPcm, policy);
        AddSignalReasons(reasons, rms, stats.Peak, clippingRatio, silenceRatio, policy);
        AddSpeechReasons(reasons, nonSilenceRatio, overlap, policy);

        return new AudioQuality(
            sampleRate,
            duration,
            sampleCount,
            stats.Finite,
            rms,
            stats.Peak,
            clippingRatio,
            silenceRatio,
            nonSilenceRatio,
            SnrDb: double.NaN,
            NoiseKnown: false,
            SpeechKnown: false, // no VAD; NonSilenceRatio is not proof of speech
            OverlapKnown: overlap is not null,
            SpeechDetected: nonSilenceRatio > 0.0,
            Overlap: overlap ?? false,
            Passed: reasons.Count == 0,
            Reason: reasons.Count == 0 ? string.Empty : string.Join(',', reasons));
    }

    private static PcmStats Measure(ReadOnlySpan<float> pcm)
    {
        bool finite = true;
        double sumSquares = 0.0;
        double peak = 0.0;
        int clipping = 0;
        int silent = 0;

        foreach (float value in pcm)
        {
            if (!float.IsFinite(value))
            {
                finite = false;
                continue; // do not let NaN poison RMS
            }

            double abs = Math.Abs(value);
            sumSquares += value * value;
            peak = Math.Max(peak, abs);
            clipping += abs >= 0.999 ? 1 : 0;
            silent += abs <= SilenceThreshold ? 1 : 0;
        }

        return new PcmStats(finite, sumSquares, peak, clipping, silent);
    }

    private static int CountFinite(ReadOnlySpan<float> pcm)
    {
        int finiteCount = 0;
        foreach (float value in pcm)
        {
            if (float.IsFinite(value))
            {
                finiteCount++;
            }
        }

        return finiteCount;
    }

    private static void AddPresenceReasons(
        List<string> reasons,
        int sampleCount,
        bool finite,
        AudioQualityPolicy policy)
    {
        if (sampleCount == 0)
        {
            reasons.Add("empty");
        }

        if (policy.RequireFinite && !finite)
        {
            reasons.Add("non-finite");
        }
    }

    private static void AddLengthReasons(
        List<string> reasons,
        double durationMs,
        AudioQualityPolicy policy,
        double minTurnMs,
        double maxSnippetMs)
    {
        if (durationMs + 1e-9 < policy.MinDurationMs)
        {
            reasons.Add("too-short");
        }

        if (policy.MaxDurationMs > 0 && durationMs - 1e-9 > policy.MaxDurationMs)
        {
            reasons.Add("too-long");
        }

        if (durationMs + 1e-9 < minTurnMs)
        {
            reasons.Add("min-turn");
        }

        if (maxSnippetMs > 0 && durationMs - 1e-9 > maxSnippetMs)
        {
            reasons.Add("max-snippet");
        }
    }

    private static void AddSampleRateReasons(
        List<string> reasons,
        int sampleRate,
        AudioQualityPolicy policy)
    {
        if (sampleRate < policy.MinSampleRate)
        {
            reasons.Add("sample-rate");
        }

        if (policy.RequireResampled16k && sampleRate != policy.RequiredSampleRate)
        {
            reasons.Add("not-16k");
        }
    }

    private static void AddChannelReasons(
        List<string> reasons,
        int channels,
        int bitDepth,
        bool isPcm,
        AudioQualityPolicy policy)
    {
        if (policy.RequireMono && channels != 1)
        {
            reasons.Add("not-mono");
        }

        if (channels < policy.MinChannels)
        {
            reasons.Add("channels");
        }

        if (policy.Require16BitPcm && (!isPcm || bitDepth != 16))
        {
            reasons.Add("not-16-bit-pcm");
        }

        if (bitDepth < policy.MinBitDepth)
        {
            reasons.Add("bit-depth");
        }
    }

    private static void AddSignalReasons(
        List<string> reasons,
        double rms,
        double peak,
        double clippingRatio,
        double silenceRatio,
        AudioQualityPolicy policy)
    {
        if (rms + 1e-12 < policy.MinRms)
        {
            reasons.Add("low-rms");
        }

        if (peak - 1e-12 > policy.MaxPeak)
        {
            reasons.Add("peak");
        }

        if (clippingRatio - 1e-12 > policy.MaxClippingRatio)
        {
            reasons.Add("clipping");
        }

        if (silenceRatio - 1e-12 > policy.MaxSilenceRatio)
        {
            reasons.Add("silence");
        }

        // Not measured: noise/SNR. Do not invent SnrDb.
        if (!double.IsNegativeInfinity(policy.MinSnrDb))
        {
            reasons.Add("snr-unavailable");
        }
    }

    private static void AddSpeechReasons(
        List<string> reasons,
        double nonSilenceRatio,
        bool? overlap,
        AudioQualityPolicy policy)
    {
        if (policy.RequireSpeech && nonSilenceRatio <= 0.0)
        {
            reasons.Add("no-speech");
        }

        if (policy.RejectOverlap && overlap == true)
        {
            reasons.Add("overlap");
        }
    }

    private readonly record struct PcmStats(
        bool Finite,
        double SumSquares,
        double Peak,
        int Clipping,
        int Silent);
}
