---
title: Maturity status
nav_order: 13.4
---

# Maturity status

Not every feature in this repository has the same level of evidence. This page
states that level plainly, so the changelog and the UI do not claim more than
the tests and release history support.

| Level | What it means |
|---|---|
| **Stable** | Documented behaviour, regression tests, and at least one real integration path exercised routinely in CI. Breaking changes follow the release/versioning policy. |
| **Preview** | Implemented and tested, but either new in the current release cycle, dependent on an external tool/OS detail, or only partially covered by real integration tests. Behaviour may change. |
| **Prototype** | Exploratory code with no accuracy or production-support claim. It may be useful, but it is not a reason to rely on the package for identity or measurement decisions. |

## Current matrix

| Area | Level | Evidence | Not covered / promotion criteria |
|---|---|---|---|
| Wrapper bindings, CLI, model store, exports | **Stable** | Multi-OS CI, property tests, integration runs with real CPU models, package/smoke checks | GPU/CUDA paths are not run in CI. |
| Server HTTP routes and concurrency | **Stable** | Endpoint, auth, queueing, cancellation and window-retry tests; real CPU transcription through the CLI/server integration path | One model per process by upstream design; no streaming route. |
| Server Docker/NativeAOT image | **Preview** | Image builds and starts in CI; a smoke request transcribes the tiny test WAV with a real model | Minimal FFmpeg decoders, GPU/Vulkan device use inside a container, long-running container stress. |
| Model catalogue and downloads | **Stable** | 84 curated public GGUF entries, checksum verification, download/failure tests | Upstream models appear/disappear; `phonon-2` is absent upstream (HTTP 401). |
| Transcript-history encryption (desktop) | **Preview** | Crypto, tamper, wrong/missing-key, migration and fail-closed tests; real-vault CI on Linux, Windows and macOS; skipped files reported in the History status | Key-loss recovery is not implemented (missing key leaves entries unreadable); real desktop keyrings other than GNOME Keyring (KWallet) are not run in CI. |
| Voiceprint / local speaker identity | **Prototype** | Matcher, store, snippet, quality and UI tests; opt-in ONNX model tests | Not verified identity; evaluation/calibration is not a production accuracy claim. |
| Meeting analytics and eval intervals | **Prototype** | Analytics and deterministic bootstrap-interval tests; eval harness | Per-recording analytics prototype; no independent production validation dataset. |
| Segment review, speaker-turn merge, playback highlight | **Preview** | View-model and headless layout/click tests; fake-player lifecycle tests | Playback shells out to `ffplay`; highlight follows process lifetime, not an audio clock. Needs a real playback-engine contract and cross-OS integration. |
| Waveform, seek and playback position | **Preview** | Peak-builder/parser/control tests, view-model tests with fake providers/players, bounded in-memory waveform cache, POSIX fake-`ffplay` pump test | Position comes from `ffplay -stats` text output; seek restarts the process; no pause control; Windows/macOS were not measured; waveform is still a full decode on a cache miss. |
| Contextual model filters and task banners | **Preview** | View-model and headless UI tests | New in this cycle; needs a release's worth of real use before being treated as stable. |
| Pooled/span audio and batch paths | **Stable** | Functional tests plus allocation checks on the span path | No continuous benchmark regression gate; "zero-GC" claims are limited to the paths named in the changelog. |

## Rules for changing a level

Promotion to **Stable** requires:

1. a documented public contract, including failure behaviour and limits;
2. tests for success, failure and cancellation paths;
3. one real integration test on a supported OS in routine CI, not only fakes;
4. explicit notes for anything that remains untested (OS, hardware or model);
5. at least one shipped release using the feature without a breaking correction.

Demotion is allowed at any time when a hidden assumption is found (for example,
an external tool changing its output format). The changelog must not use
"verified", "production" or "supported" language for a prototype or an
unverified path.
