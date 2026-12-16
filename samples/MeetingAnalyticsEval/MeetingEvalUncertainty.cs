namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

/// <summary>Confidence interval bounds for one rate. NaN bounds mean undefined.</summary>
public sealed record MeetingEvalInterval(double Lower, double Upper)
{
    public static MeetingEvalInterval Undefined { get; } = new(double.NaN, double.NaN);

    [JsonIgnore]
    public bool IsDefined => !double.IsNaN(Lower) && !double.IsNaN(Upper);
}

/// <summary>Intervals for one count-based rate under two assumptions.</summary>
public sealed record MeetingEvalRateUncertainty(
    MeetingEvalInterval ClusterBootstrap,
    MeetingEvalInterval IndependentWilson);

/// <summary>
/// Confidence intervals for aggregate rates. The cluster bootstrap resamples whole meetings,
/// so speaker rows inside one meeting are never treated as independent. The independent Wilson
/// interval is reported alongside it because the nonparametric bootstrap degenerates to [0, 0]
/// when no error was observed, while the Wilson upper bound stays above zero.
/// </summary>
public sealed record MeetingEvalUncertainty(
    double Level,
    int MeetingCount,
    int BootstrapReplicates,
    int BootstrapSeed,
    string ClusterUnit,
    string Method,
    MeetingEvalRateUncertainty Far,
    MeetingEvalRateUncertainty Frr,
    MeetingEvalRateUncertainty UnknownRejectionRate,
    MeetingEvalRateUncertainty Accuracy,
    MeetingEvalInterval DiarizationDer);

/// <summary>Computes clustered bootstrap and independent Wilson intervals from meeting rows.</summary>
public static class MeetingEvalIntervals
{
    public const double DefaultLevel = 0.95;
    public const int DefaultReplicates = 5000;
    public const int DefaultSeed = 0x56434943;
    public const string ClusterUnitName = "meeting";
    public const string MethodDescription =
        "Cluster bootstrap resamples whole meetings (percentile interval); independent Wilson treats all evaluated trials as independent; DiarizationDer is cluster bootstrap only.";

    private readonly record struct RateTotals(int Numerator, int Denominator);

    public static MeetingEvalUncertainty Compute(
        IReadOnlyList<MeetingEvalResult> meetings,
        double level = DefaultLevel,
        int replicates = DefaultReplicates,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        if (!(level > 0.0 && level < 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Level must be in (0, 1).");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replicates);

        int meetingCount = meetings.Count;
        var fars = new RateTotals[meetingCount];
        var frrs = new RateTotals[meetingCount];
        var unknowns = new RateTotals[meetingCount];
        var accuracies = new RateTotals[meetingCount];
        var derNumerators = new double[meetingCount];
        var derDenominators = new double[meetingCount];

        RateTotals farTotal = default;
        RateTotals frrTotal = default;
        RateTotals unknownTotal = default;
        RateTotals accuracyTotal = default;
        int farClusters = 0;
        int frrClusters = 0;
        int unknownClusters = 0;
        int accuracyClusters = 0;
        int derClusters = 0;

        for (int i = 0; i < meetingCount; i++)
        {
            MeetingEvalResult meeting = meetings[i];
            fars[i] = new RateTotals(meeting.FalseAccept, meeting.FalseAccept + meeting.TrueReject);
            frrs[i] = new RateTotals(meeting.FalseReject, meeting.TrueAccept + meeting.FalseReject);
            unknowns[i] = new RateTotals(meeting.UnknownRejected, meeting.UnknownCount);
            accuracies[i] = new RateTotals(meeting.TrueAccept + meeting.TrueReject, meeting.EvaluatedSpeakerCount);
            farTotal = Add(farTotal, fars[i]);
            frrTotal = Add(frrTotal, frrs[i]);
            unknownTotal = Add(unknownTotal, unknowns[i]);
            accuracyTotal = Add(accuracyTotal, accuracies[i]);
            farClusters += fars[i].Denominator > 0 ? 1 : 0;
            frrClusters += frrs[i].Denominator > 0 ? 1 : 0;
            unknownClusters += unknowns[i].Denominator > 0 ? 1 : 0;
            accuracyClusters += accuracies[i].Denominator > 0 ? 1 : 0;
            if (meeting.Diarization is { } diarization)
            {
                derNumerators[i] = diarization.MissedSpeechSeconds + diarization.FalseAlarmSeconds + diarization.SpeakerConfusionSeconds;
                derDenominators[i] = diarization.ReferenceSpeechSeconds;
                derClusters += derDenominators[i] > 0 ? 1 : 0;
            }
        }

        var farSamples = new double[replicates];
        var frrSamples = new double[replicates];
        var unknownSamples = new double[replicates];
        var accuracySamples = new double[replicates];
        var derSamples = new double[replicates];
        int farSampleCount = 0;
        int frrSampleCount = 0;
        int unknownSampleCount = 0;
        int accuracySampleCount = 0;
        int derSampleCount = 0;

        if (meetingCount >= 2)
        {
            var random = new SplitMix64(unchecked((ulong)(uint)seed));
            for (int b = 0; b < replicates; b++)
            {
                RateTotals far = default;
                RateTotals frr = default;
                RateTotals unknown = default;
                RateTotals accuracy = default;
                double derNumerator = 0;
                double derDenominator = 0;

                for (int j = 0; j < meetingCount; j++)
                {
                    int index = (int)(random.Next() % (ulong)meetingCount);
                    far = Add(far, fars[index]);
                    frr = Add(frr, frrs[index]);
                    unknown = Add(unknown, unknowns[index]);
                    accuracy = Add(accuracy, accuracies[index]);
                    derNumerator += derNumerators[index];
                    derDenominator += derDenominators[index];
                }

                AddSample(farSamples, ref farSampleCount, far);
                AddSample(frrSamples, ref frrSampleCount, frr);
                AddSample(unknownSamples, ref unknownSampleCount, unknown);
                AddSample(accuracySamples, ref accuracySampleCount, accuracy);
                if (derDenominator > 0)
                {
                    derSamples[derSampleCount++] = derNumerator / derDenominator;
                }
            }
        }

        MeetingEvalInterval farBootstrap = farClusters >= 2
            ? PercentileInterval(farSamples, farSampleCount, level)
            : MeetingEvalInterval.Undefined;
        MeetingEvalInterval frrBootstrap = frrClusters >= 2
            ? PercentileInterval(frrSamples, frrSampleCount, level)
            : MeetingEvalInterval.Undefined;
        MeetingEvalInterval unknownBootstrap = unknownClusters >= 2
            ? PercentileInterval(unknownSamples, unknownSampleCount, level)
            : MeetingEvalInterval.Undefined;
        MeetingEvalInterval accuracyBootstrap = accuracyClusters >= 2
            ? PercentileInterval(accuracySamples, accuracySampleCount, level)
            : MeetingEvalInterval.Undefined;
        MeetingEvalInterval derBootstrap = derClusters >= 2
            ? PercentileInterval(derSamples, derSampleCount, level)
            : MeetingEvalInterval.Undefined;

        double z = NormalQuantile(0.5 + level / 2.0);
        return new MeetingEvalUncertainty(
            level,
            meetingCount,
            replicates,
            seed,
            ClusterUnitName,
            MethodDescription,
            new MeetingEvalRateUncertainty(farBootstrap, WilsonInterval(farTotal, z)),
            new MeetingEvalRateUncertainty(frrBootstrap, WilsonInterval(frrTotal, z)),
            new MeetingEvalRateUncertainty(unknownBootstrap, WilsonInterval(unknownTotal, z)),
            new MeetingEvalRateUncertainty(accuracyBootstrap, WilsonInterval(accuracyTotal, z)),
            derBootstrap);
    }

    private static RateTotals Add(RateTotals left, RateTotals right) =>
        new(left.Numerator + right.Numerator, left.Denominator + right.Denominator);

    private static void AddSample(double[] samples, ref int count, RateTotals totals)
    {
        if (totals.Denominator > 0)
        {
            samples[count++] = (double)totals.Numerator / totals.Denominator;
        }
    }

    private static MeetingEvalInterval PercentileInterval(double[] samples, int count, double level)
    {
        if (count == 0)
        {
            return MeetingEvalInterval.Undefined;
        }

        Array.Sort(samples, 0, count);
        double alpha = (1.0 - level) / 2.0;
        return new MeetingEvalInterval(
            Quantile(samples, count, alpha),
            Quantile(samples, count, 1.0 - alpha));
    }

    private static double Quantile(double[] sorted, int count, double probability)
    {
        if (count == 1)
        {
            return sorted[0];
        }

        double position = (count - 1) * probability;
        int lower = (int)Math.Floor(position);
        int upper = Math.Min(count - 1, lower + 1);
        double weight = position - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * weight;
    }

    private static MeetingEvalInterval WilsonInterval(RateTotals totals, double z)
    {
        if (totals.Denominator <= 0)
        {
            return MeetingEvalInterval.Undefined;
        }

        double n = totals.Denominator;
        double p = (double)totals.Numerator / n;
        double z2 = z * z;
        double denominator = 1.0 + z2 / n;
        double center = (p + z2 / (2.0 * n)) / denominator;
        double half = z * Math.Sqrt(p * (1.0 - p) / n + z2 / (4.0 * n * n)) / denominator;
        return new MeetingEvalInterval(
            Math.Max(0.0, center - half),
            Math.Min(1.0, center + half));
    }

    private static double NormalQuantile(double p)
    {
        if (!(p > 0.0 && p < 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(p), p, "Probability must be in (0, 1).");
        }

        // Acklam's rational approximation, |error| < 1.15e-9.
        double[] a =
        [
            -3.969683028665376e+01,
            2.209460984245205e+02,
            -2.759285104469687e+02,
            1.383577518672690e+02,
            -3.066479806614716e+01,
            2.506628277459239e+00,
        ];
        double[] b =
        [
            -5.447609879822406e+01,
            1.615858368580409e+02,
            -1.556989798598866e+02,
            6.680131188771972e+01,
            -1.328068155288572e+01,
        ];
        double[] c =
        [
            -7.784894002430293e-03,
            -3.223964580411365e-01,
            -2.400758277161838e+00,
            -2.549732539343734e+00,
            4.374664141464968e+00,
            2.938163982698783e+00,
        ];
        double[] d =
        [
            7.784695709041462e-03,
            3.224671290700398e-01,
            2.445134137142996e+00,
            3.754408661907416e+00,
        ];
        const double low = 0.02425;
        const double high = 1.0 - low;

        if (p < low)
        {
            double q = Math.Sqrt(-2.0 * Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) /
                ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1.0);
        }

        if (p <= high)
        {
            double q = p - 0.5;
            double r = q * q;
            return (((((a[0] * r + a[1]) * r + a[2]) * r + a[3]) * r + a[4]) * r + a[5]) * q /
                (((((b[0] * r + b[1]) * r + b[2]) * r + b[3]) * r + b[4]) * r + 1.0);
        }

        {
            double q = Math.Sqrt(-2.0 * Math.Log(1.0 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) /
                ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1.0);
        }
    }

    private struct SplitMix64
    {
        private ulong state;

        public SplitMix64(ulong seed)
        {
            state = seed;
        }

        public ulong Next()
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
