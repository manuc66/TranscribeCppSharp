namespace TranscribeCppSharp.Voiceprint;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

/// <summary>
/// Local CPU <see cref="ISpeakerEmbedder"/> for dynamic feature-input ReDimNet2-B6 ONNX models.
/// The official waveform frontend is reproduced in managed FP32 code; model weights are not bundled.
/// </summary>
/// <remarks>This type is not thread-safe. The default product embedder remains <see cref="SherpaOnnxSpeakerEmbedder"/>.</remarks>
public sealed class ReDimNet2SpeakerEmbedder : ISpeakerEmbedder, IDisposable
{
    private const int ExpectedDimension = 192;

    private readonly InferenceSession session;
    private readonly string inputName;
    private bool disposed;

    /// <summary>Creates a local single-process CPU ReDimNet2-B6 embedder.</summary>
    /// <param name="modelPath">Dynamic ONNX model accepting <c>[1, 1, 72, T]</c> log-Mel features.</param>
    /// <param name="modelId">Stable id persisted with voiceprints; pin checkpoint and export version.</param>
    /// <param name="numThreads">ONNX Runtime intra/inter-op CPU thread count.</param>
    /// <param name="modelSha256">Optional expected SHA-256 of the model file.</param>
    public ReDimNet2SpeakerEmbedder(string modelPath, string modelId, int numThreads = 1, string? modelSha256 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numThreads);
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("Speaker embedding model not found.", modelPath);
        }

        if (modelSha256 is not null && !ModelSha256Verifier.Verify(modelPath, modelSha256))
        {
            throw new ArgumentException("Speaker embedding model SHA-256 mismatch.", nameof(modelSha256));
        }

        var options = new SessionOptions
        {
            IntraOpNumThreads = numThreads,
            InterOpNumThreads = numThreads,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        session = new InferenceSession(modelPath, options);
        KeyValuePair<string, NodeMetadata> input = session.InputMetadata.Single();
        KeyValuePair<string, NodeMetadata> output = session.OutputMetadata.Single();
        int[] inputShape = input.Value.Dimensions.ToArray();
        int[] outputShape = output.Value.Dimensions.ToArray();
        if (inputShape.Length != 4
            || inputShape[0] != 1
            || inputShape[1] != 1
            || inputShape[2] != ReDimNet2MelFrontend.MelBins
            || inputShape[3] >= 0
            || outputShape.Length != 2
            || outputShape[0] != 1
            || outputShape[1] != ExpectedDimension)
        {
            session.Dispose();
            throw new ArgumentException("Expected a dynamic ReDimNet2-B6 model with input [1,1,72,T] and output [1,192].", nameof(modelPath));
        }

        inputName = input.Key;
        ModelId = modelId;
    }

    /// <inheritdoc />
    public string ModelId { get; }

    /// <inheritdoc />
    public int SampleRate => ReDimNet2MelFrontend.SampleRate;

    /// <inheritdoc />
    public int Dimension => ExpectedDimension;

    /// <inheritdoc />
    public ValueTask<float[]> EmbedAsync(ReadOnlyMemory<float> pcm16kMono, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        float[] features = ReDimNet2MelFrontend.ComputeMel(pcm16kMono.Span);
        int frames = features.Length / ReDimNet2MelFrontend.MelBins;
        var input = new DenseTensor<float>(features, [1, 1, ReDimNet2MelFrontend.MelBins, frames]);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, input)]);
        cancellationToken.ThrowIfCancellationRequested();
        Tensor<float> tensor = results.Single().AsTensor<float>();
        if (!tensor.Dimensions.SequenceEqual([1, ExpectedDimension]))
        {
            throw new InvalidOperationException("ReDimNet2 returned an invalid embedding shape.");
        }

        float[] embedding = tensor.ToArray();
        foreach (float value in embedding)
        {
            if (!float.IsFinite(value))
            {
                throw new InvalidOperationException("ReDimNet2 returned NaN or infinity.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(embedding);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        session.Dispose();
        disposed = true;
        GC.SuppressFinalize(this);
    }
}
