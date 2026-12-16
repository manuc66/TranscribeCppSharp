---
title: Streaming benchmarks
nav_order: 11
---

# Streaming benchmarks

The wrapper ships no real-time guarantees. Every streaming test in the suite is
a `SkippableFact` that returns early on `Status.ErrNotImplemented`, and the CLI
omits timing lines on purpose, so nothing here is verified as "keeps up with
live audio" on your hardware.

The numbers on this page come from `StreamingBench`, rechecked on **2026-12-16**
against the repository's pinned **transcribe.cpp 0.6.0** native libraries.

**They are one machine, not a specification.** Run the bench on your own
hardware before building a live pipeline. The bench prints the load average
beside every result.

## What it measures

RTF alone answers the wrong question. A stream can average below 1.0 and still
be unusable if one feed takes longer than the audio it was given — the buffer
underruns at exactly that feed, and the transcript stutters. The bench reports:

| Metric | Why |
|--------|-----|
| **RTF** | total compute / audio duration. Below 1.0 to keep up on average. |
| **max feed** | the worst single `Feed()`, against that chunk's own audio duration. This is what underruns, not the average. |
| **time to first text** | wall time until `GetCurrentText()` is non-empty — the latency a user perceives at stream start. |
| **time to first commit** | wall time until `CommittedText` is non-empty — when the first stable word appears. |

> **The audio here is tiled, and that is the main threat to these results.**
> The source clip is repeated (`--repeat`) to accumulate enough context to see a
> trend. Tiled audio is degenerate: the model hears the same sentence over and
> over and keeps generating, so it decodes continuously with no silence to idle
> in. Real speech has pauses, and its token rate will be lower. Treat the
> absolute figures as an upper bound on cost, not a prediction for your audio.

## Setup

- Linux x64, **8 logical CPUs**, 15 GiB RAM, load average 2.62 / 1.43 / 1.52 at
  start.
- GPU: only an Intel HD Graphics 4600 with incomplete Vulkan support; the run
  forced **CPU** (`--backend=cpu`).
- Native runtime: the pinned **transcribe.cpp 0.6.0** libraries.
- Model: `moonshine-streaming-tiny-Q8_0.gguf`, 50 462 816 bytes, sha256
  `930e4622ad3a24158b91406c30c977fa6a26b34cb32d6ac3e57cfb23383a869e`, from
  `handy-computer/moonshine-streaming-tiny-gguf` at revision
  `f33fef628bc4d7ddb419384b1cf28ee83b662b06`.
- Audio: `test-audio/jfk.wav`, 11.0 s, 16 kHz mono, tiled ×18 = **198.00 s**.
- Chunk: 1000 ms; `--min-decode-interval=1000`.

```bash
dotnet run --project samples/StreamingBench -c Release -- \
  test-models/moonshine-streaming-tiny-Q8_0.gguf \
  test-audio/jfk.wav 1000 --repeat=18 --min-decode-interval=1000 --backend=cpu
```

## Results

| Metric | Value |
|---|---:|
| feeds / audio | 198 / 198.00 s |
| wall | 253.51 s |
| RTF (divided by all 198 s) | 1.280 |
| max feed (budget 1 000 ms) | 23 231 ms — **OVER** |
| first text | 270 ms |
| first commit | 750 ms |
| native abort | **none** |
| native limit warning | reached 4096-frame limit at 81.9 s; later audio ignored |

The bench exits with code 1 only because its verdict checks
`maxFeed > budget`, not because of a native fault. Upstream logged the clean
model boundary:

```
moonshine_streaming stream: input reached the model's 4096-frame limit
(81.9 s of audio); later audio is ignored and the transcript ends there.
```

The scheduler buffer reported by ggml grew from ~0.9 MB to **62.9 MB** by the
limit and then stopped; that is not a process RSS measurement. Output also hit
the 152-token generation budget and repeated blocks (expected on tiled audio),
and the native library dropped the repeats.

## What it means for a live pipeline

- **Perceived latency is good.** First text arrived at 270 ms and first commit
  at 750 ms. The incremental API delivers partial and committed text quickly.
- **The model has a hard audio ceiling.** `moonshine-streaming-tiny` reports
  `maxAudioMs = 81920` (4096 frames, 81.9 s). Audio after that is ignored and
  the transcript ends there. A live pipeline must reset or restart the stream
  before 82 s, or choose a model without that ceiling.
- **No CPU abort was observed.** The process completed the whole 198 s buffer
  cleanly, stopping at the model ceiling.
- **Long streams are still costly on a weak/loaded CPU.** The 198 s run showed
  global RTF 1.280 and a worst feed of 23 231 ms against a 1 000 ms budget. Do
  not assume a stream keeps up without measuring on your hardware. In this run
  `--min-decode-interval=1000` did not bring the worst feed under budget; no
  decode-interval or commit-policy knob has been shown to remove this cost.
- **Utterance rotation still matters.** The streaming API is per-utterance, and
  ending the utterance (finalize, reset, begin) keeps any single stream under
  the model ceiling. The cost is the model's audio context across the boundary:
  a word split at the boundary can be broken, and the transcript cost was not
  measured. This is what the desktop app's **Utterance (s)** field does (default
  30 s); the wrapper itself takes no position on it.
- **Memory was not re-measured as process RSS on 0.6.0.** The scheduler buffer
  reached 62.9 MB at the model limit in this run. The memory slope per family
  and the benefit of closing utterances on 0.6.0 remain unverified.

## Unverified

- Every other streaming family in `models.json` (Parakeet, Nemotron, Voxtral,
  Sortformer) is untested. Only Moonshine streaming tiny on CPU was measured.
- Only a 1000 ms chunk was recorded; the default sweep tries 200/500/1000.
- Real long-form audio was never tested — see the tiling caveat at the top.
- Whether the per-feed cost growth is context length or token count is not
  resolved.
- Process RSS and the transcript-accuracy cost of closing an utterance at a
  fixed interval were not measured on 0.6.0.
- The Vulkan/Metal backends, other machines and other CPUs were not measured
  against 0.6.0.

## Running it

```bash
dotnet run --project samples/StreamingBench -c Release -- \
  test-models/moonshine-streaming-tiny-Q8_0.gguf \
  test-audio/jfk.wav 1000 --repeat=18 --min-decode-interval=1000 --trace
```

`--help` lists the rest. The model must already be on disk; the bench takes a
path and does not fetch. To try real audio instead of a tiled clip, decode it
once with the CLI (`ffmpeg -i real.wav -ar 16000 -ac 1 real16k.wav`) — that is
the measurement that would settle the tiling caveat above, and it has not been
done.
