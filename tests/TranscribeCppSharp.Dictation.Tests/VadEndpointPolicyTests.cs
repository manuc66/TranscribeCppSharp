using TranscribeCppSharp.Dictation.Vad;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the pure VAD endpoint policy.</summary>
public class VadEndpointPolicyTests
{
    private const int FrameSamples = 512; // 32 ms at 16 kHz
    private const int SampleRate = 16_000;

    private static List<VadEndpointUpdate> Feed(
        VadEndpointPolicy policy,
        float probability,
        int frames,
        int frameSamples = FrameSamples,
        int sampleRate = SampleRate)
    {
        var updates = new List<VadEndpointUpdate>();
        for (int i = 0; i < frames; i++)
        {
            VadEndpointUpdate update = policy.Observe(probability, frameSamples, sampleRate);
            if (update != VadEndpointUpdate.None)
            {
                updates.Add(update);
            }
        }

        return updates;
    }

    [Fact]
    public void SilenceAloneRaisesNoEvents()
    {
        var policy = new VadEndpointPolicy();

        List<VadEndpointUpdate> events = Feed(policy, 0.05f, 100);

        Assert.Empty(events);
        Assert.False(policy.IsSpeech);
    }

    [Fact]
    public void SustainedSpeechThenSilenceStartsAndEndsOneRun()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 250, MinSilenceMs: 700, HangoverMs: 120));

        List<VadEndpointUpdate> speech = Feed(policy, 0.9f, 8); // 256 ms
        VadEndpointUpdate started = Assert.Single(speech);
        Assert.True(started.SpeechStarted);
        Assert.True(policy.IsSpeech);

        // 30 low frames = 960 ms, above 700 + 120 ms.
        List<VadEndpointUpdate> silence = Feed(policy, 0.1f, 30);
        VadEndpointUpdate ended = Assert.Single(silence);
        Assert.True(ended.SpeechEnded);
        Assert.False(ended.AutoStopRequested);
        Assert.False(policy.IsSpeech);
    }

    [Fact]
    public void ShortNoiseBurstNeverStartsARun()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 250, MinSilenceMs: 100, HangoverMs: 0));

        Feed(policy, 0.9f, 3); // 96 ms
        List<VadEndpointUpdate> after = Feed(policy, 0.1f, 40);

        Assert.Empty(after);
        Assert.False(policy.IsSpeech);
    }

    [Fact]
    public void SilenceShorterThanTheThresholdDoesNotEnd()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 250, MinSilenceMs: 700, HangoverMs: 120));

        Feed(policy, 0.9f, 8);
        List<VadEndpointUpdate> shortSilence = Feed(policy, 0.1f, 20); // 640 ms < 820 ms needed

        Assert.Empty(shortSilence);
        Assert.True(policy.IsSpeech);
    }

    [Fact]
    public void HangoverDelaysTheEndpoint()
    {
        var withoutHangover = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 0, MinSilenceMs: 300, HangoverMs: 0));
        var withHangover = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 0, MinSilenceMs: 300, HangoverMs: 200));

        Feed(withoutHangover, 0.9f, 1);
        Feed(withHangover, 0.9f, 1);

        // 12 low frames = 384 ms: ends without hangover (>= 300), not with (384 - 200 < 300).
        Assert.Contains(Feed(withoutHangover, 0.1f, 12), u => u.SpeechEnded);
        Assert.DoesNotContain(Feed(withHangover, 0.1f, 12), u => u.SpeechEnded);
    }

    [Fact]
    public void AutoStopIsRaisedWithTheEndpointWhenEnabled()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 0, MinSilenceMs: 100, HangoverMs: 0, AutoStop: true));

        Feed(policy, 0.9f, 1);
        List<VadEndpointUpdate> events = Feed(policy, 0.1f, 10);

        VadEndpointUpdate ended = Assert.Single(events);
        Assert.True(ended.SpeechEnded);
        Assert.True(ended.AutoStopRequested);
    }

    [Fact]
    public void ResetClearsAnActiveRun()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(MinSpeechMs: 0));
        Feed(policy, 0.9f, 5);
        Assert.True(policy.IsSpeech);

        policy.Reset();

        Assert.False(policy.IsSpeech);
        Assert.Empty(Feed(policy, 0.1f, 50));
    }

    [Fact]
    public void ThresholdIsInclusiveAndNaNCountsAsSilence()
    {
        var policy = new VadEndpointPolicy(new VadEndpointOptions(Threshold: 0.5f, MinSpeechMs: 0, MinSilenceMs: 1000, HangoverMs: 0));

        Assert.True(policy.Observe(0.5f, FrameSamples, SampleRate).SpeechStarted);
        Assert.False(policy.Observe(float.NaN, FrameSamples, SampleRate).SpeechEnded);
        Assert.False(policy.Observe(0.0f, FrameSamples, SampleRate).SpeechEnded);

        var silence = new VadEndpointPolicy(new VadEndpointOptions(Threshold: 0.5f, MinSpeechMs: 0, MinSilenceMs: 32, HangoverMs: 0));
        silence.Observe(0.5f, FrameSamples, SampleRate);
        Assert.True(silence.Observe(0.0f, FrameSamples, SampleRate).SpeechEnded);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(1.1f)]
    [InlineData(float.NaN)]
    public void InvalidThresholdIsRejected(float threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VadEndpointOptions(Threshold: threshold).Validate());
    }

    [Fact]
    public void InvalidFrameArgumentsAreRejected()
    {
        var policy = new VadEndpointPolicy();
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.Observe(0.9f, 0, 16_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.Observe(0.9f, 512, 0));
    }
}
