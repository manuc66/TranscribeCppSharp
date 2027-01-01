using System.Diagnostics;
using CodeVad;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;

const int FramesPerSecond = 160;

string? root = AppContext.BaseDirectory;
while (root is not null && !File.Exists(Path.Combine(root, "test-audio", "jfk.wav")))
{
    root = Directory.GetParent(root)?.FullName;
}

if (root is null)
{
    Console.Error.WriteLine("cannot find repository root (test-audio/jfk.wav)");
    return 1;
}

string vadModelPath = Path.Combine(root, "test-models", "silero-vad-v6.2-F32.gguf");
if (!File.Exists(vadModelPath))
{
    Console.Error.WriteLine($"missing Silero model: {vadModelPath}");
    return 1;
}

var cases = new List<(string Name, float[] Pcm)>
{
    ("jfk.wav", PcmExtensions.ReadWavToPcm(Path.Combine(root, "test-audio", "jfk.wav"))),
    ("disfluent.wav", PcmExtensions.ReadWavToPcm(Path.Combine(root, "tests", "TranscribeCppSharp.Interop.Tests", "Assets", "disfluent.wav"))),
    ("silence 2s", new float[32000]),
    ("white noise 2s", MakeNoise(32000, 2000, 7)),
    ("tone 440 Hz 2s", MakeTone(32000, 440, 0.3f)),
};

using var model = Model.Load(vadModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
using var silero = model.CreateVadSession(p => p.WithThreads(1));

Console.WriteLine($"code-vad (C# port) vs Silero VAD v6.2 (transcribe.cpp, CPU)");
Console.WriteLine($"Silero frame: {model.GetVadInfo().FrameSamples} samples; code-vad frame: 160 samples (10 ms)");
Console.WriteLine();

foreach (var (name, pcmFloat) in cases)
{
    short[] pcm16 = new short[pcmFloat.Length];
    for (int i = 0; i < pcm16.Length; i++)
    {
        pcm16[i] = (short)Math.Clamp(MathF.Round(pcmFloat[i] * 32768f), -32768f, 32767f);
    }

    // Warm up both and measure.
    RunCodeVad(pcm16, out _, out _);
    double codeSec = Measure(5, () => RunCodeVad(pcm16, out _, out _));
    silero.Run(pcmFloat);
    double sileroSec = Measure(5, () => silero.Run(pcmFloat));

    RunCodeVad(pcm16, out float[] codeProbs, out int[] codeDecisions);
    var sileroResult = silero.Run(pcmFloat);

    double duration = pcmFloat.Length / 16000.0;
    double codeSpeech = codeDecisions.Count(d => d != 0) / 100.0;
    int codeSegments = CountSegments(codeDecisions);
    double sileroSpeech = sileroResult.Segments.Sum(s => s.EndSample - s.StartSample) / 16000.0;
    int sileroSegments = sileroResult.Segments.Count;
    double sileroDecisionSpeech = sileroResult.Probabilities.Count(p => p >= 0.5f) * 512.0 / 16000.0;
    double agreement = Agreement(codeDecisions, pcm16.Length, sileroResult.Probabilities);
    double probMeanCode = codeProbs.Average();
    double probMeanSilero = sileroResult.Probabilities.Average();

    Console.WriteLine($"[{name}] duration {duration:0.00}s, samples {pcm16.Length}");
    Console.WriteLine($"  code-vad : {codeSpeech:0.00}s speech ({100.0 * codeSpeech / duration:0.0}%), {codeSegments} segments, mean prob {probMeanCode:0.000}, {codeSec * 1000:0.0} ms/run, RTF {codeSec / duration:0.00000}");
    Console.WriteLine($"  silero   : {sileroSpeech:0.00}s segments ({sileroDecisionSpeech:0.00}s @p>=0.5), {sileroSegments} segments, mean prob {probMeanSilero:0.000}, {sileroSec * 1000:0.0} ms/run, RTF {sileroSec / duration:0.00000}");
    Console.WriteLine($"  frame decision agreement @p>=0.5: {agreement:0.0}%");
    if (agreement < 90.0)
    {
        PrintTimeline(pcmFloat, codeProbs, codeDecisions, sileroResult);
    }

    Console.WriteLine();
}

return 0;

static void PrintTimeline(float[] pcm, float[] codeProbs, int[] codeDecisions, VadSession.VadResult silero)
{
    int seconds = (int)Math.Ceiling(pcm.Length / 16000.0);
    Console.WriteLine("    t(s)  rms_db  code_p  code_on%  silero_p");
    for (int sec = 0; sec < seconds; sec++)
    {
        int start = sec * 16000;
        int len = Math.Min(16000, pcm.Length - start);
        double rms = 0;
        for (int i = 0; i < len; i++)
        {
            rms += pcm[start + i] * pcm[start + i];
        }

        rms = Math.Sqrt(rms / len);
        double db = 20.0 * Math.Log10(Math.Max(rms, 1e-9));
        int cf0 = sec * 100;
        int cf1 = Math.Min(codeProbs.Length, cf0 + 100);
        double cp = cf0 < cf1 ? codeProbs.AsSpan(cf0, cf1 - cf0).ToArray().Average() : 0;
        int onFrames = 0;
        for (int f = cf0; f < cf1; f++)
        {
            if (codeDecisions[f] != 0)
            {
                onFrames++;
            }
        }

        double on = cf0 < cf1 ? 100.0 * onFrames / (cf1 - cf0) : 0;
        int sf0 = sec * 16000 / 512;
        int sf1 = Math.Min(silero.Probabilities.Count, ((sec + 1) * 16000 + 511) / 512);
        double sp = sf0 < sf1 ? silero.Probabilities.Skip(sf0).Take(sf1 - sf0).Average() : 0;
        Console.WriteLine($"    {sec,3}  {db,6:0.0}  {cp,6:0.00}  {on,7:0.0}  {sp,8:0.00}");
    }
}

static void RunCodeVad(short[] pcm, out float[] probs, out int[] decisions)
{
    var detector = new CodeVadDetector();
    int frameCount = pcm.Length / FramesPerSecond;
    probs = new float[frameCount];
    decisions = new int[frameCount];
    for (int f = 0; f < frameCount; f++)
    {
        probs[f] = detector.PushFrame(pcm.AsSpan(f * FramesPerSecond, FramesPerSecond), out bool speech);
        decisions[f] = speech ? 1 : 0;
    }
}

static double Measure(int iterations, Action action)
{
    var sw = Stopwatch.StartNew();
    for (int i = 0; i < iterations; i++)
    {
        action();
    }

    sw.Stop();
    return sw.Elapsed.TotalSeconds / iterations;
}

static int CountSegments(int[] decisions)
{
    int segments = 0;
    int prev = 0;
    foreach (int d in decisions)
    {
        if (d != 0 && prev == 0)
        {
            segments++;
        }

        prev = d;
    }

    return segments;
}

static double Agreement(int[] codeDecisions, int totalSamples, IReadOnlyList<float> sileroProbs)
{
    int agree = 0;
    int count = 0;
    for (int f = 0; f < codeDecisions.Length; f++)
    {
        long center = (f * 160L) + 80;
        int sf = (int)(center / 512);
        if (sf >= sileroProbs.Count)
        {
            continue;
        }

        bool sileroSpeech = sileroProbs[sf] >= 0.5f;
        bool codeSpeech = codeDecisions[f] != 0;
        if (sileroSpeech == codeSpeech)
        {
            agree++;
        }

        count++;
    }

    return count == 0 ? 0 : 100.0 * agree / count;
}

static float[] MakeNoise(int count, int amplitude, uint seed)
{
    uint s = seed;
    var pcm = new float[count];
    for (int i = 0; i < count; i++)
    {
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        int v = (int)(s % (uint)(2 * amplitude)) - amplitude;
        pcm[i] = v / 32768f;
    }

    return pcm;
}

static float[] MakeTone(int count, double hz, float amplitude)
{
    var pcm = new float[count];
    for (int i = 0; i < count; i++)
    {
        pcm[i] = amplitude * MathF.Sin((float)(2.0 * Math.PI * hz * i / 16000.0));
    }

    return pcm;
}
