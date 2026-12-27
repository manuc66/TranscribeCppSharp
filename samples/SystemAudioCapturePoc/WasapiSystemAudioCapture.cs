using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SystemAudioCapturePoc;

/// <summary>
/// Captures Windows playback audio through NAudio's WASAPI loopback recorder.
/// </summary>
/// <remarks>
/// The capture delivers the device mix format (commonly 48 kHz stereo float);
/// the sample pipeline converts it to mono and resamples it to 16 kHz. Only
/// mono and stereo device formats are accepted in this POC. This backend
/// compiles on every platform but is selected only on Windows; it was not
/// runtime-tested on Windows when the POC was added.
/// </remarks>
internal sealed class WasapiSystemAudioCapture : ISystemAudioCapture
{
    private const int SampleRate = 16000;
    private const int MaxPendingSamples = 1 << 18;

    private readonly object _gate = new();
    private readonly List<float> _pending = [];
    private WasapiRecorder? _recorder;
    private BufferedWaveProvider? _buffer;
    private CancellationTokenSource? _pumpCts;
    private Task? _pump;
    private string? _error;
    private bool _disposed;

    public string Description => "NAudio WASAPI loopback (default playback device)";

    public void StartCapture()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WASAPI loopback capture only runs on Windows.");
        }

        if (_recorder is not null)
        {
            return;
        }

        lock (_gate)
        {
            _pending.Clear();
            _error = null;
        }

        WasapiRecorder recorder = new WasapiRecorderBuilder()
            .WithLoopbackCapture()
            .WithSharedMode()
            .Build();
        var buffer = new BufferedWaveProvider(recorder.WaveFormat) { DiscardOnBufferOverflow = true };
        ISampleProvider pipeline = buffer.ToSampleProvider();
        int channels = pipeline.WaveFormat.Channels;
        if (channels == 2)
        {
            pipeline = pipeline.ToMono(0.5f, 0.5f);
        }
        else if (channels != 1)
        {
            WaveFormat format = recorder.WaveFormat;
            recorder.Dispose();
            throw new NotSupportedException(
                $"WASAPI loopback device format has {channels} channels; this POC supports mono or stereo only "
                + $"({format}).");
        }

        if (pipeline.WaveFormat.SampleRate != SampleRate)
        {
            pipeline = new WdlResamplingSampleProvider(pipeline, SampleRate);
        }

        var cts = new CancellationTokenSource();
        _recorder = recorder;
        _buffer = buffer;
        _pumpCts = cts;
        recorder.DataAvailable += OnDataAvailable;
        recorder.RecordingStopped += OnRecordingStopped;
        recorder.StartRecording();
        _pump = Task.Run(() => PumpAsync(pipeline, cts.Token), CancellationToken.None);
    }

    public void StopCapture()
    {
        WasapiRecorder? recorder = _recorder;
        _recorder = null;
        if (recorder is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            recorder.StopRecording();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The device can disappear while stopping; cleanup still has to run.
        }

        _pumpCts?.Cancel();
        try
        {
            _pump?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The pump reports capture errors through _error, not by faulting.
        }

        recorder.DataAvailable -= OnDataAvailable;
        recorder.RecordingStopped -= OnRecordingStopped;
        recorder.Dispose();
        _pumpCts?.Dispose();
        _pumpCts = null;
        _pump = null;
        _buffer = null;

        lock (_gate)
        {
            _pending.Clear();
            _error = null;
        }
    }

    public float[] ReadAvailable()
    {
        lock (_gate)
        {
            if (_error is not null)
            {
                throw new InvalidOperationException($"system audio capture stopped: {_error}");
            }

            if (_pending.Count == 0)
            {
                return [];
            }

            float[] samples = _pending.ToArray();
            _pending.Clear();
            return samples;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopCapture();
        GC.SuppressFinalize(this);
    }

    private void OnDataAvailable(
        ReadOnlySpan<byte> data,
        AudioClientBufferFlags flags,
        long devicePosition,
        long qpcPosition)
    {
        BufferedWaveProvider? buffer = _buffer;
        if (buffer is null || data.IsEmpty)
        {
            return;
        }

        buffer.AddSamples(data);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
        {
            return;
        }

        lock (_gate)
        {
            _error = e.Exception.Message;
        }
    }

    private async Task PumpAsync(ISampleProvider pipeline, CancellationToken token)
    {
        var chunk = new float[4096];
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = pipeline.Read(chunk);
                if (read > 0)
                {
                    lock (_gate)
                    {
                        _pending.AddRange(chunk.AsSpan(0, read));
                        int excess = _pending.Count - MaxPendingSamples;
                        if (excess > 0)
                        {
                            _pending.RemoveRange(0, excess);
                        }
                    }
                }
                else
                {
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Stop cancelled the pump.
        }
    }
}
