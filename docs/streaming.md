---
title: Real-time streaming
nav_order: 9
---

# Real-time streaming

`StreamSession` turns a live audio source into a growing transcript: you feed it
chunks as they arrive and read the current text at any point. The wrapper exposes
the upstream stream extension for the models that have one.

<!-- @readme streaming-transcription -->
```csharp
stream.Begin();
int chunkSize = 16000; // 1 second
for (int i = 0; i < pcm.Length; i += chunkSize)
{
    int length = Math.Min(chunkSize, pcm.Length - i);
    var chunk = pcm.AsSpan(i, length);
    stream.Feed(chunk);
}
stream.Complete();
var text = stream.GetCurrentText();
```
<!-- @end streaming-transcription -->

`Begin()` resets the stream, `Feed()` submits one chunk of 16 kHz mono float PCM
and returns a `StreamUpdateResult`, `Complete()` flushes what is buffered and also
returns a `StreamUpdateResult`, and `GetCurrentText()` returns a `StreamTextResult`
carrying the current text as *full*, *committed* and *tentative*. Reading the
current text before `Complete()` gives a partial transcript — that is the point of
the incremental API, and it is the reason the CLI does not expose streaming
([what the CLI does not do](cli.md#what-the-cli-does-not-do)).

## Before you build on it

**The streaming numbers in this repo are historical and model-specific.** The
original measurements in [Streaming benchmarks](streaming-bench.md) were taken
against transcribe.cpp 0.2.4 with Moonshine streaming tiny. A recheck against
the pinned 0.6.0 runtime is recorded on that page; the headline corrections are:

- **The CPU crash at ~82 s is fixed upstream.** It was a 0.2.4 bug (an
  out-of-bounds read past the model's 81.9 s frame limit); transcribe.cpp 0.4.1
  fixed it and bounded the Moonshine streaming encoder memory. On 0.6.0 the
  stream does **not** abort at feed 83; it emits the native warning that the
  model's 4096-frame limit was reached, ignores later audio, and ends cleanly.
- **The model ceiling remains.** `moonshine-streaming-tiny` reports
  `maxAudioMs = 81920`: no single stream can process past ~82 s. Close or reset
  the utterance before that, or use another streaming model. The desktop app's
  **Utterance (s)** setting does this; the wrapper takes no position on it.
- **Long streams are still expensive on weak/loaded CPUs.** On a recheck with
  8 logical CPUs and load ~2.6, the 198 s tiled run reported RTF 1.280 and a
  worst `Feed()` of 23 231 ms against a 1 000 ms budget, while the first text
  arrived at 270 ms and first commit at 750 ms. Those absolute numbers are not
  comparable to the earlier 12-CPU/Quadro run, but do not assume a stream keeps
  up without measuring on your hardware. No decode-interval or commit-policy
  knob removed the cost in the runs measured.
- **The old “0.35 → 1.28 RTF just from length” and “11 s worst feed” numbers
  should not be quoted as 0.6.0 facts**: the former mixed ignored audio and the
  latter was load contention. See the corrections and the 0.6.0 recheck in
  [Streaming benchmarks](streaming-bench.md).

With a bounded utterance the incremental API still delivers low perceived
latency: first text and first committed words arrived in hundreds of
milliseconds in the measured runs. `StreamParamsBuilder.WithCommitPolicy` and
the per-family extension builders remain available, but they did not make the
long-run cost disappear.

## Two limits worth knowing

- **No speaker attribution on an ASR stream.** `transcribe_stream_params` has no `diarize`
  field in transcribe.cpp v0.6.0, so a `StreamSession` cannot request it. The separate
  DIARIZE role has its own push-audio stream in 0.6; see
  [Streaming diarization](diarization.md#streaming-diarization).
- **Not thread-safe.** A `StreamSession` is a view over a `Session` and shares
  its state — see [Concurrency](concurrency.md#thread-safety).

## Ordering and disposal

A stream keeps native state (including a KV cache) for the session's lifetime.
Dispose the `StreamSession` before its `Model`, and do not rely on the GC
finalizer for cleanup — see [Dispose discipline](concurrency.md#dispose-discipline).
