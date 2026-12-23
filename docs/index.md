---
layout: home
title: Home
nav_order: 1
---

# TranscribeCppSharp

<p align="center">
  <img src="{{ '/assets/images/icon-512.png' | relative_url }}" alt="TranscribeCppSharp" width="112">
</p>

A `transcribe` command-line tool, a desktop app, an OpenAI-compatible server and
.NET bindings for
[transcribe.cpp](https://github.com/handy-computer/transcribe.cpp) (speech-to-text): get a
transcript from a shell with no code, from a window, from an HTTP call, or load GGUF models
from C#.

This project is a **packaging and binding effort only** — the native library is
developed by the [transcribe.cpp authors](https://github.com/handy-computer/transcribe.cpp)
and is not my work. See [Attribution](governance.md#attribution).

## Transcribe from a shell

```bash
dotnet tool install -g TranscribeCppSharp.Cli
transcribe jfk.wav --model whisper-tiny
```

No project file, no C#, and no model to fetch by hand. The model is downloaded from
HuggingFace on first use (42.16 MB for that alias), verified by sha256 and cached, so later
runs are offline. It runs on the GPU when one initializes.

Two things that is not, so the claim stays honest. The tool is a .NET tool, so it needs
the **.NET 10 runtime** — just not a compiler, a project or any code. And the native
runtime is embedded in the package, so nothing native is downloaded or built at first
run. An NVIDIA GPU is the exception: CUDA needs a native build of your own, which is
[out of scope for this packaging layer](compute.md#using-cuda).

Every option, the export formats and what the tool does not do:
[Command-line tool](cli.md).

## Or use the desktop app

`TranscribeCppSharp.UI` is an Avalonia GUI over the same wrapper: seven tabs for
transcribing a file, streaming the microphone, a batch, the local history of finished
runs, the model catalogue, optional local voice enrollment/recognition and the compute settings. Each
[release](https://github.com/manuc66/TranscribeCppSharp/releases)
attaches a self-contained archive per platform (no NuGet package); you can also run it
from a clone:

```bash
dotnet run --project tools/FetchNative            # once: the native library the app loads
dotnet run --project src/TranscribeCppSharp.UI
```

![The Transcription tab: an audio path, a model, the language and the decoder settings, with Transcribe and Export below.]({{ '/assets/images/ui-transcription.png' | relative_url }})

<sub>The Transcription tab, with nothing picked and nothing run. The picture is
generated from the app itself, not drawn by hand; see
[Desktop app](ui.md#the-five-tabs) for the other four.</sub>

Because it is a front end over the wrapper rather than a second implementation, its limits
are the wrapper's: the [thread-safety rule](concurrency.md#thread-safety) and the
[streaming limits](streaming-bench.md) apply unchanged. What each tab does:
[Desktop app](ui.md).

## What the model pickers offer

The three tabs that run a model — Transcription, Streaming and Batch — list **only the
aliases already on disk**, so an entry means you can run it now rather than that picking it
will start a download. With a fresh cache the list is empty and the button is disabled.

Under every one of those pickers sits a count and a **Get more…** button:

```
1 of 84 on disk — the Models tab downloads more.    [Get more…]
```

The button is always there, not only when the list has run out: a picker with a single entry
does not tell you the other 71 exist. It switches to the Models tab with the active task as
a visible preset — the goal's role, the selected language for ASR tasks, speaker suitability
for *Speech to text + speakers*, the `streaming` capability for Streaming, and the batch
language for Batch. The preset is named in a banner at the top of the Models tab and has a
`Show all models` button that clears it along with the other filters; changing the role,
language or capability filter by hand also drops it. The list is re-read on every tab
change, because downloads happen in Models while the pickers are built once when the window
opens — otherwise the guidance would point at a download that never appears.

When a task can need a second model, the banner names that companion slot and offers it in
one click: speaker labels can pair a transcriber that reports timestamps with a dedicated
diarizer, and Skip silence adds a VAD model. The diarizer slot is offered only while the
selected first model does not attribute speakers itself — a model that diarizes on its own
needs no second selection.

Which models those 84 are, and what the Models tab does with them:
[Desktop app — Models](ui.md#models).

## Or serve it over HTTP

```bash
dotnet tool install -g TranscribeCppSharp.Server
transcribe-server --model whisper-tiny --allow-download
# or: docker build -t transcribecppsharp-server . && docker run --rm -p 8080:8080 \
#   -v transcribe-models:/data/cache -e TRANSCRIBE_SERVER_API_KEY=change-me \
#   transcribecppsharp-server --model whisper-tiny --allow-download
curl -s http://127.0.0.1:8080/v1/audio/transcriptions \
  -H "Authorization: Bearer change-me" \
  -F file=@talk.mp3 -F response_format=json
```

The routes are OpenAI's, so a client that already speaks them works unchanged. One
process serves one model, and requests are serialized because the native library allows
one run per model at a time. What is implemented, what is refused and why:
[OpenAI-compatible server](server.md).

## Or call it from C#

```bash
dotnet add package TranscribeCppSharp
dotnet add package TranscribeCppSharp.Native.linux-x64   # pick your platform
```

Or one package that works everywhere: `dotnet add package TranscribeCppSharp.Bundle`.

```csharp
using var model = Model.Load("model.gguf");
using var session = model.CreateSession();
var pcm = PcmExtensions.ReadWavToPcm("audio.wav");
var transcript = session.Run(pcm);
Console.WriteLine(transcript.FullText);
```

`Model.Load` picks the GPU when one initializes. The full platform list is under
[Installation](getting-started.md#installation); the longer, explicit and deterministic
form is on [Getting started](getting-started.md#load-a-model-and-transcribe).

A model can also serve roles other than speech-to-text — diarization, language
identification, voice activity detection. Which one it serves is `Model.Roles`, and
each has its own session type: see [Roles and sessions](roles.md).

## What it does not do

Status of each feature — stable, preview or prototype — and what CI actually covers:
[Maturity status](status.md).

Stated plainly, so nothing is implied. Each item has its own page with the detail.

- **The library is not thread-safe.** At most one run per model at a time, across *all*
  of that model's sessions; parallel workers each need their own `Model`. This is an
  upstream 0.x limitation, not one this wrapper imposes
  ([Concurrency](concurrency.md#thread-safety)).
- **ASR streaming cannot attribute speakers.** `transcribe_stream_params` has no `diarize`
  field in transcribe.cpp v0.6.0, so an ASR stream cannot request it. The separate DIARIZE
  role has its own push-audio stream in 0.6 ([Diarization](diarization.md#diarization-models-and-the-diarize-role)).
- **No CUDA runtime ships in the packages.** The bundled binaries are CPU + Vulkan on
  Windows/Linux and Metal on macOS; an NVIDIA GPU means supplying your own CUDA build
  ([Using CUDA](compute.md#using-cuda)).
- **The MIT license does not cover the models.** They come from different ecosystems,
  some non-commercial, and this project neither bundles nor curates them
  ([Model licenses](models.md#model-licenses)).
- **Speaker attribution is not verified in CI.** It is covered only when the ~668 MB
  MOSS asset is fetched with `WITH_DIARIZATION_MODEL=1`. Until then, a regression that
  emptied `SpeakerSegments` would go unnoticed
  ([diarization](diarization.md#what-is-verified-and-what-ci-does-not-run)).
- **There is no GPU in CI.** The tool is tested end to end on the CPU, but GPU selection
  itself is covered by policy tests, not by a real run
  ([what the CLI does not do](cli.md#what-the-cli-does-not-do)).

## Where to go next

| Page | What is in it |
|---|---|
| [Command-line tool](cli.md) | installing `transcribe`, a first run, the full `--help`, and what the tool does not do |
| [Desktop app](ui.md) | the Avalonia GUI: the seven tabs, running it from source, and what it does not do |
| [OpenAI-compatible server](server.md) | the HTTP routes, the serialization, what it refuses, and what it is not |
| [Getting started](getting-started.md) | installing, the native packages, load-and-transcribe, batch, streaming, sample code |
| [Compute](compute.md) | GPU by default, `--list-devices`, backend and device selection, CUDA |
| [Models](models.md) | aliases vs. HuggingFace specs, `--list-models`, caching, capabilities, model licences |
| [Exporting](exporting.md) | `--out`, and the `plain`, WebVTT, HTML, JSON, SRT and ASS formats |
| [Long audio and diarization](diarization.md) | windowing, the four diarization entry points, and what is not verified |
| [Audio input](audio-input.md) | which formats are tested, ffmpeg, and the measured memory behaviour |
| [Real-time streaming](streaming.md) | `StreamSession`, partial results, its two limits |
| [Streaming benchmarks](streaming-bench.md) | measured 0.6.0 latency, the 81.9 s model ceiling and long-stream cost |
| [Concurrency](concurrency.md) | blocking calls, thread safety per type, dispose discipline |
| [Architecture](architecture.md) | the layers, native library resolution, versioning vs. upstream |
| [Error handling](error-handling.md) | `TranscribeException`, `StatusCode`, the failures you will actually meet |
| [Development](development.md) | building, testing, the checks that keep these docs honest, building from source |
| [Governance](governance.md) | security, licence, attribution |

[All projects](https://manuc66.github.io/) ·
[Source on GitHub](https://github.com/manuc66/TranscribeCppSharp) ·
[NuGet](https://www.nuget.org/packages/TranscribeCppSharp) ·
[CHANGELOG](https://github.com/manuc66/TranscribeCppSharp/blob/main/CHANGELOG.md) ·
MIT
