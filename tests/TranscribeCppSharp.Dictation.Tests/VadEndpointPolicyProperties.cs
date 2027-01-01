using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Vad;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of the pure VAD endpoint state machine.</summary>
public class VadEndpointPolicyProperties
{
    private const int FrameSamples = 512;
    private const int SampleRate = 16_000;

    private static float ProbabilityFor(int seed) => (seed & 0xFFFF) / 65535f;

    [Property(MaxTest = 300)]
    public bool ArbitraryProbabilitiesNeverEndWithoutStarting(int[] seeds)
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 64, MinSilenceMs: 128, HangoverMs: 32));
        bool started = false;

        foreach (int seed in seeds)
        {
            VadEndpointUpdate update = policy.Observe(ProbabilityFor(seed), FrameSamples, SampleRate);
            if (update.SpeechStarted)
            {
                Assert.False(started, "SpeechStarted fired while already started");
                started = true;
            }

            if (update.SpeechEnded)
            {
                Assert.True(started, "SpeechEnded fired without a prior SpeechStarted");
                started = false;
            }
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool EventsAreDeterministic(int[] seeds)
    {
        VadEndpointUpdate[] Run()
        {
            var policy = new VadEndpointPolicy();
            return seeds
                .Select(seed => policy.Observe(ProbabilityFor(seed), FrameSamples, SampleRate))
                .Where(u => u != VadEndpointUpdate.None)
                .ToArray();
        }

        Assert.Equal(Run(), Run());
        return true;
    }

    [Property(MaxTest = 200)]
    public bool AllSilenceNeverRaisesEvents(int[] seeds)
    {
        var policy = new VadEndpointPolicy();
        foreach (int seed in seeds)
        {
            VadEndpointUpdate update = policy.Observe(0.01f + (ProbabilityFor(seed) * 0.1f), FrameSamples, SampleRate);
            Assert.Equal(VadEndpointUpdate.None, update);
        }

        Assert.False(policy.IsSpeech);
        return true;
    }

    [Property(MaxTest = 100)]
    public bool ResetMakesThePolicyForgetTheRun(int seed)
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 0));
        for (int i = 0; i < 20; i++)
        {
            policy.Observe(ProbabilityFor(seed + i), FrameSamples, SampleRate);
        }

        policy.Reset();
        Assert.False(policy.IsSpeech);

        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(VadEndpointUpdate.None, policy.Observe(0.05f, FrameSamples, SampleRate));
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool SustainedSpeechFollowedByLongSilenceAlwaysEnds(int speechFramesSeed, int silenceFramesSeed)
    {
        int speechFrames = 8 + (speechFramesSeed & 7); // 8..15 frames, >= 256 ms
        int silenceFrames = 30 + (silenceFramesSeed & 31); // >= 960 ms
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 250, MinSilenceMs: 400, HangoverMs: 0));

        bool started = false;
        bool ended = false;
        for (int i = 0; i < speechFrames; i++)
        {
            VadEndpointUpdate u = policy.Observe(0.95f, FrameSamples, SampleRate);
            started |= u.SpeechStarted;
        }

        Assert.True(started);
        for (int i = 0; i < silenceFrames; i++)
        {
            VadEndpointUpdate u = policy.Observe(0.05f, FrameSamples, SampleRate);
            ended |= u.SpeechEnded;
        }

        Assert.True(ended);
        Assert.False(policy.IsSpeech);
        return true;
    }
}
