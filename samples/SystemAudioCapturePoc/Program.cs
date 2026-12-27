using System.Globalization;
using System.Runtime.InteropServices;
using SystemAudioCapturePoc;

const int SampleRate = 16000;

double seconds = 5;
string? output = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--seconds" when i + 1 < args.Length:
            if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                || seconds <= 0 || seconds > 600)
            {
                Console.Error.WriteLine("--seconds must be a number above 0 and at most 600.");
                return 2;
            }

            break;
        case "--out" when i + 1 < args.Length:
            output = args[++i];
            break;
        default:
            Console.Error.WriteLine("usage: SystemAudioCapturePoc [--seconds N] [--out file.wav]");
            return 2;
    }
}

output ??= $"system-audio-{DateTime.UtcNow:yyyyMMdd-HHmmss}.wav";

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

ISystemAudioCapture capture;
try
{
    capture = SystemAudioCaptureFactory.Create();
}
catch (PlatformNotSupportedException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

using var captureLifetime = capture;
var samples = new List<float>();

try
{
    capture.StartCapture();
    var wall = System.Diagnostics.Stopwatch.StartNew();
    while (!stop.IsCancellationRequested && wall.Elapsed.TotalSeconds < seconds)
    {
        float[] chunk = capture.ReadAvailable();
        if (chunk.Length > 0)
        {
            samples.AddRange(chunk);
        }

        await Task.Delay(50);
    }

    // Drain what arrived between the last poll and the stop.
    float[] tail = capture.ReadAvailable();
    if (tail.Length > 0)
    {
        samples.AddRange(tail);
    }

    capture.StopCapture();
}
catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

float[] pcm = [.. samples];
WavFile.WriteMono16K(output, pcm);

double duration = (double)pcm.Length / SampleRate;
float peak = 0;
double sumSquares = 0;
foreach (float sample in pcm)
{
    float abs = Math.Abs(sample);
    if (abs > peak)
    {
        peak = abs;
    }

    sumSquares += sample * sample;
}

double rms = pcm.Length == 0 ? 0 : Math.Sqrt(sumSquares / pcm.Length);
Console.WriteLine($"platform : {RuntimeInformation.RuntimeIdentifier}");
Console.WriteLine($"source   : {capture.Description}");
Console.WriteLine($"captured : {pcm.Length} samples = {duration.ToString("0.00", CultureInfo.InvariantCulture)} s @ {SampleRate} Hz mono");
Console.WriteLine($"levels   : peak {peak.ToString("0.0000", CultureInfo.InvariantCulture)}, rms {rms.ToString("0.0000", CultureInfo.InvariantCulture)}");
Console.WriteLine($"wrote    : {Path.GetFullPath(output)}");
if (peak == 0)
{
    Console.WriteLine("note     : the capture is entirely silent; check that something is playing through the default output.");
}

return 0;
