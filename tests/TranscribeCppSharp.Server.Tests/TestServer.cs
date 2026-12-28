namespace TranscribeCppSharp.Server.Tests;

using System.Net.Http;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// A backend that answers instantly, so the HTTP contract can be tested on a
/// machine with no model, no native runtime and no GPU.
/// </summary>
internal sealed class FakeBackend : ITranscriptionBackend
{
    /// <summary>Every request the endpoints produced, in order.</summary>
    internal List<TranscriptionRequest> Requests { get; } = [];

    public string ModelId => "fake-model";

    public bool IsModelLoaded => true;

    public Task<TranscriptionOutput> TranscribeAsync(TranscriptionRequest request)
    {
        Requests.Add(request);
        return Task.FromResult(new TranscriptionOutput(
            "hello world",
            "en",
            12.5,
            [
                new TranscriptionSegment(0, 0, 6.25, "hello", request.Diarize ? 2 : null),
                new TranscriptionSegment(1, 6.25, 12.5, "world", request.Diarize ? 2 : null),
            ],
            [
                new TranscriptionWord("hello", 0, 1.2),
                new TranscriptionWord("world", 6.3, 7.4),
            ]));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A backend that answers only when the test lets it, for queue tests.</summary>
internal sealed class BlockingBackend : ITranscriptionBackend
{
    private readonly TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int calls;

    public string ModelId => "fake-model";

    public bool IsModelLoaded => true;

    /// <summary>Completes when a request has reached the backend.</summary>
    internal Task Entered => entered.Task;

    internal int Calls => Volatile.Read(ref calls);

    internal void Release() => release.TrySetResult(true);

    public async Task<TranscriptionOutput> TranscribeAsync(TranscriptionRequest request)
    {
        Interlocked.Increment(ref calls);
        entered.TrySetResult(true);
        await release.Task.ConfigureAwait(false);
        return new TranscriptionOutput("hello world", "en", 1, [], []);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A backend that never answers, and records whether the request token was cancelled.</summary>
internal sealed class CancellationObservingBackend : ITranscriptionBackend
{
    private readonly TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string ModelId => "fake-model";

    public bool IsModelLoaded => true;

    /// <summary>Completes when a request has reached the backend.</summary>
    internal Task Entered => entered.Task;

    /// <summary>Completes when the server passed a cancelled token to the backend.</summary>
    internal Task Canceled => canceled.Task;

    public async Task<TranscriptionOutput> TranscribeAsync(TranscriptionRequest request)
    {
        entered.TrySetResult(true);
        using var registration = request.CancellationToken.Register(() => canceled.TrySetResult(true));
        await Task.Delay(Timeout.InfiniteTimeSpan, request.CancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("unreachable");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A backend that gives each concurrent call a distinct answer and waits until both are in.</summary>
internal sealed class DistinctBlockingBackend : ITranscriptionBackend
{
    private readonly TaskCompletionSource<bool> bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int calls;

    public string ModelId => "fake-model";

    public bool IsModelLoaded => true;

    /// <summary>Completes when two calls have reached the backend.</summary>
    internal Task BothEntered => bothEntered.Task;

    internal void Release() => release.TrySetResult(true);

    public async Task<TranscriptionOutput> TranscribeAsync(TranscriptionRequest request)
    {
        int call = Interlocked.Increment(ref calls);
        if (call == 2)
        {
            bothEntered.TrySetResult(true);
        }

        await release.Task.ConfigureAwait(false);
        return new TranscriptionOutput($"call {call}", "en", 1, [], []);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A backend whose call fails, to test how the endpoint reports it.</summary>
internal sealed class ThrowingBackend(Func<Exception> failure) : ITranscriptionBackend
{
    public string ModelId => "fake-model";

    public bool IsModelLoaded => true;

    public Task<TranscriptionOutput> TranscribeAsync(TranscriptionRequest request)
        => Task.FromException<TranscriptionOutput>(failure());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A running server on a loopback port, plus the client pointed at it.</summary>
internal sealed class TestServer : IAsyncDisposable
{
    private TestServer(WebApplication app, HttpClient client)
    {
        App = app;
        Client = client;
    }

    internal WebApplication App { get; }

    internal HttpClient Client { get; }

    internal static async Task<TestServer> StartAsync(ServerOptions options, ITranscriptionBackend backend)
    {
        WebApplication app = ServerApp.Build(options, backend);
        await app.StartAsync();

        IServer server = app.Services.GetRequiredService<IServer>();
        string address = server.Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var client = new HttpClient { BaseAddress = new Uri(address) };
        return new TestServer(app, client);
    }

    /// <summary>A multipart body with the fields a client would send.</summary>
    internal static MultipartFormDataContent Form(
        string model = "fake-model",
        string? format = null,
        string? language = null,
        bool? diarize = null,
        bool wantWords = false,
        bool includeFile = true,
        string fileName = "clip.wav",
        string? prompt = null,
        string? temperature = null)
    {
        var form = new MultipartFormDataContent();
        if (includeFile)
        {
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes("not really a wav; the fake backend never reads it"));
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", fileName);
        }

        form.Add(new StringContent(model), "model");
        if (format is not null)
        {
            form.Add(new StringContent(format), "response_format");
        }

        if (language is not null)
        {
            form.Add(new StringContent(language), "language");
        }

        if (diarize is not null)
        {
            form.Add(new StringContent(diarize.Value ? "true" : "false"), "diarize");
        }

        if (wantWords)
        {
            form.Add(new StringContent("word"), "timestamp_granularities[]");
        }

        if (prompt is not null)
        {
            form.Add(new StringContent(prompt), "prompt");
        }

        if (temperature is not null)
        {
            form.Add(new StringContent(temperature), "temperature");
        }

        return form;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
    }
}
