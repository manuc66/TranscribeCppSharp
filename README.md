<p align="center">
  <img src="https://raw.githubusercontent.com/manuc66/TranscribeCppSharp/main/docs/assets/images/icon-512.png" alt="TranscribeCppSharp" width="112">
</p>

# TranscribeCppSharp

[![CI](https://github.com/manuc66/TranscribeCppSharp/actions/workflows/ci.yml/badge.svg)](https://github.com/manuc66/TranscribeCppSharp/actions/workflows/ci.yml)
[![CodeQL](https://github.com/manuc66/TranscribeCppSharp/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/manuc66/TranscribeCppSharp/actions/workflows/github-code-scanning/codeql)
[![Code Coverage](https://codecov.io/gh/manuc66/TranscribeCppSharp/branch/main/graph/badge.svg)](https://codecov.io/gh/manuc66/TranscribeCppSharp)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=manuc66_TranscribeCppSharp&metric=alert_status)](https://sonarcloud.io/dashboard?id=manuc66_TranscribeCppSharp)
[![CodeFactor](https://www.codefactor.io/repository/github/manuc66/transcribecppsharp/badge)](https://www.codefactor.io/repository/github/manuc66/transcribecppsharp)
[![FOSSA Status](https://app.fossa.com/api/projects/git%2Bgithub.com%2Fmanuc66%2FTranscribeCppSharp.svg?type=shield)](https://app.fossa.com/projects/git%2Bgithub.com%2Fmanuc66%2FTranscribeCppSharp?ref=badge_shield)
[![NuGet Version](https://img.shields.io/nuget/v/TranscribeCppSharp.svg)](https://www.nuget.org/packages/TranscribeCppSharp)
[![NuGet Downloads](https://img.shields.io/nuget/dt/TranscribeCppSharp.svg)](https://www.nuget.org/packages/TranscribeCppSharp)
[![Docs](https://img.shields.io/badge/docs-manuc66.github.io/TranscribeCppSharp-blue)](https://manuc66.github.io/TranscribeCppSharp/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

.NET bindings for [transcribe.cpp](https://github.com/handy-computer/transcribe.cpp): load GGUF speech-to-text models and transcribe audio (16 kHz mono float PCM) from C#.

Four ways to use it:

- **A command-line tool** — `dotnet tool install -g TranscribeCppSharp.Cli` gives you `transcribe`, which downloads a curated model on first use and prints or exports the transcript. See [Command-line tool](docs/cli.md).
- **A .NET library** — the `TranscribeCppSharp` wrapper (plus the native runtime package for your platform) for C# code. See [Getting started](docs/getting-started.md).
- **A desktop app** — `TranscribeCppSharp.UI`, an Avalonia GUI over the same wrapper. Each [release](https://github.com/manuc66/TranscribeCppSharp/releases) attaches a self-contained archive per platform (not a NuGet package); you can also run it from a clone. See [Desktop app](#desktop-app).
- **An OpenAI-compatible server** — `TranscribeCppSharp.Server` serves **one** loaded model over HTTP (`/v1/audio/transcriptions`, `/v1/audio/translations`) with the routes OpenAI's audio API uses. Install it as a .NET tool (`dotnet tool install -g TranscribeCppSharp.Server`) or build the included Docker image. See [OpenAI-compatible server](docs/server.md).

📖 **[Full documentation →](https://manuc66.github.io/TranscribeCppSharp/)** — the guide, the reference, and the measured limits with the method behind each one. Published from [`docs/`](docs/); this README is the short version and the details are delegated to those pages.

## Installation

The wrapper is platform-agnostic and ships no native binaries. A minimal install is the wrapper plus the native runtime package for your platform:

```bash
dotnet add package TranscribeCppSharp
dotnet add package TranscribeCppSharp.Native.linux-x64   # pick your platform
```

If you would rather not pick a platform (or want one package that works everywhere), install the bundle meta-package instead — it pulls the wrapper and every native runtime:

```bash
dotnet add package TranscribeCppSharp.Bundle
```

Native runtime packages: `TranscribeCppSharp.Native.linux-x64`,
`.linux-arm64`, `.win-x64`, `.osx-arm64`, `.osx-x64`.

The wrapper and `TranscribeCppSharp.Interop` ship `lib/net8.0`, `lib/net9.0` and
`lib/net10.0` assemblies, and `TranscribeCppSharp.Bundle` mirrors that list as one
dependency group per target. The lower two exist so a project still on those
runtimes can reference the package at all; they are compatibility assets, not a
support promise — .NET 9 has been out of support since May 2026, .NET 8 reaches
end of support in November 2026, and .NET 10 is the current LTS. CI runs the
smoke test on all three, so the net8.0/net9.0 assemblies are at least known to
load the native library and transcribe; the test suite itself runs on net10.0.

*Note: For Linux Alpine (musl) or other platforms, see
[Building from source](docs/development.md#building-from-source). Like
[Using CUDA](docs/compute.md#using-cuda), a custom native build is picked up
automatically when placed in the app output directory.*

The wrapper resolves `libtranscribe` automatically in plain `dotnet run` scenarios (no
`<RuntimeIdentifier>` needed), and accepts only the `transcribe.cpp` version the bindings
were generated for. If no compatible native library is found (e.g. you forgot the runtime
package, or only an older version is left in the NuGet cache), the wrapper throws a
`DllNotFoundException` that lists the exact package and version to add, the paths it
searched, and any candidate it rejected for its version. It does not silently load a
stale library or produce a misleading error. See
[Installation](docs/getting-started.md#installation) and
[Native library loading](docs/architecture.md#native-library-loading).

## Quick Start

The four snippets below are checked by a test: each is compared byte-for-byte against a
marked region in `HighLevelApiTests.cs` and `samples/SmokeTest/Program.cs`, so they
cannot drift from the API without failing the build
([`ReadmeExamplesTest`](docs/development.md#tests-that-keep-the-documentation-honest)).

### Basic Transcription

`Model.Load` initializes the compute backends automatically on first use, but you can (and for custom setups, should) do it explicitly with `Backends.InitDefault()`:

<!-- @readme basic-transcription -->
```csharp
Backends.InitDefault(); // optional: automatic in Model.Load, but explicit is clearer
var modelPath = TestConfig.ModelPath; // your GGUF model file, e.g. "test-models/ggml-tiny.bin"
var audioPath = TestConfig.AudioPath; // your WAV audio file, e.g. "test-audio/jfk.wav"
using var model = Model.Load(modelPath, p => p.WithBackend(BackendRequest.BackendCpu));
using var session = model.CreateSession();
var pcm = PcmExtensions.ReadWavToPcm(audioPath);
var transcript = session.Run(pcm);
```
<!-- @end basic-transcription -->

Omit the `WithBackend` call to get the default `AUTO` policy, which runs on the GPU
whenever one initializes — see [Compute](docs/compute.md).

### Batch Processing

<!-- @readme batch-transcription -->
```csharp
Backends.InitDefault(); // optional: automatic in Model.Load, but explicit is clearer
var modelPath = TestConfig.ModelPath; // your GGUF model file, e.g. "test-models/ggml-tiny.bin"
var audioPath = TestConfig.AudioPath; // your WAV audio file, e.g. "test-audio/jfk.wav"
using var model = Model.Load(modelPath, p => p.WithBackend(BackendRequest.BackendCpu));
using var session = model.CreateSession();
var pcm1 = PcmExtensions.ReadWavToPcm(audioPath);
var pcm2 = PcmExtensions.ReadWavToPcm(audioPath);
var results = Batch.Run(session, new[] { pcm1, pcm2 });
```
<!-- @end batch-transcription -->

### Real-Time Streaming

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

### Model Capabilities

A model is asked what it can do, not assumed. `model.Supports(Feature.FeatureDiarization)`
is the one worth calling before a run:

<!-- @readme model-capabilities -->
```csharp
Backends.InitDefault(); // optional: automatic in Model.Load, but explicit is clearer
var modelPath = TestConfig.ModelPath; // your GGUF model file, e.g. "test-models/ggml-tiny.bin"
using var model = Model.Load(modelPath, p => p.WithBackend(BackendRequest.BackendCpu));
var supportsPnc = model.Supports(Feature.FeaturePnc);
var caps = model.GetCapabilities();
```
<!-- @end model-capabilities -->

Speaker attribution, long audio and windowing: [Long audio and diarization](docs/diarization.md).

## Desktop app

`TranscribeCppSharp.UI` is an [Avalonia](https://avaloniaui.net/) app on .NET 10 that drives
the same wrapper and the same native library — it adds no transcription logic of its own, and
its limits are the library's. It is built in CI on Linux, macOS and Windows.

Each [release](https://github.com/manuc66/TranscribeCppSharp/releases) attaches a
self-contained archive per platform — `TranscribeCppSharp.UI-<version>-<rid>.zip` for
`win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64` and `osx-x64`. Unzip it and run the
executable: it carries the .NET runtime and the matching native transcribe.cpp build, so no
SDK is needed. Each archive also carries the project `LICENSE` and the upstream component
licences under `licenses/`. The caveats, stated plainly:

- The archives are **not code-signed**, so Windows SmartScreen and macOS Gatekeeper will warn
  or refuse on first launch. There is no installer and no notarization.
- **macOS ships a bare executable, not a `.app` bundle** (no `Info.plist`), so it has no Dock
  name or Finder integration, and Gatekeeper treats it like any unsigned download — clear the
  quarantine if it refuses to run: `xattr -dr com.apple.quarantine TranscribeCppSharp.UI`.
- They carry **no `ffmpeg`**, which the app still needs in a trusted `PATH` location (or at
  an absolute path named by `TRANSCRIBE_FFMPEG`) for any non-WAV input and for the microphone
  ([Audio input](docs/audio-input.md)).

To build from source instead, fetch the native libraries once and then start it:

```bash
dotnet run --project tools/FetchNative            # once: the native library the app loads
dotnet run --project src/TranscribeCppSharp.UI
```

Six tabs, one per job:

| Tab | What it does |
|---|---|
| **Transcription** | Pick a file, a model and the decoder settings (language, threads, KV type, context size, window length, and the knobs that only some model families have). The result comes back as text, as segments, as words, or as speaker-attributed segments, and exports to `.txt`, `.vtt`, `.html`, `.md`, `.json`, `.srt` or `.ass`. |
| **Streaming** | Transcribe the microphone live into one full-width transcript: final text upright, the tentative part in italics. A pause in speech (duration set by **Block pause**, 1 s by default; 0 disables; found by the Silero VAD model, with an adaptive level fallback if it cannot load) starts a new block (shown as a blank line); `Copy block…` copies one block, `Copy` copies it all. The status line and a microphone level meter show capture is alive; the commit policy, block pause and the family-specific knobs sit in a collapsible Options group whose header summarises what is in effect. |
| **Batch** | Queue several files and run them one after another against one loaded model, then export the results as `.txt` or `.json`. |
| **History** | The transcriptions finished on this machine, saved locally, newest first, with open and delete. Opening one loads it into the Transcription tab without transcribing again. |
| **Models** | The 84 curated aliases, filterable by alias, family, size, licence, language, or what is already on disk, with per-row download, measure and delete. It can also time a model on audio you choose, on your machine, for this session only. |
| **Settings** | Backend and device selection, the cache directory, the native library's version, and the compute devices this build can see. |

Three things worth knowing before you rely on it:

- **It shares the model cache with the `transcribe` CLI.** A model downloaded in one is
  there for the other, and the Models tab can delete what the CLI fetched. The three tabs
  that run a model list **only what is on disk**, so a model fetched by the CLI appears in
  them without you having to fetch it again; under each picker a count and a `Get more…`
  button say how to get the rest; the button opens the Models tab already narrowed to the
  active task (role, language and required capabilities), with a banner that says so and a
  `Show all models` escape.
- **It asks the model what it can do, instead of guessing from the name.** Loading is the
  only way the native library answers — the manifest declares no capabilities — so a model
  that is not on disk keeps every option visible and the app says so underneath the picker.
  Options are hidden only once a loaded model has said it lacks the feature.
- **It quotes upstream's accuracy figures instead of inventing its own.** The `WER` column
  and the model detail pane carry transcribe.cpp's own headline error rate, with the metric,
  dataset, split and language in the tooltip — useful for narrowing the field, but not one
  sortable ranking, because the figures mix WER, CER and DER across datasets. The app links
  transcribe.cpp's per-model tables and each model's Hugging Face card, where the full WER
  and language matrices live. `Measure` times a model on your audio and reports speed only, and
  [Streaming benchmarks](docs/streaming-bench.md) is the one benchmark this project runs
  (Moonshine streaming).

The tab that carries the library's limits is Streaming: the app calls the same
`StreamSession` the CLI and the library do, so the model audio ceiling and
measured CPU latency documented in
[Streaming benchmarks](docs/streaming-bench.md) apply here too and are not GUI bugs.

Per-tab detail, and what the app does not do: [Desktop app](docs/ui.md).

## What it does not do

Stated plainly, so nothing is implied — and per-feature maturity (stable, preview
or prototype) is tracked in [Maturity status](docs/status.md). Each item has its
own page with the detail.

- **Speech-to-text scope, not a general audio toolkit.** This project wraps
  transcribe.cpp for speech-to-text (GGUF models). It does not include
  text-to-speech, keyword/wake-word spotting, speech enhancement or source
  separation, and it has no mobile or WebAssembly target. Features such as
  diarization or punctuation are available only when the loaded model and the
  upstream library expose them ([Model Capabilities](#model-capabilities),
  [Diarization](docs/diarization.md)).
- **The library is not thread-safe.** At most one run per model at a time, across *all* of
  that model's sessions; parallel workers each need their own `Model`. This is an upstream
  0.x limitation, not one this wrapper imposes
  ([Concurrency](docs/concurrency.md#thread-safety)).
- **A stream is bounded by the model and not free on weak CPUs.** On the pinned
  transcribe.cpp 0.6.0, Moonshine streaming tiny stops at its 81.9 s frame
  ceiling and ignores later audio (cleanly, no crash observed); a 198 s tiled run
  on 8 logical CPUs measured RTF 1.28 and a 23 s worst feed. The desktop app's
  **Utterance (s)** setting closes a stream into bounded utterances; the
  measured numbers and unverified other families are in
  [Streaming benchmarks](docs/streaming-bench.md).
- **ASR streaming cannot attribute speakers.** `transcribe_stream_params` has no `diarize`
  field in transcribe.cpp v0.6.0, so an ASR stream cannot request it; the separate DIARIZE
  role has its own push-audio stream (`DiarizeSession.BeginStream`/`Feed`/`Flush`), which
  this wrapper exposes ([Diarization](docs/diarization.md#streaming-diarization)).
- **No CUDA runtime ships in the packages.** The bundled binaries are CPU + Vulkan on
  Windows/Linux and Metal on macOS; an NVIDIA GPU means supplying your own CUDA build
  ([Using CUDA](docs/compute.md#using-cuda)).
- **The MIT license does not cover the models.** They come from different ecosystems,
  some non-commercial, and this project neither bundles nor curates them
  ([Model licenses](docs/models.md#model-licenses)).
- **Speaker attribution is not verified in CI.** It is covered only when the ~668 MB MOSS
  asset is fetched with `WITH_DIARIZATION_MODEL=1`. Until then, a regression that emptied
  `SpeakerSegments` would go unnoticed
  ([diarization](docs/diarization.md#what-is-verified-and-what-ci-does-not-run)).
- **There is no GPU in CI.** The tool is tested end to end on the CPU, but GPU selection
  itself is covered by policy tests, not by a real run
  ([what the CLI does not do](docs/cli.md#what-the-cli-does-not-do)).
- **The desktop app is unsigned and has no installer.** Each release attaches a self-contained
  archive per platform, but nothing is code-signed — Windows SmartScreen and macOS Gatekeeper
  will warn on first launch — and there is no installer and no NuGet package for it. Its
  headless tests run in CI on all three platforms, but a real launch on each OS is not covered
  ([Desktop app](#desktop-app)).
- **The server serves one model and one request at a time.** transcribe.cpp allows one run per
  model at a time, so the OpenAI-compatible server queues requests behind a semaphore; a long
  file blocks the queue. It has no streaming route, and an out-of-memory window is retried by
  restarting the file at half the size (down to 5 s), which is slower but keeps the request
  alive ([OpenAI-compatible server](docs/server.md)). CI builds its container image and
  publishes it to GHCR on `v*` tags.

The formats the decoder is *verified* to read are listed, with the tests that cover them,
on [Audio input](docs/audio-input.md).

## Attribution

This project is **a packaging and binding effort only** — the underlying library is not my work:

- The native library (`transcribe.cpp`) is developed and owned by the [transcribe.cpp authors](https://github.com/handy-computer/transcribe.cpp) (MIT License).
- The bundled native components (ggml, etc.) are owned by their respective authors; their MIT license texts are distributed alongside the binaries in the `TranscribeCppSharp.Native.*` packages.
- I did **not** author the native library and claim no credit for it. This repository only adds:
  - A C# interop layer (auto-generated P/Invoke bindings via `LibraryImport`).
  - A high-level C# wrapper (`IDisposable` resources, typed exceptions).
  - A command-line tool (`transcribe`) and the model manifest it resolves against.
  - Pre-built native binaries packaged for .NET consumption.

The transcribe.cpp project is an independent upstream project; bug reports about the native library itself should go to its [repository](https://github.com/handy-computer/transcribe.cpp).

## Development

```bash
# Download native libraries for your current platform
dotnet run --project tools/FetchNative

# Run unit and integration tests
./scripts/run-integration-tests.sh

# Run the desktop app (also needs FetchNative; see Desktop app)
dotnet run --project src/TranscribeCppSharp.UI
```

Prerequisites, the opt-in diarization run, the checks that keep this documentation
honest, and building from source: [Development](docs/development.md). The
property, mutation and fuzzing layers are described in [Testing](docs/testing.md).

## Governance

**Security**: report a vulnerability through the
[GitHub Security Advisory](https://github.com/manuc66/TranscribeCppSharp/security/advisories) feature.

**License**: this project is licensed under the **MIT License** (matching `transcribe.cpp`).
The models you load are *not* covered by it — see
[Model licenses](docs/models.md#model-licenses).

**Versioning**: the wrapper and the native runtime are versioned separately on purpose;
`TranscribeCppSharp 0.6.0` binds `transcribe.cpp` v0.6.0 (the Interop assembly follows
the wrapper, the `Native.*` packages follow upstream). See
[Versioning & compatibility](docs/architecture.md#versioning--compatibility) and
[CHANGELOG.md](CHANGELOG.md).
