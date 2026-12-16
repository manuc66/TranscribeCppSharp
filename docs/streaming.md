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

The measurements in [Streaming benchmarks](streaming-bench.md) are from one
machine (8 logical CPUs, tiled audio, pinned **transcribe.cpp 0.6.0**) and one
model (`moonshine-streaming-tiny`). What they establish:

- **The model has a hard ceiling.** `moonshine-streaming-tiny` reports
  `maxAudioMs = 81920` (4096 frames, 81.9 s); later audio is ignored and the
  transcript ends there cleanly. Close or reset the utterance before ~82 s, or
  use a model without that ceiling. The desktop app's **Utterance (s)** setting
  does this; the wrapper takes no position on it.
- **Long streams can cost more than real time on weak/loaded CPUs.** The 198 s
  tiled run reported RTF 1.280 and a worst `Feed()` of 23 231 ms against a
  1 000 ms budget, while the first text arrived at 270 ms and first commit at
  750 ms. Measure on your hardware before promising live throughput; no
  decode-interval or commit-policy knob has been shown to remove that cost.
- **No native abort occurred.** The stream ran all 198 s and stopped cleanly at
  the model ceiling.

With a bounded utterance the incremental API still delivers low perceived
latency: first text and first committed words arrived in hundreds of
milliseconds in the measured run. `StreamParamsBuilder.WithCommitPolicy`, the
per-family extension builders and `--min-decode-interval` remain available for
models/backends where they matter, but only Moonshine on CPU was measured.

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
