# Changelog

All notable changes to this project are documented in this file.

The versioning scheme is described in the [README](README.md#versioning--compatibility):
the wrapper (`TranscribeCppSharp`), `TranscribeCppSharp.Interop`, the bundle and the
CLI follow the wrapper's SemVer, while the `TranscribeCppSharp.Native.*` runtime
packages track the upstream
[transcribe.cpp](https://github.com/handy-computer/transcribe.cpp) version they bind to.

## [Unreleased]

> Maturity is tracked per feature in [docs/status.md](docs/status.md). Entries
> below include preview and prototype work; check that page before treating a
> feature as production-supported.

### CLI: role report JSON uses JsonSubTypes.Text.Json

- The non-ASR role reports (`--format json` for diarize, langid and vad) are now
  modelled as a discriminated union on their `role` field, with concrete report
  records declared as `[KnownSubType]`s of an abstract `RoleReport` through
  `JsonSubTypes.Text.Json` 1.0.0. The compiled converter comes from
  `JsonSubTypes.Text.Json.Aot` 1.0.1 (source generator, no reflection in the
  discriminator routing), and the report records also get source-generated STJ
  metadata (`RoleReportJsonContext`), so the whole report JSON path is
  trim/AOT-safe. The report records stay `internal`; 1.0.1 is the generator
  release that matches generated converter accessibility to an internal base
  type. The JSON fields, names and values are unchanged; the CLI tool package
  now carries both dependencies.
- Added unit tests that write each report, check its JSON fields, deserialize it
  back as the concrete report type through the discriminator, and verify an
  unknown `role` is rejected.

### CI: Linux OS vault round-trip

- The opt-in `OsVaultSecretStoreRoundTripsWhenOptedIn` test now runs on Linux
  in CI under `dbus-run-session` with a headless GNOME Keyring created by
  `scripts/run-linux-vault-test.sh`, alongside the existing Windows DPAPI and
  macOS Keychain runs.
- UI tests now isolate transcript history and its vault inside
  `UiSettingsScope`, so a CI runner without a keyring cannot turn a successful
  transcription status into a history-save failure.

### History: unreadable files are reported and failed Open keeps its message

- `TranscriptionHistory.ListDetailed()` returns readable entries plus the count
  of files that could not be parsed or decrypted; the History tab shows that
  count in its status line instead of presenting a missing vault key or damaged
  file as an empty history.
- Opening an entry whose file vanished or became unreadable now keeps the
  "could not be read" status after the list refresh instead of overwriting it.

### Review workspace: waveform cache, status matrix and server image smoke

- The waveform provider keeps a bounded four-entry in-memory cache keyed by
  audio path, length and last-write time, so restoring a history entry or
  rebuilding the review list for the same file no longer decodes it again; a
  replaced file misses the cache. Covered by cache-hit, invalidation and LRU
  eviction tests.
- Added [docs/status.md](docs/status.md): per-feature stable/preview/prototype
  status, the evidence behind it, what CI does not cover, and the promotion
  rules. The changelog, README and UI docs point to it so prototype and preview
  work is not presented as production-supported.
- CI now starts the NativeAOT Docker image and transcribes `test-audio/jfk.wav`
  with the tiny model through `POST /v1/audio/transcriptions`, checking the
  returned text instead of only `--help`.

### Desktop: contextual model filters and multi-model task banners

- Every **Get more…** button now opens the Models tab with the active task
  applied as a visible preset: Transcription sends the goal's role, chosen
  language and speaker suitability (timestamps or native diarization);
  Streaming sends the ASR role plus the `streaming` capability; Batch sends the
  ASR role plus its language. A banner names the task and offers **Show all
  models**; editing the role, language or capability filter clears the preset.
- Multi-model tasks name their companion slot in the banner: a dedicated
  diarizer for speaker labels is offered only while the first selected model
  does not diarize itself, and a VAD model is offered when Skip silence is on.
  Each companion button switches the Models tab to that role in one click.

### Desktop voiceprints encrypted at rest with the OS vault

- `EncryptedJsonVoiceprintStore` and `EncryptedJsonUnknownSpeakerStore` encrypt
  both local stores (`voiceprints.json` and `unknown-speakers.json`) with
  AES-256-GCM (`TCSVP001`, random nonce, tag, purpose-bound AAD) and atomic
  owner-only writes; no plaintext temporary file is written.
- `OsVaultSecretStore` keeps the random 32-byte data key in the OS credential
  vault: Windows DPAPI, macOS login Keychain (`/usr/bin/security`), Linux Secret
  Service via `libsecret-1.so.0` (GNOME Keyring / KWallet). The key is cached
  only for the process lifetime. If the vault is unavailable, voiceprint
  operations fail closed with `VoiceprintVaultException`.
- Existing plaintext stores are migrated on first load; corrupt/tampered files
  fail authentication and wrong or missing vault keys fail instead of returning
  empty data. Removing the last entry deletes its file; **Delete all voices**
  deletes both encrypted files and the vault key (crypto-erase) without needing
  the key, so lost keys do not trap the user's local data.
- The desktop UI (`VoiceprintService`) is wired to the encrypted stores. Tests
  cover encryption at rest, legacy migration, tamper/wrong-key/missing-key
  failures, fail-closed writes, concurrent writers, removal, crypto-erase and
  the opt-in real OS-vault round-trip.

### Meeting eval confidence intervals

- `MeetingAnalyticsEval` summaries now carry `uncertainty`: 95 % cluster-bootstrap
  percentile intervals over whole meetings (`MeetingEvalIntervals`, 5000 replicates,
  fixed seed) for FAR, FRR, unknown rejection, accuracy and DER, plus independent Wilson
  bounds for the count-based rates. The independent bounds stay non-zero when no error
  was observed, while the clustered bootstrap correctly keeps same-meeting speakers
  dependent. Intervals are undefined when fewer than two meetings contribute trials.
- `summary.json`, `summary.csv` and the console output include the interval bounds and
  bootstrap provenance; `MeetingEvalUncertaintyTests` covers determinism, zero-error
  behaviour, clustering, empty/single-meeting corpora and confidence-level monotonicity.

### Server packaging

- **The server is now a RID-specific .NET tool**, built and published with the
  other packages: `dotnet tool install -g TranscribeCppSharp.Server` gives
  `transcribe-server`, with the matching native runtime embedded per platform
  and an `any` fallback with no native (requires the .NET 10 SDK or ASP.NET Core
  runtime).
- **A lightweight NativeAOT Linux x64 Dockerfile** builds the server from a
  clean checkout (fetching and checksum-verifying the pinned native libraries)
  and publishes it with NativeAOT onto the Ubuntu chiseled runtime-deps image
  (no .NET/ASP.NET shared runtime ships), unprivileged on port 8080, with
  downloaded models persisted on `/data/cache`. Instead of Ubuntu's full
  `ffmpeg` package (~415 MB of LLVM/Mesa and video codecs), the image builds a
  pinned, checksum-verified audio-only `ffmpeg` (3.5 MB, common
  audio demuxers/decoders and `pcm_f32le` output) and copies only
  `libvulkan1`. The image is **99.5 MB uncompressed (~38 MB compressed)**,
  down from ~714 MB. `.dockerignore` keeps the build context to source only,
  and CI builds the image and checks that it starts.
- **NativeAOT-compatible wrapper and server.** The JSON source generation for
  the embedded model manifest and the server's wire records, plus the
  trimming annotations on the generic native marshalling helpers
  (`ExtBuilder`/`ExtBuffer`, `Session.ReadItems`, `AbiValidation.ValidateSize`),
  make `dotnet publish -p:PublishAot=true` clean while keeping the normal
  framework-dependent .NET tool and net8.0/net9.0/net10.0 library builds
  unchanged. Verified end to end: the AOT server answers `/health`,
  `/v1/models`, transcripts WAV and reports structured JSON errors; startup is
  faster and the .NET runtime layer drops from ~104 MiB to the ~14 MiB chiseled
  runtime-deps base + a 14 MB native binary.
- RID-specific server publishing now embeds the native runtime as content, which
  also makes `dotnet publish -r <rid>` produce a runnable server directory.

### Zero-GC buffers in the audio and batch paths

Applied the pooling and span-oriented techniques from TinyFFR's "OnlySpans"
write-up to the wrapper's own hot paths:

- **`PcmSource.ReadWindow(long, Span<float>)`.** A new span-destination
  overload reads directly into a caller-provided buffer and returns the sample
  count. `WavPcmSource` converts in 64 KiB chunks straight into that span
  instead of renting a byte buffer the size of the whole window, and
  `FfmpegPcmSource` reads the raw f32 file straight into it. The existing
  `float[]` overload remains and delegates to it.
- **One reusable window buffer in long-audio loops.** The CLI, desktop app,
  server and `VadWindowing` now allocate one window-sized buffer per run or
  attempt and reuse it for every window, instead of producing a fresh
  19 MB `float[]` per 300 s window on the large object heap. A new test pins
  the span path as allocation-free after pool warm-up.
- **Pooled batch marshalling.** `Batch.Run` rents its pointer/count/handle
  arrays from `ArrayPool<T>` and pins them for the native call instead of
  allocating three arrays plus two `AllocHGlobal` blocks per call.
  `TurnSession.FeedBatch` now pins the input `float[]` buffers in place for the
  synchronous native call instead of copying every buffer into unmanaged
  memory on each feed, and validates distinct sessions without a per-call
  `HashSet`.
- **Shared 16-bit PCM conversion.** `PcmExtensions` and `WavPcmSource` use one
  helper backed by `MemoryMarshal.Cast<byte, short>` on little-endian hosts,
  removing per-sample span slicing and keeping the downmix arithmetic in one
  place.

## [0.6.0] - wrapper release

### Upstream pin: transcribe.cpp v0.6.0

The pin moves from v0.5.2 to v0.6.0 (commit `fcdf11ce`). The ABI changes: a new
`transcribe_diarize_result` struct (ABI id 33), `transcribe_diarize_info` gains
`supports_streaming`, `transcribe_model_load_params` gains `metadata_only` in former
padding, `transcribe_run_params` gains a trailing `transcript_style`, and a new
`transcribe_nemotron3_diar_diarize_ext` extension header is added. The C, Rust and
generated .NET bindings are regenerated (171 functions, 49 structs, 20 enums), the five
native archives are re-fetched and re-pinned, and the upstream catalog is re-pinned to
v0.6.0 (85 models, adding the two Cohere Transcribe 2 models, GigaAM-v4, GigaAM
Multilingual-v2, Nemotron-3-Diarization, and nemotron-labs-unified-asr-0.6b).

Visible through the wrapper:

- **Streaming diarization.** `DiarizeSession.BeginStream`, `Feed`, `Flush`, `Reset` and
  `ReadResult` wrap the new push-audio stream (`DiarizeResult` carries `ProcessedMs`,
  `SegmentCount` and the segments); `DiarizeSession.DiarizeInfo.SupportsStreaming` reports
  whether a model supports it. Sortformer and Nemotron-3-Diarization serve it in the
  pinned catalog, and `Flush` equals `Run` on the same audio.
- **Metadata-only model loads.** `ModelLoadParamsBuilder.WithMetadataOnly` reads only the
  GGUF header for introspection (roles, capabilities, info queries) with no weights or
  backend; session creation is refused with `ErrInvalidArg`.
- **Transcript style.** `RunParamsBuilder.WithTranscriptStyle(TranscriptStyle)` selects
  DEFAULT / VERBATIM / CLEAN; `Feature.FeatureTranscriptStyle` probes support.
- **Nemotron-3-Diarization extension.** `Nemotron3DiarDiarizeExtBuilder` and
  `DiarizeParamsBuilder.WithNemotron3DiarExt` select the streaming preset.
- **Upstream fixes carried:** GigaAM-v4/Multilingual-v2, Parakeet quantized 2-D pointwise
  convs, Cohere Transcribe 2, Parakeet buffered-stream tuple validation, language alias and
  implicit-detection fixes, and CUDA batch flash-mask clamping.
- **Model manifest completed.** `models.json` gains the 8 missing aliases from the 0.5.2
  and 0.6.0 catalogs (`smart-turn-v3.2`, `sava`, `Nemotron-3-Diarization`,
  `cohere-transcribe-2.0`, `cohere-transcribe-2.0-nano`, `gigaam-v4-e2e-rnnt`,
  `gigaam-multilingual-v2-e2e-rnnt`, `nemotron-labs-unified-asr-0.6b`), bringing it to
  84 curated models; `phonon-2` stays out because its HuggingFace repository returns 401.
  The UI labels and filters the new `turn` role.
- **Client-surface polish.** `Model.Load` no longer initializes backends for a
  `metadata_only` load, and `Model.IsMetadataOnly` exposes the load mode;
  `ModelLoadParamsBuilder.WithNoMmap` covers the existing upstream `no_mmap` field;
  `ExtensionKind` gives typed FourCC values for `Model.AcceptsExtKind`, while the raw
  `IntPtr` device/extension helpers are hidden from IntelliSense and guarded by a
  public-surface reflection test.
- **Adapted-model coverage.** New tests run against real pinned models: Cohere
  Transcribe 2 Nano Q4_K_M for `TRANSCRIPT_STYLE` (including disfluency removal) and
  Nemotron-3-Diarization Q8_0 for the N3DD extension and streaming (`Flush == Run`,
  presets, `metadata_only`); `scripts/run-integration-tests.sh` fetches both with pinned
  revisions and SHA-256.
- **0.6 follow-up coverage.** `--transcript-style` is wired in the CLI and the transcript
  style picker is in the UI; the UI capability probe now loads models with
  `metadata_only`; language-gate, truncated-header `metadata_only`, streaming
  cancellation (including mid-feed abort) and all Nemotron presets are tested against
  real models. A fourth adapted model (nemotron-labs-unified-asr-0.6b Q4_K_M) verifies
  the buffered Parakeet v0.6 rules: off-menu tuple accepted, zero chunk rejected,
  120 s window cap and `< -1` sentinel rejection. The `WithLanguage` documentation
  reflects 0.6 hints/aliases.

## [0.5.0] - wrapper release

### Upstream pin: transcribe.cpp v0.5.2

The pin moves from v0.4.2 to v0.5.2 (released 2026-11-29, commit `af4ea6d4`). This is a
breaking ABI change for the pre-1.0 library: the ABI hash moves from `f99ad4169374b8f3`
to `d550d6960224e260`, `transcribe_device_info` gains `device_uuid` at the end, and the
TURN role adds ABI ids 29–32. The C, Rust and generated .NET bindings are regenerated from
the new headers, the five native archives are re-fetched and re-pinned, and the upstream
catalog is re-pinned to v0.5.2 (79 models, adding `smart-turn-v3.2` and `sava`).

Visible through the wrapper:

- **End-of-turn detection (TURN role).** New header `transcribe/turn.h` and role
  `TranscribeRole.Turn`, wrapped by `Model.CreateTurnSession`, `TurnSession` (`Run`,
  `Feed`, `FeedBatch`, `Flush`, `Reset`, `ReadResult`, cancellation), `TurnParamsBuilder`,
  `TurnSessionParamsBuilder`, `TurnInfo` and `TurnResult`. Models: Smart Turn v3.2 and
  SAVA (not bundled; not added to the app's `models.json`).
- **`BackendDevice.DeviceUuid`** exposes the new device UUID (Vulkan/CUDA, lowercase
  `8-4-4-4-12`, null when unknown).
- **Parakeet vocabulary phrase boosting** is honored upstream for TDT and RNN-T decoders
  (the wrapper already exposed `RunParamsBuilder.WithVocabulary`).
- **ggml 1.1.0** re-vendored, `TRANSCRIBE_USE_SYSTEM_BLAS` now defaults to OFF, and VAD
  lookahead/`first_frame`/flush semantics are documented (Silero behaviour unchanged).

Versions: wrapper, Interop, bundle and CLI 0.5.0; `Native.*` 0.5.2. The wrapper/Interop
packages follow wrapper SemVer; the Native runtime packages track the upstream ABI.

### Meeting analytics evaluation correctness

- Corrected open-set FAR/FRR accounting: unknown false acceptance and target identification failure
  now have distinct, stable denominators; undefined rates are `NaN`.
- Kept completely missed reference speakers in identity metrics and calibration, isolated identity
  mapping from the DER collar, and merged same-speaker reference annotations before collars/oracle turns.
- Made calibration replay threshold-dependent best-snippet ranking and duplicate-identity vetoes
  across all resolved speakers, use production raw-margin tie-breaks, accept single-enrollment infinite
  margins, and preserve exact observed breakpoints.
- Scored perfect mapped active-speaker overlap as correct DER, prevented zero-reference meetings from
  poisoning aggregate JER, and measured snippet overlap on the PCM interval actually embedded.
- Hardened later unknown-speaker identification against repeated identification and voiceprint overwrite,
  with rollback to `Pending` when voiceprint persistence fails.
- Added separate oracle/system diarization mappings and shared corpus/model/run provenance to every
  evaluation artifact. No native `transcribe.cpp` changes.
- Added opt-in `ReDimNet2SpeakerEmbedder` with a managed FP32 Mel/FFT frontend and CPU ONNX Runtime;
  ResNet34/TidyVoiceX remains the default. `VoiceprintEval` and `MeetingAnalyticsEval` expose
  `redimnet` as an explicit backend.

### Desktop Voices workflow

- Fixed the voice-model picker showing the backend record's `ToString()` instead
  of the option label; it now has an item template and follows the selected
  backend when read or changed.
- Added a play button beside each speaker row in the Speakers and Voices tabs.
  It plays the longest turn attributed to that speaker with `ffplay`, so a name
  can be chosen by ear; playback stores nothing, and voiceprints are still built
  from the finished result rather than provisional ids seen during decoding.
- Voiceprint identification now accepts a transcript whose model attributes
  speakers per text segment but emits no separate turn rows: consecutive
  segments with the same id are grouped into turns for the embedding. A native
  turn row still wins when the model reports one, and segment-derived turns keep
  an unknown (`NaN`) probability rather than inventing one.
- Fixed history and JSON exports failing after a diarized run when a speaker
  probability was `NaN` or infinite. Those values are written with
  `AllowNamedFloatingPointLiterals` and read back unchanged.
- Speaker name fields in the Voices tab now have distinct automation names
  (`Name Speaker 1`, `Save Speaker 1 voice`), so a UI automation can address a
  row without relying on its position.
- The Transcription Speakers card now offers **Choose voice model** when no model
  is set, using the same local ONNX picker as the Voices tab instead of sending
  the reader there first.
- A speaker row whose attributed speech is shorter than the one-second enrollment
  minimum now says so and keeps **Save and recheck** disabled, rather than letting
  the save fail after the fact.
- Added a guided **Voices** tab for local ResNet34/ReDimNet model selection, voice enrollment,
  saved-voice management and confirmed deletion.
- Added optional speaker identification from the Transcription Speakers view, with
  `Recognized/Possible/Not recognized` states and explicit application to export names only.
- Unknown and ambiguous speakers can be named and saved from their transcript segments, then
  rechecked automatically. Raw transcripts and diarization ids are never rewritten.
- Voiceprints and anonymous clusters are stored beside the UI settings with owner-only file
  permissions from the first temporary write on Unix; sample audio is not copied. Model identity
  includes backend and file SHA-256, preventing same-id replacement models from mixing embeddings.
- Removing a voice also deletes its identified anonymous cluster, and late recognition results cannot
  populate a newer transcript. Real-model UI-service tests cover both backends.

### Desktop transcription preview

- The Transcription tab's live preview now puts each finished segment on its own
  line with its position in the file, instead of joining the windows into one
  growing paragraph. It scrolls to the newest line, and shows speaker ids only
  once the run reports more than one speaker. Updates are still per window: the
  offline run offers no finer callback. The saved transcript text is unchanged.

### Fixed

#### A speaker name in a subtitle export stays on one line

`SubtitleWriter` trimmed a typed speaker name but did not collapse its
whitespace. A name containing a line break therefore escaped the cue: in SRT it
could pose as a new numbered cue with its own timing, in WebVTT it broke the
`<v ...>` tag, and in ASS it split the Dialogue line. The name now goes through
the same normalization as the cue text before it is escaped for the format. The
transcript text was already safe; this closes the same hole for the label.

#### A truncated WAV header is refused as invalid data

`PcmExtensions.ReadWavToPcm` let an `EndOfStreamException` escape when a file
ended inside the RIFF header, a chunk header or the `fmt` payload. Callers of the
public API handle `InvalidDataException` for a WAV they cannot read, so this was
an unrelated exception for the same class of malformed input. The method now
wraps truncation into `InvalidDataException` and keeps the original exception as
the inner one. The structured WAV fuzz property found it; the example tests did
not.

#### Switching the transcript cancels an in-flight voice save

The Voices view model passed `CancellationToken.None` when enrolling a speaker
or identifying an unknown cluster. Switching transcripts while a save was in
flight therefore let the old operation finish and add a profile after the user
had moved on. The save now uses a token tied to the transcript epoch; switching
transcripts cancels it, the profile is not written, and the status says the save
stopped.

#### Concurrent voiceprint writes no longer lose updates

`JsonVoiceprintStore` documented that it was not safe for concurrent writers,
but the UI can issue enroll, delete and recheck operations close together. The
store now serializes writers in this process across store instances around the
load-modify-save cycle, so two concurrent adds cannot overwrite each other.
Separate processes still need external coordination; the file move remains
atomic.

### Changed

#### An empty data chunk is a zero-sample WAV, not a missing one

`PcmExtensions.ReadWavToPcm` treated a `data` chunk of size 0 as absent and
threw, while `WavPcmSource.TryOpen` returned a valid zero-length source for the
same file. The whole-file reader now matches the streaming one: a present,
empty data chunk yields an empty array; only a missing data chunk is an error.
The differential fuzz property compares the two readers on every hostile shape,
which is what exposed the disagreement.

### Development

#### The suite now has properties and a mutation baseline

The managed code between the native boundary and the front ends is now checked
by properties, not only by examples. FsCheck 3.6.0 (test project only) covers
the window planner, the WAV reader and the size formatter: every accepted plan
covers the audio without stalling, one or more channels downmix by the
documented average (the properties exercise one to eight) across the 64 KiB
conversion boundary, a truncated data chunk is clamped, and the formatter's
unit and value thresholds hold for every `long`, including the exact 1 MiB and
1 GiB boundaries.

Mutation testing (Stryker.NET 5.2.0, pinned in `.config/dotnet-tools.json`)
runs weekly and on demand from `.github/workflows/mutation.yml`, scoped to the
four pure files. It is a diagnostic, not a PR gate. The configuration uses
`coverage-analysis: off` because the per-test modes produced wrong results on
this suite: `perTest` attributes mutants to the wrong test when xUnit runs
collections in parallel, and `perTestInIsolation` reported a survivor that a
manual mutation proved the test kills.

The first trustworthy baseline was 75.88 %. The focused tests added here
(malformed WAV shapes, odd-size `fmt` and zero-size chunks, the seam tolerance
boundary, the merger's seam reference model, the speaker end timestamp,
one-byte formatting) brought it to 85.93 % (199 mutants: 168 killed, 28
survivors, 3 timeouts) before the truncation fix. That fix normalizes a
truncated header to `InvalidDataException`, so malformed-input mutants that
used to fail with `EndOfStreamException` now produce the exception the tests
expect and survive by contract. The stable score after the fix is
**84.34 %** (198 mutants: 164 killed, 31 survivors, 3 timeouts), with
`PcmExtensions` at 78.52 %. The two figures are not comparable: the contract
changed, not the tests. The survivors left are error messages, which are not
contract, equivalent mutants, and one behavior now decided in favour of the
streaming reader (an empty data chunk is a zero-sample file, see Changed). The
full strategy and the rule for freezing a spec are in
[docs/testing.md](docs/testing.md).

A second Stryker scope mutates the shared CLI sources through the CLI project:
`Shared/SubtitleWriter.cs`, `Shared/SpeechWindows.cs`,
`Shared/HtmlTranscriptWriter.cs` and `TranscriptWriter.cs`. The subtitle
properties pin one-line cues for text and speaker names, the escaping each
format needs, blank-cue skipping, contiguous SRT numbering, timestamp precision
and the ASS script header; that file went from 78.86 % to **95.12 %** (123
mutants: 117 killed, 6 survived), with exception messages, ASS style boilerplate
deliberately not pinned, and one equivalent left. The speech-window properties
cover the `--vad` path: every padded speech interval is covered, windows stay
inside the file and in order, the 250 ms minimum applies before padding, the
1 s merge gap is inclusive, and a window that cannot hold the overlap is
refused. `SpeechWindows` reaches **89.47 %** (57 mutants: 50 killed, 6
survived, 1 timeout). The export properties cover the HTML document (one
numbered row per segment, encoded hostile text, pause markers, language
attribute, timestamp rules) and the streamed plain/VTT/JSON shapes (one line or
cue per segment, escaped WebVTT text, JSON that always parses and round-trips).
`TranscriptWriter` reaches **100 %** (70 tested); `HtmlTranscriptWriter`
**76.92 %** (156 tested: 120 killed, 36 survived), the survivors being CSS/style
and meta boilerplate deliberately not pinned. The CLI scope is **88.18 %**
combined (406 tested: 357 killed, 48 survived, 1 timeout).

The voiceprint and UI layers now have their own invariants. The ReDimNet Mel
frontend keeps its golden values and adds gain/sign/DC invariance; the matcher
checks policy consistency, permutation order, aggregation and bounded rechecks;
the JSON store serializes writers and is stress-tested for lost updates and
temporary files; and the Voices view model cancels an in-flight save when the
transcript changes instead of writing into the new context. A UI stress test
switches transcripts 100 times, and an opt-in ONNX stress test loads, infers and
disposes the embedder 20 times while watching the process handle count.

A third Stryker scope covers the voiceprint core (matcher, tracker,
snippet/quality, JSON stores). Its first baseline was **57.53 %** (671 tested:
383 killed, 285 survived, 3 timeouts), low because it includes public null
guards, exception messages and equivalent mutants. The first triage added
policy-boundary tests, tracker cap/rollback tests, empty-detailed/null-recheck
matcher tests and store validation tests, moving the scope to **64.98 %**
(434 killed, 235 survived, 2 timeouts); `VoiceprintQualityAnalyzer` went from
53.51 % to 73.25 % and `JsonVoiceprintStore` from 43.90 % to 56.10 %. It also
made one current behaviour explicit: `RequireSameDimension = false` does not
suppress a per-sample dimension mismatch.

Fault injection now covers the failures a first run hits: `AudioLoader` with no
ffmpeg, a fake ffmpeg that exits non-zero, and one that writes a truncated f32
stream (no staging file survives); `FfplaySegmentPlayer` with a missing audio
file or ffplay; and the existing `ModelStore` 404/checksum/cancellation paths.
The deeper native-library stub is still to be built.

A fourth Stryker scope covers I/O and lifecycle files (`AudioLoader`,
`StagingFile`, `WavPcmSource`, `ModelStore`, `PrivateTempFile`). Its first
baseline is **83.03 %** (495 tested: 409 killed, 84 survived, 2 timeouts):
`AudioLoader` 87.69 %, `WavPcmSource` 90.52 %, `StagingFile` 80.77 %,
`ModelStore` 78.76 %, `PrivateTempFile` 100 %. The first triage adds a stereo
`WavPcmSource` downmix test with distinct channel values and a fake ffmpeg that
sleeps before writing, so removing `WaitForExit` cannot pass. That moves the
scope to **89.49 %** (441 killed, 52 survived, 2 timeouts): `AudioLoader`
90.77 %, `StagingFile` 94.23 %, `ModelStore` 87.64 %.

The server lifecycle now also asserts that a client disconnect cancels the
token the backend receives, rather than leaving the native run going after the
caller is gone. Server shutdown cancels an in-flight request the same way, and
two concurrent requests are given distinct answers so response cross-talk is
visible.

The native role paths are tested without a stub: an ASR model refuses
diarize/lang-id/VAD/turn sessions and their info calls with
`ErrUnsupportedRole`, each non-ASR test model refuses `CreateSession`, and a
text file passed as a `.gguf` is rejected by the native loader.

Resource stress runs nightly in `.github/workflows/stress.yml`: the tiny model
and a session are loaded/disposed ten times while watching process handles and
RSS, the voiceprint store runs 200 write/load/remove cycles, and the UI switches
transcripts 100 times. The ONNX loop remains opt-in through the real-model
environment variables.

`WavFuzzProperties` adds structured hostile WAV shapes on top of the random-byte
test: lying and negative data sizes, short/long `fmt`, chunks before `fmt` and
between `fmt` and `data`, zero and odd sizes, `data` before `fmt`, duplicate and
missing `data`, wrong rate/bits/format, zero and absurd channel counts, and
truncation. Both readers must either refuse the file with `InvalidDataException`
or decode at most what the file holds. This is what found the truncated-header
exception above.

No shipped behaviour changes; the WAV reader's summary now states what it has
always done: 16 kHz input, one or more channels downmixed by averaging, no
resampling.

#### A local Debug build no longer mirrors every platform and framework

Working on this repository filled the disk: a Debug build produced 1.6 GiB of
`bin`/`obj` on a Linux machine, most of it files the host cannot load. Two
causes, both local-only:

- the desktop app's output carried the native assets of **thirteen Linux RIDs**
  (musl, bionic, loongarch64, riscv64…), not just the host's — 180 MiB, of which
  14 MiB are usable. Only the host RID and its family folder (`osx`, `win`) are
  kept now;
- the projects shipping `net8.0`/`net9.0`/`net10.0` assets built all three, so
  every sample output existed three times. A local Debug build targets
  `net10.0`; restore still resolves all three, so `packages.lock.json` does not
  change;
- each output stages its own copy of the native runtime (65 MiB, 43 MiB of it
  the Vulkan backend). On Unix local builds those copies are now **hardlinks**
  to `native-packages/`, so the ten outputs share one file on disk — eleven
  copies of `libggml-vulkan.so` had been sitting in the tree.

Measured here: the UI's Debug output 263 → 97 MiB, the whole tree 1.6 → 0.2 GiB.
**Nothing that ships changes**: `CI=true`, `Release`, `pack` and `publish`
still build every framework and keep the full portable `runtimes/` tree, and
`-r <rid>` is untouched. Override with
`-p:TranscribeTargetFrameworks=net8.0;net9.0;net10.0` (or any list) when a
local build needs another set.

A pack that would be incomplete is refused instead of produced: `dotnet pack -c
Debug` now fails with `TRANS001` and the command to use, because it would write a
package whose `lib/` holds `net10.0` only while the nuspec advertises three
frameworks. `dotnet pack` defaults to Release, which builds all of them, and the
content-only packages (the natives and the bundle) are exempt.

## [0.4.4] - wrapper release

### Upstream pin: transcribe.cpp v0.4.2

The pin moves from v0.4.1 to v0.4.2 (released 2026-11-12). Upstream's release body is
just the version string, so the eight commits are read from the diff, not the notes. No
ABI change: diffing the two public headers shows only `TRANSCRIBE_VERSION_PATCH`, so the
P/Invoke surface is unchanged and `generated/TranscribeCppSharp.Interop/NativeMethods.cs`
regenerates byte-identical. The five native archives are rebuilt upstream, so every
entry in `build/native-sha256.json` and every per-file hash in
`build/native-libs-sha256.json` moves while the shipped file set does not. The resolver
still checks `transcribe_version()`: a 0.4.0 or 0.4.1 library is now the stale one it
unloads and names.

Three upstream changes are visible through the wrapper:

- **NeMo-family mel frontend.** Parakeet, Canary and Canary-Qwen drop the padding frame
  before the encoder, in one-shot and batch runs; Kestrel-masked checkpoints keep
  masking in-graph and are untouched. Nothing in the API moved, but transcripts and
  timestamps can differ from 0.4.1 for those families — the intent is to match NeMo's
  own preprocessing.
- **Whisper vocabulary prompt.** The vocabulary list is rendered as ", "-joined terms
  instead of `Glossary: …` in the `<|startofprev|>` slot. The wrapper's vocabulary
  field and the app's Vocabulary box pass through unchanged; the prompt text the model
  sees differs, so a result should not be compared token-for-token with 0.4.1.
- **CPU backend selection.** ggml-cpu skips x86 variants whose register state the OS has
  not enabled instead of selecting one and faulting on its first wide instruction.

Upstream also fixes two build checks (Fedora's `vulkan-loader-devel`, CBLAS symbol
verification) and adds a GigaAM Multilingual Large CTC converter. The catalog record was
already published, and there is still no GGUF repository for that model under
`handy-computer`, so `models.json` stays at 76 aliases — the same call as Phonon-2 in
0.4.1, and for the same reason: an alias exists to pin a download, and there is nothing
to pin.

Catalog and packaging:

- The catalog is re-pinned to v0.4.2, but its 77 model records are byte-identical to
  v0.4.1 (checked file by file against the tag), so `catalog.zip`, `SHA256SUMS` and the
  zip hash do not change; only `catalog/PINNED.json` and `catalog/README.md` move the
  tag, its object and the commit.
- Wrapper and Interop go to 0.4.4 (Interop follows the wrapper); `Native.*` goes to
  0.4.2. README, docs, the Models-tab link and every test that asserts the old tag move
  with it; the streaming/thread-safety claims were re-checked against the new header and
  still hold, since it did not change.

### Build

#### A pin bump no longer leaves a stale native in a test or sample output

The Interop test project and the two samples copy `native-packages/<rid>` into their
output directory with `SkipUnchangedFiles="true"`. Upstream's release archives store an
epoch-0 mtime, and 0.4.1 and 0.4.2 ship a `libtranscribe.so` of the **same size**, so
after this bump an incremental build kept the 0.4.1 library in `bin/` and the resolver's
version gate rejected it: 207 Interop tests failed with the `DllNotFoundException` that
names 0.4.2 and lists the 0.4.1 candidate, rather than running against the wrong native.
A clean CI checkout never sees this — there is no stale destination to skip — which is
why it only appears on a developer machine after a bump. All three now copy
unconditionally, matching `build/CopyNativeLib.targets`, which already carried this rule
with the same example (0.3.0 and 0.4.0 shipped a `libggml.so` of equal size).

### Security hardening

#### Build tooling is confined to the tree it owns

The SAST review flagged eleven file operations in `src/Generator`,
`src/TranscribeCppSharp/PcmExtensions.cs` and the two tools as path traversal.
Triaged one by one: the tooling paths come from the operator and the repository,
but three of them were worth a backstop, and two parser APIs were doing I/O they
had no business doing.

- `src/Shared/BuildPath.cs` confines a path to a root (same rule as
  `ModelStore.Contain` for the model cache). The generator and
  `tools/UpdateModelManifest` are confined to the repository root,
  `tools/FetchNative` to `native-packages/` — the tree it deletes recursively
  when the pin moves, which is the one place a derived name could have removed
  something else.
- `scripts/regenerate-bindings.sh` now hands the generator the vendored
  `ffi/rust/transcribe_sys.rs`, not the temporary clone it was copied from, so
  the confined generator still sees the same bytes.
- `CHeaderDoc.FromFile/FromFiles/FromDirectory` and
  `RustFfiParser.FromFile` are gone: both types take text and the caller reads the
  checkout. The generator does that once, through the confined paths.

`PcmExtensions.ReadWavToPcm(string)` is unchanged on purpose: a library reads the
file its caller names, and the caller already holds the same filesystem rights,
so there is no privilege boundary to enforce. `SECURITY.md` now records that
contract, and why the CLI and server callers are not a traversal path.

## [0.4.3] - wrapper release

### Native resolution

#### A stale native package can no longer be loaded silently (#42)

Issue #42 showed `ABI struct size mismatch for ModelLoadParams: C# expects 32 bytes,
native reports 24 bytes` from a project whose only package references were the wrapper
and Interop. The bindings were right: `ModelLoadParams` is 32 bytes since transcribe.cpp
v0.4.1, which is the release the 0.4.2 wrapper targets. What was wrong was the library the
resolver picked. The wrapper does not depend on a native package by design, so that
project had none; `NativeResolver` then fell back to scanning
`~/.nuget/packages/transcribecppsharp.native.*/*/runtimes/*/native/` in filesystem order
and loaded a 0.4.0 `libtranscribe` left in the cache by an earlier restore. The first ABI
check failed with a message that told the user to regenerate bindings.

The resolver now gates every candidate on `transcribe_version()`: the Interop assembly
carries the pinned upstream version as assembly metadata (from
`build/TRANSCRIBE_VERSION`), a library that reports another version is unloaded again,
and the search continues. If none matches, the `DllNotFoundException` names the expected
version, the paths searched, and each rejected candidate with the version it reported,
and the `dotnet add package` line carries `--version <pinned>` — without it a restore
would be free to pick the same stale version from the cache again. The ABI mismatch
messages themselves (central `AbiValidation` and the extension builders' `ExtBuffer`) now
name the loaded native library and its version, so future drift points at the library
rather than at the bindings.

`tools/FetchNative` had the same stale-native failure in the other direction: its `.done`
marker recorded only a timestamp, and its presence was treated as "this platform is
fetched". After `build/TRANSCRIBE_VERSION` moved, a local tree kept the previous
release's binaries while the bindings expected the new ones (CI invalidates its native
cache on that file, a developer's checkout does not), and both the test project's
`BeforeBuild` target and `scripts/run-integration-tests.sh` skipped the fetch for the
same reason. The marker now records `transcribe.cpp <version>`, a mismatch drops the old
tree and refetches, the target compares the marker's contents instead of only its
existence, and the test script runs the fetch every time (a no-op when current) instead
of only when the library file is absent. `--all` also looks for the
native file name of the RID being fetched instead of the host's (`transcribe.dll` on
win-x64, not `libtranscribe.so`), which had made it re-download Windows and macOS
archives on every Linux run.

Verified on Linux: the Interop suite passes (670 tests, 7 skipped), and the issue's setup
was reproduced by pointing `NUGET_PACKAGES` at a cache holding a 0.4.0 `libtranscribe`
next to a 0.4.1 one — the resolver unloads and names the 0.4.0 candidate, then loads
0.4.1, where the previous code aborted with the 32-vs-24 `ModelLoadParams` message. A
stale copy dropped in the app output directory is rejected the same way before the good
one is found. `FetchNative` was run against a marker in the previous (timestamp) format:
it deleted the tree, downloaded 0.4.1 and wrote `transcribe.cpp 0.4.1`; a second run
reports "already have" and `--verify` passes.

## [0.4.2] - wrapper release

### Packages

#### The wrapper, Interop and bundle target net8.0, net9.0 and net10.0

Issue #27 asked for .NET 9 assets, and nothing in the wrapper ever needed .NET 10:
it is managed code over P/Invoke, with no `PackageReference` at all and no
`#if NET*` anywhere, so the same sources build for net8.0 as for net10.0 — the
three packed assemblies have the same size and differ only in metadata.
`TranscribeCppSharp`, `TranscribeCppSharp.Interop` and the
`TranscribeCppSharp.Bundle` meta-package now ship all three, and the bundle
gained one dependency group per target — without that, a net8.0/net9.0 consumer
installing the bundle would get NU1202 on its own wrapper dependency. The native
packages were already `netstandard2.0` content and are untouched.

Interop moves with the wrapper from this release: `TranscribeCppSharp.Interop`
is versioned to the wrapper (`0.4.2`) instead of the upstream ABI, because its
assembly is rebuilt with every wrapper release and republishing it under
`0.4.1` would collide with the version already on nuget.org — the net8.0/net9.0
constructors would never reach a consumer. `TranscribeCppSharp.Native.*` still
track upstream, and the bundle keeps depending on them at `0.4.1`.

The lower targets are a compatibility floor, not a support promise: .NET 9 has
been out of support since May 2026, .NET 8 reaches end of support in November
2026, and .NET 10 is the LTS. Publishing an asset nobody ever ran would be the
wrong kind of claim, so `samples/SmokeTest` multi-targets the same three
frameworks and the CI smoke job now runs it on each one (load the native
library, run, batch, tokenize, stream) against the tiny model. The test suite
itself stays on net10.0, because it references the CLI, which remains a net10.0
app.

The language is not pinned by the floor: `LangVersion` is set to 14.0 in
`Directory.Build.props` instead of being left to the per-TFM default (which
would have compiled the net8.0 leg as C# 12 and the net10.0 leg as C# 14).
The compiler-only features — `field`, `?.=`, extension members, `params
ReadOnlySpan<T>` — therefore work on every target, net8.0 included, while the
net8.0 leg keeps refusing what needs net9+ runtime support: `allows ref struct`
fails it with CS9240. The oldest TFM stays a compatibility guard, not a syntax
budget.

### Tests

#### The UI suite no longer races on the cache root

`ModelStore.CacheRootOverride` is a single process-wide value, and xUnit runs one
collection per test class in parallel by default. Only the classes enrolled in
the `UiGlobalState` collection were serialized; eleven others — quick filters,
grid fit/sort/layout, the language pickers, the downloaded-model picker,
`TranscriptionDefaults`, `UpstreamCatalogDetail` — wrote the same static while
running in parallel. `CachedPath` also read the root twice, so a write landing
between the two reads built the directory under one root and checked it against
the other; the containment guard then threw `refusing to use '…': it is outside
the model cache '…'`, intermittently, which is what made it read as a flaky test.

Every writer now joins the collection, and the three that never put the previous
value back do so through `CacheRootScope`, so a test cannot inherit another
test's planted cache. `CachedPath` and `EnsureLocal` read the root once and pass
it down, which makes one call atomic: the two-thread repro that produced 203k of
those exceptions in five seconds now produces none, and the UI suite is green on
repeated runs where it used to fail every few.

### Command-line tool

#### `--doctor`, `--cache-size`, `--remove-model`

The failure modes this project actually gets asked about are all first-run
environment problems, and each of them surfaced one at a time while
transcribing. `transcribe --doctor` collects them in one pass, changes nothing
and never downloads: tool and native versions, the ABI check the builders
perform, `ffmpeg`/`ffplay` on PATH, the compute devices the native layer sees,
the cache and how much it takes, and whether the desktop app's saved settings,
history and log are owner-only. It exits 1 only on a real failure (no native
library, mismatched wrapper/native, no device, a cached model whose bytes do not
match the manifest); `--verify-cache` adds the re-hashing of every cached model,
and `--json` prints one object instead of the lines — the native logger is
routed to stderr so the document stays parsable.

Running it on the machine that produced this release immediately found a real
one: `logs/ui.log` was still `0644`, because the earlier fix tightens a file on
its next write and the log is only written on a failure.

`--cache-size` and `--remove-model <alias>` close the gap with the desktop app,
which could already list and delete cached models. Both are idempotent and local:
no network, no download.

#### `--version`

`transcribe --version` prints the installed package's version and the native
library it found, then exits 0:

```
transcribe 0.4.1+bb8e6aa
transcribe.cpp 0.4.1 (4d7c1cc)
```

Two numbers because they answer different questions and can disagree — a native
package that does not match the wrapper is the usual cause of an odd failure.
The flag is answered before anything else (no model, no network, no backend
initialisation), so it also works when the native library is missing: the second
line then says so instead of raising the resolver's exception. `--help` lists it,
and `docs/cli.md` quotes the block, which `ReadmeExamplesTest` keeps in sync.

## [0.4.1] - wrapper release

### Security hardening

An internal review of the repository, and what it changed. None of it fixes a
vulnerability known to be exploited; the wording below is what was verified, not
what could be imagined.

**Model cache.** A HuggingFace spec (`owner/repo/file.gguf@<revision>`) put the
revision straight into the cache directory name, and `Path.Combine` drops the
earlier segments when a later one is absolute: `@../../..` and `@/tmp/x` moved
the download, and the overwrite that follows it, outside the cache (verified by
running the code). The revision is now a single path segment, checked while the
spec is parsed (before any request), and every cache path is containment-checked
— `CachedPath`, `IsCached`, `Delete` included. Both `/` and `\` are flattened
in the on-disk name; a Windows build read the second one as a separator.

**Staged audio.** Decoded PCM was created `0644` by the umask and kept its name
for the whole run, so on a shared host the audio being transcribed was readable
by every local user. It is now reserved `0600` before ffmpeg opens it, and
unlinked as soon as it is opened on Unix, so a `SIGKILL` leaves nothing behind.
`TempAudioFile`, which already did that but was referenced only by its own tests,
moves into the library as `StagingFile` and the audio loader uses it; it tracks
every live path instead of the last one, which is what a server decoding per
request needs. ffmpeg now receives an `ArgumentList`, not an interpolated
command line: a name containing a quote can no longer spill into the next
argument. The declared WAV `data` size is also clamped to the bytes the file
holds — a 44-byte file claiming 2 GB used to size the read buffer from the
header before the first read failed (measured: peak RSS stayed around 30 MB, so
this was an avoidable allocation, not a demonstrated denial of service).

**Saved data.** The files the desktop app keeps between runs — one JSON per saved
transcript, `ui-settings.json`, `logs/ui.log` — were created 0644 in 0755
directories, so on a shared host every local account could read every saved
transcript, which holds the text and the audio path. On Unix the directories the
app creates are now 0700 and the files 0600. An existing file is tightened when
it is read or rewritten, so an install from an earlier version is corrected
without the user doing anything; a directory that already exists is left alone,
because the app directory can be a shared, pre-provisioned cache.

**HTTP server.** A multipart POST is a CORS "simple request", so a page on any
site could make the browser have the server transcribe an uploaded blob.
Requests carrying a foreign `Origin` (or `Origin: null`), or
`Sec-Fetch-Site: cross-site`, now get `403 cross_site_request` before the body is
read; direct clients send neither header. `--max-pending` (default 4) bounds the
queue that sits behind the single native run: the request after that gets
`429 too_many_requests` with `Retry-After`, **before** its upload is staged, so a
client that ignores the 429 cannot fill the temp directory. `--allowed-host`
(opt-in) refuses a foreign `Host`, which is what closes DNS rebinding — after
rebinding, `Origin` and `Host` agree, so the origin check alone cannot see it.
500 responses no longer carry the exception text (paths and native detail go to
stderr), and `--api-key` warns that a command line is visible in `ps`.
`docs/server.md` now says what is actually staged on disk, instead of claiming
that no audio is written there at all.

**Supply chain.** `FetchNative --verify` re-hashes the installed native
libraries against `build/native-libs-sha256.json` and runs before tests, packing
and the app archives. It closes the gap left by the `.done` marker, which skips
the archive hash on a restored cache — the bytes that ship are checked, not only
the bytes that were downloaded. Regenerating the bindings now verifies that the
upstream tag resolves to `build/TRANSCRIBE_COMMIT`: a tag can be moved, a commit
cannot. Every action in the workflows is pinned by commit sha (they were partly
pinned by tag), the workflows default to `contents: read`, and Dependabot
watches `github-actions` so the pins are maintained.

**Transcript text in the exports and on the console.** The transcript is
whatever the audio said, and the audio is often something the user did not write.
The HTML export already encoded it; the other sinks did not all agree. The CLI's
streaming WebVTT writer now escapes `<`, `>` and `&` like the whole-file renderer
does (an unescaped `<` there is a tag, not text), a WebVTT voice name typed in the
app is escaped inside `<v …>`, and every text format keeps one segment on one
line — a line break in a cue ends it, and the rest of the sentence becomes a cue
of its own. The Markdown note's source, model and language now use a code fence
longer than any backtick run in the value, because a backslash does not escape
inside a code span. Console output driven by model output (and by file names) is
stripped of ESC, CR, DEL, C1 controls and bidi overrides, so a transcript cannot
reprogram the terminal it is printed to or forge a line that looks like this
tool's output. The server sets `X-Content-Type-Options: nosniff`, so a transcript
delivered as `text/plain` is not second-guessed into HTML by a browser. Exported
files keep the text itself: only the framing around it is neutralized.

**Second pass.** A second review found four more issues, all closed here. The
cache containment check compared strings, so a revision directory that is a
symlink pointing outside the cache passed it while the write landed elsewhere;
both sides are now resolved component by component, and a symlinked cache root
(weights on another disk) still works. `--max-upload-mb` was multiplied without
a bound, so an absurd value made `MaxUploadBytes` negative and the server died
at startup with an unhandled `ArgumentOutOfRangeException`; the value is bounded
in the parser now. `FetchNative --verify` ignored a platform that was not
installed, so a pack job could publish a native package with no binaries —
`--verify --all` requires all five, and the pack jobs use it. A model download
wrote until EOF and only then checked the sha256, so a server that kept sending
filled the disk first; the announced LFS size is a hard cap now.

The input parsers and writers gained property-style tests with fixed seeds:
300 random files through the WAV reader (an accepted file may not claim more
samples than it holds), and hostile text through SRT, WebVTT, ASS, HTML and JSON
(the text can add no timing line, no script tag, and cannot break the document).
The two remaining Sonar findings in the 0.4.1 code — an uncancellable VAD model
download and a redundant emptiness test — are fixed, which is what the quality
gate was measuring. The language-picker test that had been failing since before
this work read the machine's real settings file; it is isolated now, so the
suite is green.

`SECURITY.md` states what is in scope — and, plainly, what is not: the native
library, ggml and the models are not this project's code and are not sandboxed.

### Server

#### OpenAI-compatible HTTP server

`src/TranscribeCppSharp.Server` serves one loaded model over HTTP using OpenAI's
audio routes (`/v1/audio/transcriptions`, `/v1/audio/translations`, `/v1/models`,
`/health`). It is a thin layer over the wrapper — windowing reuses the CLI's
`WindowPlanner`/`TranscriptMerger` — and adds no native call of its own.

Limits that shape what it is good for: one request at a time (a long file blocks
the rest); `response_format` is `json`, `text`, `verbose_json`, `srt` or `vtt`;
`prompt` and a non-zero `temperature` are refused with a 400 naming the field;
`verbose_json` carries only `task`, `language`, `duration`, `text`, `segments`
(with `speaker` when attribution ran) and `words` (only when the model reports
word timestamps) — no `avg_logprob`, `compression_ratio`, `no_speech_prob` or
token arrays. Downloads are opt-in (`--allow-download`), auth is optional
(`--api-key` or `TRANSCRIBE_SERVER_API_KEY`), and it binds loopback by default.
There is no window fallback: `--chunk` must be chosen for the device. The
endpoint contract is covered by tests driving the real Kestrel pipeline with a
fake backend. A manual run against `ggml-tiny.bin` + `jfk.wav` returned the
expected transcript in `json`, `text` and `verbose_json`. The server is not
packaged and not wired into the release workflow.

Related server behaviour: an upload over the configured limit answers `413
payload_too_large` naming `--max-upload-mb` (verified against a real server
with `--max-upload-mb 1` and a 1.4 MB file); `response_format=srt|vtt` is
accepted (`vtt` as `text/vtt`, `srt` as `application/x-subrip`); `--diarizer
<model>` runs a DIARIZE-role model (Sortformer) over the whole file after the
transcript and joins its turns with `SpeakerAssignment` (word-level when
timestamps exist, segment-level otherwise) — without the flag, `--diarize`
keeps asking the ASR model. Both models stay loaded and the diarizer holds the
whole file in memory (no streaming diarization upstream; speaker ids are per
run). Off by default; `diarize=false` never runs the pass. Verified: options
parsing, the endpoint contract, and a real run with ggml-tiny + Sortformer on
`jfk.wav` (4 turns, segment assigned speaker 1; that clip has one speaker and
is too short for a quality claim, so the run verifies the plumbing, not the
attribution). The word-level branch was not exercised end to end (no local
model reports word timestamps); covered by the `SpeakerAssignment` tests only.
On `ErrOom`, the server halves the window and restarts the file, down to 5 s,
for at most ten values, logging each retry to stderr; the failed attempt's
merged transcript is discarded, so the output cannot contain duplicates. Only
`ErrOom` is retried; any other native failure is a 500. **Not verified: a real
out-of-memory failure** (no GPU on the local machine to force one).

#### Seam deduplication: a tolerance, not a full dedup

Found while testing the server on a multi-window file (`--chunk 5` on the 11 s
`jfk.wav`): the merged text read `... ask not! not what ...`. A segment that
starts slightly before the previous one ended is kept rather than dropped,
because dropping it would lose the audio after the seam; up to 500 ms can
therefore be transcribed twice. That is `TranscriptMerger`'s existing, tested
tradeoff, not a regression — the docs said "deduplicated" without the tolerance
and now say what actually happens. `docs/server.md` and `docs/diarization.md`
carry the measured example.

### Model roles (upstream v0.4)

The pinned upstream version moves from v0.3.0 to v0.4.0. Roles are the central
change: a model serves one or more of ASR, DIARIZE, LANGID and VAD, fixed at
load. Wrapper additions: `TranscribeRole` and `Model.Roles`; new `LangIdSession`
and `VadSession` (`Model.CreateLangIdSession` / `CreateVadSession`) with their
builders and result records; a new offline `DiarizeSession` (with
`SortformerDiarizeExtBuilder`) replacing the removed
`SortformerStreamExtBuilder`/`StreamParamsBuilder.WithSortformerExt`.
Capabilities are now ASR-only: `Model.GetCapabilities` throws `UNSUPPORTED_ROLE`
on a model without the ASR role; the UI capability probe reads `Roles` first.
Backend allowlist: `BackendMask`, `Backends.InitDefault`,
`Backends.Init(dir, BackendMask)`, `Backends.AllowedBackends`. New status codes
20 (`UNSUPPORTED_ROLE`) and 21 (`INPUT_TOO_SHORT`), flowing through
`TranscribeException`. The native ABI change is additive at the symbol level
(no function removed, no existing enum value changed), with one removal
(`transcribe_sortformer_stream_ext` and `SortformerStreamExt`). Catalog re-pinned
to v0.4.0: 76 records (4 new: `parakeet-ultra`, `orukeet`,
`silero-vad-v6.2`, `lang-id-voxlingua107-ecapa`). Behaviour changes needing no
wrapper work but worth knowing: non-finite audio (NaN/±Inf) is rejected with
`INVALID_ARG`; a stream whose family hook throws now ends `FAILED`; host
thread-pool failures return an error instead of terminating the process.
Tooling: `scripts/regenerate-bindings.sh` now vendors and parses
`include/transcribe/*.h` as well as the root header; the generator maps a
pointer return to `IntPtr`; `FetchNative --update-hashes` merges into
`build/native-sha256.json`. Verified: full solution builds; 544 Interop and 79
UI tests pass against the 0.4.0 native library. The three new sessions are
exercised end to end against the real weights. New page:
[docs/roles.md](docs/roles.md).

The four new role models are now aliases, each pinned to a HuggingFace revision
with its sha256: `parakeet-ultra` (ASR, 25 European languages, Q5_K_M, 524 MB),
`orukeet` (ASR, 25 European languages, Q5_K_M, 523 MB),
`lang-id-voxlingua107-ecapa` (LANGID, Q8_0, 25 MB) and `silero-vad-v6.2`
(VAD, F32, 1.2 MB). The manifest goes from 72 to 76 aliases. Two detail-pane
rules were relaxed for models upstream records differently: a language model's
headline is an accuracy (on FLEURS), now shown; and a VAD model has no language
and no accuracy, so an explicitly empty language list is allowed (a *missing*
field is still an error) and a blank accuracy line is the record, not a broken
reader. The WER column stays an error-rate column: a language model shows a
dash there.

The CLI and the desktop app follow the model's role. The 0.4 bind left the front
ends behind: both only ever created an ASR session, so a Sortformer crashed the
CLI with an unhandled `UNSUPPORTED_ROLE`, and a langid/vad model could not be
run at all. The CLI reads `Model.Roles` and dispatches: an ASR model keeps the
transcription path; a diarizer prints speaker turns; a language model prints the
ranked languages; a VAD model prints the speech segments. A `roles :` line names
what the model serves. New `--allowed en,fr,de` restricts a language model, and
`--out` writes a plain or JSON report for the non-ASR roles (`--format vtt` is
refused with an explanation, since a WebVTT cue is an ASR shape). The desktop
app runs the model's role and shows the result, with a `runs:` line under the
picker, a **Languages** grid for a language model and a **Speech** grid for a
VAD model (a diarizer fills the existing Speakers grid). A language model also
gets an **Allowed languages** field. The Models tab's *Check diarization* now
asks the DIARIZE role as well as the ASR feature, so a Sortformer reads
*supported*. Long-form audio, honestly: VAD is `chunked-unbounded` upstream, so
the CLI and the app score it window by window and union the intervals across the
seams (memory is one window, not the file; `--chunk` sets the window). Each
window is scored independently, so a seam can bridge a short silence a one-pass
run keeps as a gap: the speech found and its total duration match, the exact
boundaries at a seam do not. Language identification is a 30 s hard cap, so
the head of the file is used. Diarization is a hard cap with no streaming entry
point and per-run speaker ids, so it is run whole and not split — windowing it
would renumber speakers at every seam. Verified: `RoleCommandTests` (CLI),
`VadWindowingTests` (merge rules and a windowed run on ~138 s of synthesized
audio) and `TranscriptionServiceRoleTests` (service) against the three role
weights.

#### Bind transcribe.cpp v0.4.1 (models memory-mapped by default)

The pinned upstream version moves from v0.4.0 to v0.4.1 (released 2026-10-22).
The wrapper's own version moves to `0.4.1`: nothing was removed or renamed, and
the only public addition is the `noMmap` field the regenerated Interop
`ModelLoadParams` struct mirrors from the new header — the wrapper itself gains
no new call.

Native ABI, verified by diffing the two public headers: one additive field,
`bool no_mmap` at the end of `transcribe_model_load_params` (the struct grows
from 24 to 32 bytes, the size `AbiValidation` now checks). No function, enum
value or other struct changed, and `TRANSCRIBE_VERSION_PATCH` moves to 1. The
field is not surfaced yet: `ModelLoadParamsBuilder` leaves it at `false`, so
every model load takes upstream's new default path. There is no `WithNoMmap` in
this release; callers that must avoid the mmap can set the `TRANSCRIBE_NO_MMAP`
environment variable the header documents.

Behaviour changes that need no wrapper work but are worth knowing:

- **Model weights are memory-mapped by default** (`no_mmap: false`). On CPU and
  Apple-silicon Metal the weights are served from the file instead of copied
  into anonymous memory, so a loaded model shares pages with the page cache and
  no longer counts as process memory. Two consequences the header spells out:
  the model file must not be truncated or rewritten in place while it is loaded
  (a later access to a changed page kills the process — SIGBUS, or
  `EXCEPTION_IN_PAGE_ERROR` on Windows), and on Windows the file cannot be
  opened for writing until the model is freed. Write a new file and rename it
  over the old one. Devices with their own memory (Vulkan, CUDA) still get a
  copy.
- **ITN defaults moved** for two families: `fun-asr-mlt-nano-2512` now resolves
  `TRANSCRIBE_ITN_MODE_DEFAULT` to ON (upstream's own default) and
  `fun-asr-nano-2512` to OFF. Only `ITN_MODE.DEFAULT` is affected; an explicit
  ON/OFF still wins.

Upstream's v0.4.1 GitHub release has no notes (the body is just the version
string), so the rest of their changes come from the 17 commits between the two
tags and were **not** verified against the binaries here: gigaam and parakeet
long-form memory fixes, a moonshine-streaming out-of-bounds read past 82 s,
bounded encoder memory for moonshine streaming, Phonon-2 support,
`flatten multitalker`, and a renamed granite 5 catalogue entry. This wrapper
does not surface any of them beyond what the shared ABI already exposes.

Tooling and pin: catalog re-pinned to v0.4.1: 77 records (1 new: `phonon-2`).
`models.json` is left at its 76 aliases: upstream publishes no GGUF repository
for Phonon-2 (checked the `handy-computer` HuggingFace org), so there is
nothing to pin a download to. The catalog browser shows the record; the
download path does not offer it.

Verified: the full solution builds; 631 Interop and 365 UI tests pass against
the 0.4.1 native library, and the smoke test transcribes `jfk.wav` with
`ggml-tiny.bin` through the default (memory-mapped) load path. Two UI tests
(`LanguageNameDisplayTests.ThePickerDrawsTheNameButHoldsTheCode`,
`DiarizerPickerTests.AModelThatDiarizesItselfGetsTheOnRequestWithoutASecondModel`)
fail against a populated `~/.cache/TranscribeCppSharp` and fail the same way at
the parent commit with either native version, so that is a test-hygiene problem,
not a regression from 0.4.1. **Not verified: the mmap-specific failure modes**
(SIGBUS on an in-place rewrite, the Windows write lock) — they are upstream's
documented behaviour, not something this repository tested.


### Transcription

#### Windows, timestamps and memory

The Window setting now actually splits the audio: `TranscriptionService.RunAsr`
passed `WindowSeconds` to `WindowPlanner.TryPlan`, which takes milliseconds.
Every value below 1000 therefore meant a window shorter than the 1 s overlap:
planning failed and the run sent the whole file to the model in one native call.
The 10.1 GB Vulkan and 113.6 GB CPU allocations in the reported Parakeet
failure were the whole file, not a 300 s window. The service now converts
seconds to milliseconds. Measured after the fix: 300 s of audio at 75 s planned
five windows (T_enc=938 each), at 300 s it planned one, and a 20-minute file
requested at 1200 s fell back to 300 s and ran five windows. The memory probe
already used seconds and is unchanged.

The Window default is 30 s, not 300 s: the 300 s default was a generic value,
not a measurement, and the setting was not being applied at all (see above). A
30 s default is conservative: the compute buffer grows with the window and the
native API does not report its size, so the tab starts at the value measured
completing on both the CPU and a 4 GB Vulkan device. The field's hint and
tooltip say so, and the UI docs call the value a default rather than a model
limit. Higher windows are still available for devices that measured them; **Test
memory** remains the measurement. The CLI default is unchanged (300 s,
`--chunk`).

**Adjust window automatically** (on by default) makes the first out-of-memory
failure a retry instead of a dead end: the service halves the window, down to 5 s
and at most ten values, recreates the session and starts the audio over. The
progress line says the window was lowered while the retry runs, and the final
status names both values. The value that worked is remembered per model, backend
and device in `ui-settings.json`, so the next run starts there. Only the first
window can trigger the retry: re-running after a later window would duplicate
the text already produced, so that failure is reported. The service never raises
the window on its own; the native API gives no measurement that a larger one
fits. **Not verified: a real out-of-memory failure** — the retry path is covered
by a fake attempt, not by a native OOM.

**Test memory**: the Transcription tab offers **Test memory**: it runs at most
one window of the selected file with the selected settings, without producing a
transcript, and reports the lowest free figure the device reached. That is the
real allocation that fails in an `ErrOom`, measured rather than estimated, at
the cost of one window of compute. It does not test later windows, the
diarizer, or the decoder's output length, and the result line says so. An
`ErrOom` names Window, the quantization and the CPU backend; a successful probe
is stored like a finished run, so the next pre-run warning uses its
measurement.

What can be said about memory before a run: the Settings tab now shows **Total**
and **Free** per device and names the device the current backend/device choice
resolves to, with its live free figure; **Refresh devices** re-reads both,
because the native figure is a snapshot, not a monitor. The Transcription tab
can state two facts before a run: the pinned model file does not fit in the
target's free memory (the service then refuses before loading it, naming both
figures), or a previous run of the same model, window, backend and device
recorded a lower free figure than the device has now. The second is a measured
warning, not an estimate. `transcribe_device_info.memory_free` is read after the
model loads and after each window; the lowest figure is stored per run
configuration in `ui-settings.json`. The compute graph's size is not exposed by
the native API, so a run whose weights fit can still run out of memory; the
page says so, and nothing retries automatically beyond the first OOM nor raises
the window on its own.

An `ErrOom` report that names the run: the out-of-memory status now names the
model and the window in use, and puts lowering **Window** first: it caps the
audio and compute buffer of one native call, which is the most direct knob
before quantization and context size. The copied error report also records the
run's model, window, KV type, context size, backend, device and diarizer.
Nothing is retried automatically: a silent retry would report a result for
settings the reader did not choose. (The automatic retry of the first OOM
described above is the only exception, and it applies only to the first window.)

An `ErrOom` report that says which device and which window failed: the copied
error report already carried the run's settings. For an `ErrOom` it now also
carries what the service saw at the failure: the device the model actually ran
on with its live free memory, the session limits (`n_ctx`, KV bytes, max audio),
and which window of how many was running. That distinguishes a first-window
allocation (configuration or transient pressure) from a later-window growth (a
long file), which the settings alone cannot. `DescribeRun` re-reads the devices
when the report is written, so the memory line says what the machine looked like
then rather than what the last Settings refresh said.

A decoder stop keeps its partial transcript: `transcribe_run` returns
`ErrOutputTruncated` (18) and `ErrOutputRepetition` (19) with the partial
transcript intact and `was_truncated` set; the native header calls them
result-bearing. `Session.Run` threw on both, so the UI threw away a transcript
that existed and reported a failed run. The wrapper now returns those two
statuses as results, `Transcript` exposes the status, and the tab says the
transcript stopped early and why instead of calling it complete. The batch labels
the item (truncated or output repetition) instead of failing it. Every other
non-OK status still throws.

The model resolves the timestamp granularity: the tab asked every model for
SEGMENT timestamps. granite-speech-4.1-2b-plus reports a maximum of WORD
(numerically finer) and still rejects an explicit SEGMENT with
`ErrUnsupportedTimestamps` (12), so every run of that model failed before
producing text. The run now always asks for AUTO, the one value the dispatcher
never rejects and which the family resolves to its own maximum; the batch path
does the same. Verified through the UI service on the granite model: one 30 s
window completed with 107 characters, where SEGMENT failed.

#### Cancellation and progress

Cancellation of a transcription or a batch: the Transcription and Batch tabs can
now stop a run in flight. The token goes through the service to `Session.Run`,
which already turns the native abort into `OperationCanceledException`. A
cancelled run is not a failure: the status says "cancelled", nothing is written
to the log, and the tab returns to idle. Two limits are stated rather than
hidden. The native abort is polled between decode steps, not inside the encoder,
so stopping is not instant. And the wrapper turns the abort into cancellation
before it reads the result, so the partial transcript is discarded — the
Transcription tab says so. A batch keeps the items that finished before the
token fired (the service returns them and the caller's own token distinguishes
cancelled from complete); the file in flight is dropped. A batch cancelled
before it starts never resolves or downloads the model.

Real progression, with indeterminate phases where nothing is measured: the
progress block now sits in the run card, directly under the button that starts
the run, so the feedback cannot appear below the fold; the status line is hidden
while it is showing and returns with the completion or the failure. It
distinguishes what the service can observe. Loading the model and reading or
decoding the audio are indeterminate, with a line saying the native library
reports no fraction for them. The offline ASR path fills the bar by finished
windows and names them (`Transcribing — window 3 of 12`); a file that fits in
one window is indeterminate with a note saying the native call reports no
fraction inside it, rather than a determinate bar frozen at 0%. A chained
diarizer is indeterminate too, and the card says it runs the whole file in one
native call, instead of holding a percentage at 95%. The percentage is hidden
while the bar is indeterminate. An elapsed clock is measured from the start of
the run, and after a second finished window the card adds an estimate computed
from the windows measured so far, labelled as an estimate. The countable step
and the estimate are not time claims from the project: one is the planner's
window list, the other is arithmetic on the windows already finished.

A countable step beside the progress bar: a run now says what its percentage is
of: `Transcribing — window 3 of 12` above the bar, or `Diarizing — one pass, no
finer progress` during the second pass. The window count is the planner's own,
so it is the number of native calls the run will make, not a time estimate. The
Batch tab names the file in flight and its position (`File 2 of 5`) and its
state (reading, done, failed). Its bar still counts finished files: a batch runs
each file in one native call, so there is no percentage inside one to report,
and none is invented.

Live text while a run is in flight, and a copyable error report: the
Transcription tab shows the text of the windows finished so far while a run is
in progress, cleared when the result takes over. It is one update per window —
the Window setting decides how often — not word by word: the offline run offers
no finer callback, and the panel says so. A file shorter than one window shows
no preview because there is nothing to show before the end.

A failed run now keeps its full report and offers **Copy error**: exception
type, message, the native status and failed method when there is one, the log
path and the stack trace. The status line is selectable too. An `ErrOom`
failure is named as such with the next step that can help — a smaller
quantization, a lower context size, or the CPU backend.

The progress bar shows its percentage: the Transcription tab's progress bar now
carries the percentage it is filling to, beside it. It is a reading of the same
`Progress` value the bar already used, not a second estimate.

#### Error handling and robustness

Several failure paths used to end in an unhandled exception or in lost work
rather than a message: `ui-settings.json` is written to a sibling file and
renamed into place, so a crash mid-write no longer leaves a truncated file that
the next launch reads as "no settings at all"; the History tab returns the
entries it could read when its folder cannot be enumerated, and a delete that
races another delete is not an error; exporting a single transcript or a batch
result reports a write failure in the status line and the log instead of
throwing out of the async command on a read-only, full or vanished disk; a batch
records a file it cannot read as an `Error:` row and continues with the rest
(before, one missing file discarded the items that had finished and skipped
every file after it); a cached weight file whose size disagrees with the
manifest/LFS record is downloaded again instead of being reused as a permanent
cache hit (same-size corruption is still not detected: hashing multi-GB weights
on every resolve would cost more than it prevents); and the CLI catches a
failure that has no specific handler (for example a file that is not a GGUF
reaching `Model.Load`) and prints one line with exit code 1, as its help
promises, instead of a stack trace and a crash.


### Exports

`--format srt` and `--format ass` join `plain`, `vtt`, `json` and `html` in
the CLI. Both are rendered by `src/Shared/SubtitleWriter.cs`, compiled into the
CLI, the server and the desktop app, so the same transcript produces the same
bytes wherever it is exported from. Cues are the model's own segment boundaries
— nothing is re-timed, split or merged — and speaker labels are written only
when attribution was requested, because `Speaker 0:` on every line of a
non-diarized run is noise. The desktop app's export menu now offers `.srt` and
`.ass` alongside `.txt`, `.vtt`, `.json`, `.html` and `.md`, through the same
writer; speaker names typed in the tab replace "Speaker N" in both formats, as
they already did in the WebVTT export. The server accepts
`response_format=srt|vtt` (`vtt` as `text/vtt`, `srt` as
`application/x-subrip`).

`--format html` writes a self-contained document — no external CSS, no
JavaScript, no images — with one table row per segment, numbered from 1, and a
speaker label per row. Timestamps (`[hh:mm:ss]`) appear on the first segment,
on every speaker change, and at most once a minute. The numbers are literal
table cells rather than a CSS counter, so a word processor's HTML import keeps
them. The desktop app's **Export** now offers `.html` as well, through the same
shared renderer. The duration is now recorded by the run, so the app's HTML
export uses the real duration when it is available and shows `audio: unknown`
for older history entries that did not record it. The document records the
source, the duration (CLI only), the model, the language, whether diarization
was requested, the window and the segment count. It records no accuracy figure,
because this project publishes none. `html`, like `vtt`, applies to an ASR
model only; a model serving another role is refused with a message pointing at
`plain` or `json`. The app also exports Markdown (`.md`): a header, then one
paragraph per segment with the speaker in bold and the timestamp in code, using
the same interval and pause settings as the HTML export; characters that would
otherwise be read as markup are escaped. This is a note format for the app, not
a new CLI format.

The three export settings (timestamp interval, pause markers and their
threshold) are now read from `ui-settings.json` on launch and written on every
change, in the same file that already held each tab's last model. A value
outside the range the controls allow is read back as its default rather than
passed to the export, and the two features share the file without erasing each
other. An audio file can be dropped onto the Transcription tab. The drop handler
uses the view model's own extension list, so a drop and the **Browse…** dialog
accept the same files, and a file that is missing or has another extension
leaves the current path alone. The cursor shows a copy effect only over a file
that would be accepted.

Speaker names, pause markers and a configurable timestamp interval in the
export: the Transcription tab's export now reads three settings, all of which
change the exported document and nothing else: **Timestamps every** (default 60 s;
`0` leaves only the first segment and each speaker change stamped), **Mark
pauses** (off by default, with a threshold in seconds; a longer silence between
two segments becomes an unnumbered row with one dot per whole second, capped at
ten), and a **Names** field per speaker in the Speakers tab, which replaces
`Speaker N` in the HTML and WebVTT exports. A blank name keeps the id. The
rows appear only when the result has more than one speaker or speaker turns, and
a name typed before a rerun is kept when the same speaker is still there. None
of the three rewrites the transcript: the Text tab still shows what the model
returned, and the `.txt` export is unchanged. The pause markers describe the
silence *between* recognized segments only; silence inside a segment is not
visible to them. The CLI keeps the previous output — a 60 s interval and no
pause markers — since it has no flag for the new settings.

### Desktop application

#### Goal-driven transcription tab

The Transcription tab now opens with **Goal**: speech to text, speech to text +
speakers, speakers only, identify language or detect speech. It is the outcome,
not a native role: the model picker is filtered to the catalog role the goal
needs (`asr`, `diarize`, `langid`, `vad`), so a diarizer is no longer offered
for a text run and the LANGID/VAD models stop being invisible among the 73
transcribers. If the goal's role has no model on disk, the picker is empty, the
hint names the role, and **Get more…** opens the Models tab with that role
filter already set; the run button says the same thing. A pipeline line states
the actual order — one pass when the model diarizes itself, two when a dedicated
diarizer follows the transcriber.

Speaker labels are now part of the speaker goal, not a separate checkbox that
could contradict it: the speaker card appears only for **Speech to text +
speakers** and is where the diarizer is chosen. The text-only goal has no
speaker card. The goal also hides the controls a role ignores: language,
task/window, decoder tuning and the memory probe are only present for the ASR
goals; the language model keeps its allowed-languages field and the VAD model
its window.

The tab is also laid out as a short ordered form — **Audio**, **Model and
language**, **Run options**, **Speaker labels**, then the primary action — with
the decoder tuning behind one collapsed **Advanced settings** disclosure. A
disabled button is no longer a dead end: the line under it names the missing
piece (no model, no file, a file that has since been deleted, a capability
check still running, or a speaker request that cannot be honoured) and where to
get it. A summary under the model restates the run in plain words. **Test
memory** is offered only for ASR, because the probe runs one ASR window and the
other roles have no session to probe.

Speaker attribution is one checkbox, **Add speaker labels**, instead of the old
*Diarization: model default / off / on* picker plus a separate **Diarizer**
picker. A model that attributes speakers itself satisfies the request in one
pass (`WithDiarize` on); a model that cannot shows a dedicated **Diarizer
model** picker, preselects the only downloaded one, and the plan line names the
two passes. With no diarizer downloaded the run is refused before it starts
rather than returning every segment as `Speaker 0`, and **Get a diarizer…**
opens the Models tab filtered to the diarize capability. The checkbox is not
offered at all for a model that reports no segment timings, and the note in its
place explains why.

This is the recipe layer the existing roles can actually support today. It is
not a free-form step editor, and no multi-role combined run is exposed. The
pre-ASR VAD trim is an opt-in Advanced step, and the speaker join prefers the
transcriber's word timings (falling back to the segment overlap); neither is a
claim of measured accuracy.

The goal and the opt-in Skip silence choice are now written to
`ui-settings.json`, beside the last-run models, the compute choice and the
export options. Both are restored before the model picker is built, so
reopening the app starts on the role you last chose and with the VAD choice you
left. The VAD alias is remembered too; a model that is no longer on disk falls
back to the first downloaded VAD model, and with none the option stays on and
the run stays refused instead of being silently switched off. An unknown goal
falls back to speech to text. The model last run is remembered per goal, so
switching from "Speakers only" back to "Speech to text" restores that goal's
text model rather than the diarizer selected a moment ago.

#### Dedicated diarizer

(See Model roles / Transcription — a model that cannot attribute speakers itself
can be paired with a dedicated DIARIZE-role model. The **Diarizer** picker is
offered only when the transcriber reports at least segment timings; 37 of the 73
ASR aliases declare no timestamps. Under the picker, a plan line names the two
models. A warning quotes the diarizer's catalog record when the chosen language
is not among its declared languages. A chained run is two visible phases: pass
one covers 90% of the bar, the status says **Diarizing…** while the second pass
runs, and the bar holds at 95% until the diarizer returns. The service exposes
`TranscriptionPhase` through the progress callback. The join is this app's, not
the library's — transcribe.cpp has no combined ASR+diarizer entry point — and
it is heuristic; no accuracy claim is made. The word-level join (each word takes
the turn that overlaps it most; the segment takes the speaker of most of its
words) is still a heuristic, not a verified alignment: the words are the
decoder's, the turns are the diarizer's, and the two can disagree. A segment
with no words, or whose words overlap no turn, falls back to the old
segment-level rule, so a model without word timestamps behaves as before.)

A model that can also attribute speakers (MOSS, granite-speech-4.1-2b-plus) can
now be explicitly asked to do so from the app: `DiarizeMode` is no longer
hardcoded to the model default. The tab has a diarization picker (model default /
off / on), shown only for a model that transcribes *and* can diarize. The run
button is also named for the model's role: Transcribe, Diarize, Identify
language or Detect speech.

#### Opt-in VAD trim

(See Transcription — `transcribe <audio> --vad silero-vad-v6.2` runs a VAD model
first and transcribes only the speech intervals, off by default. Measured on a
single clip: a 500 ms merge gap split the clip into four cues and one decoded as
"IS NOT" instead of "ask not"; at 1 s it merged back into one cue and the
sentence was right. A second measurement on this machine (CPU, JFK plus
synthetic silence and noise, Parakeet TDT 0.6B and Whisper large-v3-turbo, both
Q5_K_M) found Whisper producing phantom "Thank you." over silence and noise
without VAD and not with it; Parakeet produced no phantom text either way. One
machine, two models, one language — not a general accuracy claim. A file with no
usable speech ends with a status saying so, not with a copyable error: no error
report, no log entry and no history entry are produced. The CLI's `--vad` remains
the reference; the desktop app's Advanced settings of an ASR goal offer **Skip
silence with a VAD model**, off by default, with a VAD model picker and **Get a
VAD model…** opening the Models tab filtered to the `vad` role. The VAD model is
disposed before the ASR model is loaded, so only one model is in memory at a
time. The status after a run names the VAD model used, and the saved history
records it; a restored run names it too.)

#### Models tab

The catalogue already carries upstream's `role` field, but the GUI never read it:
the 73 ASR entries, the dedicated diarizer, the language identifier and the VAD
model looked alike, and nothing said which was which. The role is now read and
shown under the alias for the three non-ASR models — ASR is the ordinary case
and stays unlabelled — and a **Role** filter narrows the grid to speech to text,
diarization, language identification or speech detection. The detail pane names
the role and says it comes from transcribe.cpp's catalog, while the loaded model
reports its own role. This makes the existing LANGID and VAD support
discoverable without adding a model or an algorithm. The role filter uses the
catalog, so it works before a download; a model with no record is hidden while a
role is set, because unknown is not the role asked for.

The grid is filterable by alias, family, size, licence or what is on disk, with
per-row download, measure and delete. It can time a model on audio you choose:
one discarded warm-up and three timed passes, the best kept, in memory for the
session only. Diarization support is a third state — `?` until a model has
actually been loaded and asked.

A download can be cancelled from the Models tab: `ModelStore.Resolve` takes an
optional `CancellationToken`; the token reaches the HuggingFace metadata
lookups and the chunked body copy, so a transfer stops at its next chunk
instead of at the end. The partial file is deleted in the same `finally` that
already cleaned up after a checksum mismatch, so a cancelled download caches
nothing truncated and can be retried. The Models tab adds **Cancel download**,
enabled only while a download runs. It reports *cancelled* rather than *failed*,
and the row returns to its idle state so the same alias can be started again.
This is the first caller that passes a token: the CLI still resolves models
without one and keeps its previous behaviour.

The diarization check skips what the catalog already answers: upstream's
catalog records `capabilities.diarize` for every model — four supported, the
rest not. *Check diarization* loaded each downloaded model regardless, so a
model the catalog already records as "no" was loaded only to re-ask an answered
question. The check now loads only what could change the answer: models the
catalog records as supported — the four it marks `verified: false` — and models
it records nothing about. Rows already checked in the session are skipped too,
and the status says how many were skipped and why.

Download feedback and an empty detail pane on the Models tab: the two progress
bars at the bottom shared one visibility rule, so the empty benchmark bar sat on
top of the download bar for the whole download; each now shows only for its own
action. A downloading row said nothing about itself — the button read "Download"
and only the far-away bar moved — so the row now carries its own state: the
button reads "Downloading…", a bar appears beside it, and the status line names
the model and the percentage. And the detail pane reserved half the window while
nothing was selected, which read as a broken pane; it now shows a line saying to
select a model.

#### Desktop review tools

The result is now something to review, not only to export. Each row of the
Segments grid has a play button: it plays that segment's audio with `ffplay`
(shipped with ffmpeg, but a separate executable; its absence is reported in the
status). Starting another segment stops the first. This is not an editor —
playback does not follow the cursor and the text cannot be changed.

The Text tab is a read-only text box with **Find next** over a search box,
wrapping and case-insensitive; the selection is the match. **Copy + time**
writes one `[hh:mm:ss] Speaker: text` line per segment, using the names given to
the speakers. The service now records the audio file's length in the result, so
the HTML `audio:` line is the real duration instead of `unknown`, and the
History tab shows a **Length** column. A run restored from an older history
entry that did not record it keeps saying `unknown` rather than guessing.

The decoder-language picker names each language beside its code: the list still
comes from the loaded model, and the value passed to the run is still the code
the model reported. What changes is the label: `fr` now reads `fr — French`,
and `auto` reads `auto — detect the language`. The names are the app's table of
the codes the Whisper family uses; a code outside it keeps its bare form, so an
unrecognised language is not given a guessed name.

Video containers are accepted by the file picker and by a drop: the
Transcription tab's **Browse…** dialog and its drop handler now accept the
audio track of `mp4`, `m4v`, `mkv`, `mov`, `avi`, `webm` and `3gp` files,
along with `aac`, `opus` and `wma` audio. `ffmpeg` already decoded these — it
is asked for raw 16 kHz mono PCM, so no video stream is selected — but the
picker filtered them out and a drop of one was refused before the decoder saw
it. Each listed extension was decoded with the loader's own command rather than
assumed from the container name. A container with no audio track still fails in
the loader with `ffmpeg`'s error.

**Copy** writes the whole transcript to the clipboard: it sits beside **Export**.
It writes the text the Text tab shows, unchanged, to the clipboard and confirms
it on the status line; it does not build a new format. Selecting a passage in
the Text tab still works for copying part of a result, and the button is the
shortcut for all of it.

A vocabulary field for the models that declare the feature:
`transcribe_run_params` has carried a vocabulary list all along (`vocabulary` /
`n_vocabulary`, gated by `TRANSCRIBE_FEATURE_VOCABULARY`), and the wrapper did
not expose it. `RunParamsBuilder.WithVocabulary` now marshals the terms as UTF-8
in priority order, copies them into unmanaged memory and frees them with the
builder; blank terms are dropped. The Transcription tab has a **Vocabulary**
box, one term per line, shown while the selected model reports the feature (an
unloaded model keeps it visible). It applies to offline runs; the CLI has no
flag. The honesty limit is upstream's: a model without the feature ignores the
list with a native warning, and this project has not measured how much a
vocabulary changes a transcript. The page says so instead of promising better
accuracy.

Point at the accuracy figures that exist instead of saying there are none: the
Models banner and the grid tooltips used to lead with what this project has not
measured. They now say where the useful numbers are: the **WER** column quotes
transcribe.cpp's own headline error rate, and each cell's tooltip names the
metric, dataset, split and language. The figures still mix WER, CER and DER
across datasets, so they narrow the field but are not one ranking, and `Measure`
reports speed on your audio only. Two links make the source reachable: the
banner opens transcribe.cpp's per-model accuracy tables at the pinned revision,
and the detail pane opens the selected model's Hugging Face card with its full
quant table and language matrix. No new measurement is claimed.

#### Compute and devices

Only offer backends and devices that can actually run: the Backend picker listed
all seven request values on every machine: Metal on Linux, CUDA and ROCm without
the matching build, and CPU (accelerated) even when no host accelerator was
registered. An unavailable backend could only fail at load, and CPU
(accelerated) without an accelerator just fell back to plain CPU. The list now
comes from the native `BackendAvailable` probe and contains Auto plus the
backends this build and machine can satisfy. CPU (accelerated) is kept only when
an ACCEL device (BLAS/AMX) is actually registered. If the probe itself fails,
the full list is shown with a hint saying why.

The Device picker is narrowed in the same way: only devices the selected backend
accepts are offered. A pin that the new backend rejects is cleared back to Auto
when the backend changes. The devices grid still shows the full inventory, and
its Type column now reads **GPU**, **iGPU**, **CPU** or **accelerator** instead
of `DeviceTypeGpu`. A saved backend that is not available at launch leaves Auto
selected and stays in the file, like a missing device id.

Auto is a device choice, and the compute choice is remembered: the Settings
tab's Device picker had no Auto row: "Let the backend choose" was only a
placeholder, shown while nothing was selected. Once a device was picked there was
no item to select to go back, so the only way to unpin it was to restart the
app. **Auto — let the backend choose** is now the first item in the list. The
Backend picker uses plain labels — **Auto**, **CPU**, **CPU (accelerated)**,
**Metal**, **Vulkan**, **CUDA**, **ROCm** — instead of the enum members'
`BackendAuto` spelling.

The backend and device are also remembered between launches, in
`ui-settings.json` beside the log. The backend is stored by name and the device
by its stable `DeviceId` — the runtime handle is valid only in the process that
enumerated it. A saved device that this launch no longer enumerates leaves Auto
selected and its id in the file, so a device that comes back is used again. A
line under the pickers now says that a change applies to the next run, is
remembered for the next launch, and needs no Save button.

The Settings compute panel says it is optional: the backend and device pickers
are unchanged, but a line under them now says that `Auto` is the default and
that the panel exists to force a backend or pin a device. It also names the
backends this build and machine report as available, so the seven-item list no
longer reads as a choice that must be made. The availability comes from
`Backends.BackendAvailable`; when that call fails, the sentence without the list
is still shown.

#### Remembered configuration and navigation

File dialogs reopen in the last folder used: the **Browse…** dialogs on the
Transcription, Batch and Models tabs, and the two export dialogs, now start in
the folder the last picker used. Picking a file or choosing where to export
records that folder in `ui-settings.json` beside the log, in the same file that
holds each tab's last model and the export options; none of the sections erases
another. A folder that no longer exists makes `LastDirectory` return null for
that launch, so the dialog keeps the platform's own default rather than failing;
the path is left in the file, so a folder that comes back is used again. Only a
local path is recorded: a selection whose storage item has none leaves the
previous folder alone.

Each tab reselects the model it last ran: the pickers opened on the first alias
alphabetically, so a reader who uses one model had to pick it again on every
launch. Each tab now records the model a run actually started with, in
`ui-settings.json` beside the log, and reselects it when the picker is built.
Picking a model and not running it is not recorded. A recorded alias that is no
longer offered — deleted, or, on the Streaming tab, no longer passing the
streaming filter — is ignored and the first entry is selected; a missing or
unreadable settings file falls back to the same first entry. The file holds
only this note: no model, backend or device selection is persisted beyond it.

Lock the settings during a run, and report the run that actually started: the
Transcription tab now disables its settings while a transcription or a memory
probe is in flight. A run already worked from the values captured at its start,
so an edit made during it changed nothing the run did — but it changed what the
reader believed it did, and the error report read the pickers at the moment the
failure was caught. That is how a report could name a window or a model that
had never been used. The run now keeps its `TranscriptionOptions` and model
alias as a snapshot. The error report, the result's provenance and the history
entry are built from that snapshot; the live device and memory lines are still
re-read at report time. The tab's settings are disabled through
`CanEditSettings` for both the run and the probe.

Icons, page headings, and a Batch grid that uses its space: the six tabs and the
actions inside them now carry Material Design icons, and each tab opens with an
icon, its name and a one-line description of what it is for. The icons come
from `Material.Icons.Avalonia` (MIT) and are decorative: every action keeps its
text label and its accessible name. The Transcription result tabs carry icons
too. The Batch results grid now takes the height left over rather than sitting
under a star-sized spacer, which had left only its column headers visible at the
bottom of an empty window.

An About section, with the app's version and whose the native work is: the
Settings tab ends with **About**: the app version read from the assembly (the
same number the release archive is named after, taken from
`build/WRAPPER_VERSION`), a line saying that the native library is transcribe.cpp
by its own authors and that this project only binds and packages it, and the two
repository links as selectable text. The native version was already shown under
**Backend Version**; the section points at it rather than repeating the number.

#### History

(See New features — Local history.)

#### History management: bulk delete, total size, opening the folder

The tab listed and deleted one entry at a time, which is fine for a handful and
tedious for a year of runs. The grid now takes a multiple selection and gains
**Delete selected** and **Delete all**. One row is still deleted at once, like a
model in the Models tab; more than one asks first, because a transcript cannot
be downloaded again — the only way back is re-transcribing audio that may have
moved. The confirmation is inline in the tab rather than a modal: the app has no
dialog infrastructure, and inline state is testable in the headless suite.

The status line now counts the entries and their size on disk
("12 saved transcription(s), 1.4 MB on disk"), which is what a delete is meant to
reclaim. **Open folder** hands the history directory to the file manager through
Avalonia's storage provider, for what the tab does not do; it reports "does not
exist yet" rather than failing when nothing has been saved.

Tests: the view model's bulk paths (ask, confirm, cancel, single row immediate,
size text) and one headless test that selects two rows through the real DataGrid
and checks the selection reaches the view model — the plumbing a silent failure
would hide.

### Streaming

#### Memory and model capabilities

The streaming tab bounds memory by closing the stream into utterances: a live
stream's memory grows with its audio — measured at roughly 2.8 MiB per second of
the current utterance on one machine and model, because the native stream keeps
the current utterance and a family that re-decodes from the start on every feed
grows with it (`docs/streaming-bench.md`). The tab fed one utterance for the
whole session, so a long stream grew without bound and reached the native ~82 s
CPU abort sooner. A new **Utterance (s)** field, default 30 s, finalizes the
stream, resets it, and begins a new utterance on the same model at that
interval. The committed text of each closed utterance is kept and prepended to
the next, so nothing already transcribed disappears; the model loses its audio
context across the boundary, and the accuracy cost of the interval is not
measured. `0` keeps one utterance for the whole session, which is the previous
behaviour.

The streaming tab refuses a model that upstream calls streaming but the machine
says has no ASR stream: Sortformer (`diar_streaming_sortformer_4spk-v2.1`) is
recorded upstream as `streaming.supported = true`, but that flag covers its
streaming *diarization* API; this tab runs the ASR stream, which the loaded
model reports it does not have. Upstream and the machine can therefore disagree,
and the tab used to keep the model in the picker under a "does not support
streaming" warning. The picker now reads the machine's answer once a model has
been checked — from the capability cache shared with the Transcription tab —
and leaves out a model the machine reports cannot stream, selecting the next
one. Start is still gated on that same answer.

A model deleted while its streaming capabilities are read drops out quietly: the
Streaming tab reads the selected model's capabilities when it opens. A model
deleted between the picker listing it and that read failed with
`ErrFileNotFound` and was written to the log with a full stack trace — for a
file the reader had already removed. The read now notices the file is gone,
re-reads the cache so the model leaves the picker, and logs nothing: a deleted
file is not a capability failure. A model that is present but cannot be loaded —
a corrupt or foreign GGUF — is still logged as before.

The streaming tab's picker offers only models that can stream: the picker listed
every downloaded model, MOSS — the default — among them, and MOSS cannot
stream. Choosing it and pressing Start was refused by the native library with
`ErrNotImplemented`, which came back as a status line. The picker now leaves out
the models upstream records as unable to stream (`streaming.supported = false`),
reading the same pinned catalog the Models tab's capability filter does; a model
upstream says nothing about is still offered, because unknown is not a no.
Start is still gated on the loaded model's own answer for the models that
remain, so a model this machine cannot stream is refused with a reason instead
of a failed run. With only MOSS on disk the picker is empty and the line under
it points at the Models tab rather than starting a run that cannot work.

The streaming tab refuses a model that cannot stream: Start is gated on the
model's streaming capability (the loaded model's answer when checked, otherwise
upstream's pinned catalog entry). A model that declares nothing is not blocked.
When the selected model cannot stream, the button is disabled and a line under
it says why and points at the Models tab.

#### Text, logging and extensions

Clear, selectable text, family extensions and log: the committed and tentative
areas filled up over a session with no way to start the display over. A Clear
button beside Stop empties both. It does not reset the native stream: the
committed prefix is append-only, so a clear during a run hides what was
committed up to the click and shows what comes after it, and the model keeps the
audio context it already has. After a run, Clear just empties the two panels.

The transcription result and the streaming committed/tentative areas were plain
`TextBlock`s, which draw text but take no selection. They are
`SelectableTextBlock`s now: drag for a range, double-click a word, triple-click
for all of it, Ctrl+C to copy, and a right-click Copy flyout from the Fluent
theme. Nothing in the wrapper changed; the text is still produced by the native
run or stream.

The family-extension fields (Moonshine decode interval, Parakeet
attention/buffered context, Voxtral delay tokens/interval) started empty, and an
empty field is not "off": the extension is left off the run entirely, so the
model's own default applies. Nothing said so, no default was shown, and there
was no way back to that state once a field was filled. Each field now carries a
`(model default)` placeholder, a Reset button clears them all (enabled only
when something is set), and the tooltips state what the knob does and what the
default is. The wrapper's `*ExtBuilder` types now expose the values the native
`*_ext_init` sets — read from the initialized struct, not written by hand — and
a test pins them at the -1 "model default" sentinel the interop headers
document.

A failure the UI catches was turned into a line of status text and nothing
else: no type, no inner exception, no stack trace, and the status line cannot be
copied. Every catch that reports a failure now also appends it, in full, to
`<cache>/../logs/ui.log` (beside the `models` directory), and the status message
names that path. The file is appended to and never rotated. The app still has no
other log: Avalonia's `LogToTrace` goes to a Trace listener that nothing
attaches.

The transcription tab and the streaming tab each read the default model's
capabilities when they are built. With a cache per view model, that loaded the
same 700 MB file twice at once. On a machine already short of memory the
doubled peak was enough for the kernel's OOM killer to take the app — verified
in the kernel log (`global_oom`, `Killed process … anon-rss 1,491,572kB`). The
two tabs now share one `ModelCapabilityCache`, so a caller that asks while a
load is in progress joins it instead of starting another. This lowers the
startup peak to one model; it does not make the app safe on a machine that is
already out of RAM.

#### Measured streaming numbers

The wrapper had no real-time figures at all. `docs/cli.md` omits its timing
lines by choice, and every streaming test is a `SkippableFact` that returns
early on `Status.ErrNotImplemented`, so nothing had established whether a
stream keeps up with live audio. Added `samples/StreamingBench` and
[docs/streaming-bench.md](docs/streaming-bench.md), which records what it
measures and, just as importantly, what it does not.

Findings, on one machine, from `moonshine-streaming-tiny-Q8_0`:

- The incremental API behaves as documented: first partial text at 37–74 ms and
  first committed word at 134–221 ms.
- The model default does not keep up. Over 66 s of audio on the CPU backend the
  worst single `Feed()` took 11 248 ms against a one-second chunk, and RTF was
  1.224. A decode interval cut that worst feed to 1614 ms and RTF to 0.783,
  with an identical transcript; `WithCommitPolicy(StablePrefix)` was similar.
  Setting one of the two is not optional for a live pipeline.
- RTF degrades as a stream grows: 0.35 at 33 s, 1.280 at 132 s on the same
  hardware and model, because per-feed cost climbs with accumulated context and
  never returns to its starting value. A short clip flatters the number.
- On the CPU backend, a stream of about 88 s of audio aborts the process:
  `GGML_ASSERT(i01 >= 0 && i01 < ne01) failed` in `ggml-cpu/ops.cpp:5015`, an
  out-of-range KV-cache index. It is an abort inside the native library rather
  than a status code, so `StreamSession.Feed` never returns and no `try`/`catch`
  in .NET intercepts it. Reproduced with a decode interval, with `OnFinalize`,
  and on Vulkan at 132 s; not fixed by raising the session context to 16384 or
  32768. This is upstream behaviour in transcribe.cpp 0.2.4, not something the
  wrapper can catch or work around in-process.

Documented rather than changed: the crash and the RTF growth need a fix in
transcribe.cpp. A live service should isolate the transcriber in a child
process it can restart. Only the Moonshine family was measured, only at a 1000
ms chunk, and on tiled rather than real audio — all stated on the page.

### Distribution and maintenance

#### Memory and audio loading

Peak memory no longer scales with the audio twice over: two allocations in the
audio path each held a second full-size copy of the audio alongside the result,
and both are on the way in for every transcription.

Fixed:

- The ffmpeg fallback fed the decoded PCM through a pipe into a `MemoryStream`,
  then converted it to `float[]`. A pipe carries no length, so the whole stream
  had to be buffered before its size was known, and the `MemoryStream` held up
  to three full-size copies at once: its growth buffer, the `ToArray()` copy, and
  the `float[]` being filled next to both. Measured peak RSS of the CLI for 30
  minutes of audio: 610 MiB, against 299 MiB for a WAV read directly. ffmpeg
  now writes to a temporary file, whose length is known before allocating, so
  the `float[]` is the only large allocation — the same input now peaks at
  274 MiB, within 5 MiB of the direct reader. The temp file is always removed,
  and a temp directory that cannot be written now reports one line like every
  other load failure instead of a .NET stack trace.
- `PcmExtensions.ReadWavToPcm` read the entire data chunk into a `byte[]` and
  only then converted it, holding the audio twice: once as 16-bit integers, once
  as floats. For 30 minutes that was 164 MiB allocated for a 109 MiB result
  (1.50x, all on the large object heap); it is now 109 MiB for 109 MiB (1.00x),
  because the reader converts 64 KiB at a time.
- The CLI's window loop copied every window into a fresh `float[]` before
  calling `Session.Run`, which already takes a `ReadOnlySpan<float>`. A 300 s
  window is 19 MB, so each window was a large object heap allocation that lived
  only for the call. Peak RSS on 451 s of audio: 516 -> 498 MiB.
- `StreamSession.Feed` rented a 48-byte scratch struct from `ArrayPool` and
  pinned it with a `GCHandle` on every call, while `Complete()` and
  `GetCurrentText()` used `stackalloc` for the same struct. Now consistent
  (94 ns -> 12 ns per feed). This one is a consistency and allocation fix, not
  a performance claim: at 100 ms chunks it is 0.0008% of a second of audio.
- A cancellable `Run` (or `Batch.Run`) installed its token as
  `SetAbortCallback(() => ct.IsCancellationRequested)`, allocating a closure
  over the token, a second delegate to wrap it, and a third for the matching
  `ClearAbortCallback` — on every call. The token is now stored and a single
  interop delegate, created once per session, reads whichever abort source is
  current. Measured 89 bytes/call -> 0 with the delegates forced to escape. This
  closes the long-standing `FINDINGS_OPEN.md` §4.3.

Also cleaned up, on the way:

- The ffmpeg invocation left a `RedirectStandardOutput = true` behind when its
  output moved from a pipe to a file: .NET created the pipe and nothing drained
  it. It was dead code rather than a live hang — with that command line ffmpeg
  writes 0 bytes to stdout — but leaving it would have reintroduced a hang that
  no test catches the moment a future change made ffmpeg write there. ffmpeg is
  now also run with `-nostdin`, so it cannot consume the user's keystrokes or
  block on an input stream nobody feeds.
- `Session.GetLimits` and `Model.GetCapabilities` allocated their native struct
  with `Marshal.AllocHGlobal` while every other struct-shaped call goes through
  `StackAllocHelper`. Now consistent; both structs (56 and 32 bytes) use the
  stack path. A consistency change, not a performance one.

Corrected:

- The XML doc on `Session.Run` said it returns a `Transcript` with "FullText
  and DetectedLanguage eagerly loaded" and told the caller to call
  `ReadSegments()`, `ReadWords()`, `ReadTokens()` for the rest. `ReadResults()`
  has always populated segments, words, tokens and speaker segments
  unconditionally, so the doc described an opt-in API that did not exist and
  invited callers to re-read rows the returned `Transcript` already holds. The
  doc now says what happens. The eager loading itself is unchanged and intended:
  it costs 2.0 µs, against seconds of inference.
- The README did not mention that the ffmpeg fallback now needs a writable
  temporary directory.

#### CLI first-run robustness

`transcribe` is what most people run first, and the paths a new user hits before
any model is loaded were untested. They are now covered, and five of them no
longer end in a crash, a hang or a needless download.

Fixed:

- A file that is not audio (a text file named `.wav`, a truncated file) ended
  the process with a .NET stack trace and exit code 134. It now produces one
  actionable line.
- `--out` into a directory that does not exist did the same. The parent
  directory is now checked while parsing, and a permission failure is reported
  instead of thrown.
- `--chunk 1` looped forever: consecutive windows overlap by 1 s, so a 1 s
  window never advanced. A window that leaves no room for the overlap is now
  rejected, with the smallest usable value in the message.
- The model was resolved (and downloaded — 667 MB for the default alias)
  *before* the input file, the flags and the compute choice were checked. Every
  check now happens first, so a mistyped filename or a `--backend cuda` on a
  machine without CUDA costs nothing.
- An unknown option was ignored: `--formt json` silently wrote the plain format.
  Unknown options, an extra positional argument, an unusable `--chunk` and an
  empty `--lang` are now reported.
- A HuggingFace spec naming a file in a subdirectory
  (`owner/repo/q4/model.gguf`) could never resolve and reported the file as
  "not found": only the bare file name was compared against the repo listing.
  The full path is accepted too.
- The README claimed that pinning `@<revision>` in a HuggingFace spec makes a
  later run offline. It does not: a spec carries no sha256, so the hash is read
  from the HuggingFace metadata on **every** run. Only the curated aliases are
  offline from the second run on, because the shipped manifest pins their
  revision *and* their hash. The README now says that.

Added: test coverage for the CLI (argument parsing, window/overlap math, audio
loader, plain/WebVTT/JSON writers, model manifest, download and sha256
verification with a stubbed HTTP handler, the command in process, and the real
executable end to end); the CLI assembly goes from effectively no coverage to
~92% line coverage (224 -> 360 tests). The README's "All options" block had
drifted from `transcribe --help` (missing `--backend`, `--device` and
`--list-devices`); a test now compares the two. A "Speaker diarization" section
in the README: the four ways to ask for it (capability probe, per-run toggle,
batch, CLI), verified against the MOSS diarization model, and the one that is
not available — the streaming API, whose upstream
`transcribe_stream_params` has no `diarize` field in transcribe.cpp v0.2.4.

#### Release assets: SBOM and checksums

Every GitHub Release now attaches `TranscribeCppSharp.sbom.spdx.json` (the SPDX
SBOM the `sbom` job already produced) and `SHA256SUMS.txt` — one `sha256sum`
line per shipped file, computed over the exact bytes uploaded — so a download
can be verified. v0.4.0 was published before this and had both attached by hand.



## [0.4.0] - wrapper release

### Desktop app: self-contained archives per platform

`TranscribeCppSharp.UI` was documented as source-only ("no installer, no published binary,
no NuGet package"). It now also ships as a self-contained archive per platform, attached to
the GitHub Release by a new `pack-ui` CI job:

`TranscribeCppSharp.UI-<version>-<rid>.zip` for `win-x64`, `linux-x64`, `linux-arm64`,
`osx-arm64` and `osx-x64`. Each archive carries the .NET runtime and the matching native
transcribe.cpp build, so no SDK is needed. `TranscribeCppSharp.UI.csproj` injects the per-RID
native (the same mechanism the CLI uses) and now follows the wrapper's SemVer.

What the archives are not, stated plainly: **not code-signed** (Windows SmartScreen and macOS
Gatekeeper will warn; there is no installer and no notarization), and **not bundled with
`ffmpeg`**, which the app still needs on `PATH` for any non-WAV input and for the microphone.
All five RIDs were published locally and each archive carries its matching native
(`libtranscribe.so`, `libtranscribe.dylib` or `transcribe.dll`); only the Linux x64 archive
was launched. CI builds the archives but does not launch them on their target OS. There is
still no NuGet package for the app.

Follow-ups after inspecting the first archives:

- **Windows opened a console window.** The project used `OutputType=Exe`, so the released
  `.exe` had the console PE subsystem and showed a black window beside the GUI. Now `WinExe`
  (GUI subsystem); it is the same executable on Linux and macOS. This was invisible through
  `dotnet run` in a terminal, which is why it shipped unnoticed — it took inspecting the
  built `.exe` to see it.
- **The archives carried no licence at all.** The native injection glob was `native/*`, so
  the `licenses/` subdirectory the native release ships (ggml, miniz, Silero VAD, ...) was
  dropped, and a plain publish does not add the `README`/`LICENSE` that NuGet packing does.
  The glob is recursive now and the project `LICENSE` and `README.md` are copied into the
  output, so a distributed archive carries both.
- **macOS ships a bare executable, not a `.app`.** No `Info.plist`, no code signature, so
  Gatekeeper quarantines it like any unsigned download. Documented rather than fixed: a real
  bundle (and signing) is a separate piece of work.

### One icon across every surface

The project already had an identity — a signal-teal waveform on the dark
"listening-room" ground, drawn once as the docs header logo. This adds the square
form of that same mark and puts it on every surface that had none: the NuGet
packages (`PackageIcon`), the Windows `.exe` of the CLI and the desktop app
(`ApplicationIcon`), the desktop app's window icon (title bar and taskbar), and
the docs favicon, README and docs home page.

No new identity was invented: the two colours are the ones already declared in
`docs/_sass/color_schemes/waveform.scss`. `docs/assets/images/icon.svg` is the
only authored file; `scripts/generate-icons.sh` derives the PNGs and the
multi-resolution `.ico` from it, so no committed bitmap can drift from the vector.

### Bind transcribe.cpp v0.4.0 (roles; diarize/langid/vad; backend allowlist)

The pinned upstream version moves from v0.3.0 to v0.4.0 (released 2026-10-12;
v0.3.1 in between was a small release). Everything below is upstream's work; this
change re-binds the wrapper to their release, regenerates the P/Invoke surface,
and migrates the wrapper for the behaviour that changed. The wrapper's own version
moves to `0.4.0` too, because the C# API changes are breaking.

Native ABI, verified by diffing the two public headers:

- **Additive at the symbol level**: no function removed, no existing enum value
  changed, and only one new public struct (`transcribe_backend_init_params`).
  Four new functions (`transcribe_model_roles`, `transcribe_allowed_backends`,
  `transcribe_init_backends_ex`, `transcribe_backend_init_params_init`) and 21 new
  enum constants.
- One **removal**: `transcribe_sortformer_stream_ext` and its struct
  `SortformerStreamExt` are gone (the Sortformer preset moved to
  `transcribe_diarize_params`, the DIARIZE_RUN extension slot).

Upstream 0.4 introduces **roles**: a model serves one or more of ASR, DIARIZE,
LANGID and VAD, fixed at load. What that means for this wrapper:

- `TranscribeRole` and `Model.Roles` (`transcribe_model_roles`).
- **Diarization is a role of its own.** A Sortformer model no longer runs through
  the ASR session — `Model.CreateSession` throws `UNSUPPORTED_ROLE` — and there is
  no streaming diarization. New offline `DiarizeSession` (with
  `SortformerDiarizeExtBuilder` for the preset). The old
  `SortformerStreamExtBuilder` and `StreamParamsBuilder.WithSortformerExt` are
  removed, and the desktop app's streaming "Sortformer preset" control with them.
- **New `LangIdSession` and `VadSession`** (`Model.CreateLangIdSession` /
  `CreateVadSession`), with their parameter builders and result records.
- **Capabilities are ASR-only.** `Model.GetCapabilities` now throws
  `UNSUPPORTED_ROLE` on a model without the ASR role instead of returning a zeroed
  struct; the UI capability probe reads `Roles` first.
- **Backend allowlist**: `BackendMask`, `Backends.InitDefault(BackendMask)`,
  `Backends.Init(dir, BackendMask)`, `Backends.AllowedBackends`.
- New status codes **20** (`UNSUPPORTED_ROLE`) and **21** (`INPUT_TOO_SHORT`).
  They flow through `TranscribeException` via the native status string.
- Behaviour changes that need no wrapper work but are worth knowing: non-finite
  audio (NaN/±Inf) is rejected with `INVALID_ARG`, a stream whose family hook
  throws now ends `FAILED`, and host thread-pool failures return an error instead
  of terminating the process.

Tooling and pin:

- `scripts/regenerate-bindings.sh` now vendors and parses `include/transcribe/*.h`
  as well as the root header (`CHeaderDoc.FromDirectory`). The root header does
  not include the sub-headers, so extension, VAD, LANGID and diarize functions
  were generated without their doc comments; the golden test now uses the same
  header set.
- The generator maps a pointer return to `IntPtr`: 0.4's `transcribe_vad_probs`
  returns `const float *`, which mapped to `ReadOnlySpan<float>` as a return and
  failed to build (SYSLIB1051). Regenerating at v0.3.0 is byte-identical.
- `FetchNative --update-hashes` merges into `build/native-sha256.json` instead of
  overwriting it, so older versions keep their checksums.
- Catalog re-pinned to v0.4.0: 76 records (4 new: `parakeet-ultra`, `orukeet`,
  `silero-vad-v6.2`, `lang-id-voxlingua107-ecapa`). The CLI's curated `models.json`
  was left at its 72 aliases in this commit; the 4 new records are curated later
  (see "The four new role models are curated" below).

Verified: full solution builds; 544 Interop and 79 UI tests pass against the 0.4.0
native library (83.6% total line coverage). The three new sessions are exercised
end to end against the real weights — Silero VAD v6.2 (1.2 MB), VoxLingua107
ECAPA-TDNN Q8_0 (27 MB) and Sortformer Q8_0 (139 MB) — which
`scripts/run-integration-tests.sh` now fetches, each pinned to a HuggingFace
revision and verified by sha256. `VadSessionTests`, `LangIdSessionTests` and
`DiarizeSessionTests` cover the role check, info, run, streaming, timings,
disposal, non-finite-audio rejection and mid-run cancellation. The added code is
at 98% line coverage; the remainder is defensive `throw`s on native getters that
a healthy session never returns non-OK from (unreachable without fault injection).
New page: [docs/roles.md](docs/roles.md).

### The CLI and the desktop app follow the model's role

The 0.4 bind left the front ends behind: both only ever created an ASR session,
so a Sortformer — which is in the CLI's curated alias list — crashed the CLI with
an unhandled `UNSUPPORTED_ROLE`, and a langid/vad model could not be run at all.

- **CLI**: `transcribe` reads `Model.Roles` and dispatches. An ASR model keeps the
  transcription path; a diarizer prints speaker turns; a language model prints the
  ranked languages; a VAD model prints the speech segments. A `roles :` line names
  what the model serves. New `--allowed en,fr,de` restricts a language model, and
  `--out` writes a plain or JSON report for the non-ASR roles (`--format vtt` is
  refused with an explanation, since a WebVTT cue is an ASR shape).
- **Desktop app**: the Transcription tab runs the model's role and shows the
  result, with a `runs:` line under the picker, a **Languages** grid for a
  language model and a **Speech** grid for a VAD model (a diarizer fills the
  existing Speakers grid). A language model also gets an **Allowed languages**
  field. The Models tab's *Check diarization* now asks the DIARIZE role as well
  as the ASR feature, so a Sortformer reads *supported*.
- **Long-form audio, honestly.** VAD is `chunked-unbounded` upstream, so the CLI
  and the app score it window by window and union the intervals across the seams
  (memory is one window, not the file; `--chunk` sets the window). Each window is
  scored independently, so a seam can bridge a short silence a one-pass run keeps
  as a gap: the speech found and its total duration match, the exact boundaries at
  a seam do not. Language identification is a 30 s hard cap, so the head of the
  file is used. Diarization is a hard cap with no streaming entry point and
  per-run speaker ids, so it is run whole and not split — windowing it would
  renumber speakers at every seam.

Tests: `RoleCommandTests` (CLI), `VadWindowingTests` (the merge rules and a
windowed run on ~138 s of synthesized audio) and `TranscriptionServiceRoleTests`
(service) run against the three role weights. 562 Interop + 85 UI tests pass.

### The four new role models are curated

The 0.4 catalog added four models the manifest did not offer, so the roles the CLI
and the app now run could only be reached with a raw HuggingFace spec. They are
aliases now, each pinned to a HuggingFace revision with its sha256:

| alias | role | quant | size |
|---|---|---|---|
| `parakeet-ultra` | ASR (25 European languages) | Q5_K_M | 524 MiB |
| `orukeet` | ASR (25 European languages) | Q5_K_M | 523 MiB |
| `lang-id-voxlingua107-ecapa` | LANGID | Q8_0 | 25 MiB |
| `silero-vad-v6.2` | VAD | F32 | 1.2 MiB |

The manifest goes from 72 to 76 aliases. Two detail-pane rules were relaxed for
models upstream records differently: a language model's headline is an accuracy
(on FLEURS), now shown — `HeadlineAccuracyDetail` and the CLI's catalog section
handle both an error rate and an accuracy — and a VAD model has no language and no accuracy, so an
explicitly empty language list is allowed (a *missing* field is still an error)
and a blank accuracy line is the record, not a broken reader. The WER column stays
an error-rate column: a language model shows a dash there.

### Desktop app: an Avalonia GUI over the wrapper

`src/TranscribeCppSharp.UI` is a five-tab desktop app (Transcription, Streaming,
Batch, Models, Settings) over the same wrapper and the same native library as
the `transcribe` CLI. It adds no transcription logic of its own, so the
documented limits — the thread-safety rule, the native abort on long streams,
the absent CUDA runtime — apply to it unchanged.

It ships as unsigned, self-contained archives (see the entry above): no installer, no code
signature, no NuGet package. The app also runs from a clone, after
`dotnet run --project tools/FetchNative` the same way the CLI does. `CopyNativeLib.targets` now covers the GUI as well, which
it did not used to: the GUI silently fell back to the `TranscribeCppSharp.Native`
package, 90 of the 99 entry points the Interop declares were missing from it, and
every device call in Settings threw.

What it does:

- **Transcription** — audio file, model, language, threads, KV type, context
  size, window length, Whisper prompt and temperature, task and target language,
  speculative-decoding drafts, keep-special-tags. Results as text, segments,
  words or speaker segments; export to `.txt`, `.vtt` or `.json`.
- **Streaming** — live microphone transcription at 16 kHz mono 16-bit PCM, with
  committed text beside tentative text, the commit policy, the stable-prefix
  agreement count, and the family extensions for Moonshine, Parakeet, Sortformer
  and Voxtral.
- **Batch** — a queue of files run one after another against one loaded model,
  exported as `.txt` or `.json`.
- **Models** — the 76 curated aliases, filterable by alias, family, size,
  licence or what is on disk, with per-row download, measure and delete. It can
  time a model on audio you choose: one discarded warm-up and three timed
  passes, the best kept, in memory for the session only. Diarization support is a
  third state — `?` until a model has actually been loaded and asked.
- **Settings** — backend and device, the shared cache directory, the native
  library version, and the devices this build can see. The pickers here reach
  the three transcription tabs; they were displayed and read by nothing before.

Options a model does not have are hidden from the loaded model's own reported
capabilities rather than from its name, and a model that is not downloaded keeps
everything visible with the reason shown — hiding on a guess would hide a working
option. All five views carry automation ids and accessible names.

The desktop app is documented on its own page, [docs/ui.md](docs/ui.md), which
carries a screenshot of each tab, and the documentation home page shows one. The
pictures are generated by [`samples/UIScreenshot`](samples/UIScreenshot), which
runs the real `App` on Avalonia's headless platform with the real Skia renderer
and takes the frame itself — no hand-placed image, and no fabricated result to fill
a frame. They are byte-identical across runs on one machine, so a changed PNG means
the UI changed; they are not reproducible between machines, because the fonts, the
compute devices and the cache counts come from the machine that drew them.

Documented, not changed: the app ranks nothing by accuracy, because this project
publishes no accuracy comparison between models. `Measure` reports speed over
your audio and nothing more. [docs/ui.md](docs/ui.md) has the per-tab detail;
README.md points at it.

Tests: headless Avalonia tests in `tests/TranscribeCppSharp.UI.Tests`, run by
the same integration script on all three CI platforms. They cover the automation
ids, the option-visibility rules, the defaults and the catalogue item's display
states, and they realize the grid rows to read back bindings inside
`DataTemplate`s — a property with no binding fails silently, which is how the
Models tab banner told readers to start with the model marked 'default' while no
row was marked. No test drives the window interactively, and nothing compares
pixels: the screenshot tool is a generator run by hand, not a check, so a visual
regression passes unnoticed and the automation ids are what CI pins down.

### Bind transcribe.cpp v0.3.0 (breaking upstream ABI, additive C# API)

The pinned upstream version moves from v0.2.4 to v0.3.0 (released 2026-10-03).
Everything below is upstream's work; this commit only re-binds the wrapper to
their release and regenerates the P/Invoke surface from it.

Native ABI change, verified against the two upstream artifacts this project
mirrors:

- `transcribe_run_params` grows from 72 to 104 bytes: new `vocabulary` +
  `n_vocabulary`, `prompt` and `prefix` fields (caller-owned strings, copied by
  the library before the call returns). The regenerated `RunParams` C# struct
  matches the new layout, offset for offset (checked by the ABI tests).
- New `Status.ErrOutputRepetition` (19): a greedy decode that started looping
  on the same token block is stopped early. Result-bearing like
  `ErrOutputTruncated` (partial transcript readable, `was_truncated()` true);
  the two codes differ only in why the decode stopped.
- New `Task.TaskInstruct` (2): offline instruction-following via `prompt`,
  gated by the model's `FeatureInstruct`.
- New feature flags `FeatureVocabulary` (7), `FeatureContextPrompt` (8),
  `FeatureInstruct` (9), `FeatureTranscriptPrefix` (10).

C# changes: all additive — one new status value, one new task value, four new
feature values, and four new fields on the marshalled `RunParams`. Nothing was
removed or renamed. Streaming is untouched: `transcribe_stream_params` is
unchanged between v0.2.4 and v0.3.0, so the documented streaming behaviour and
its limits are not altered by this bump.

The wrapper does not (yet) expose `vocabulary` / `prompt` / `prefix` as
`With...` convenience methods; the regenerated struct fields and the enum
values are available, and the run-params builder still covers the pre-existing
knobs (`WithSpecKDrafts` and earlier).

`FetchNative` archive names are unchanged in v0.3.0, so the fetch logic needed
no change; `build/native-sha256.json` gains the v0.3.0 hashes (computed from
the downloads themselves, matching the values upstream publishes) and keeps the
older entries so older commits still fetch.

### Streaming: first measured real-time numbers, and a native crash they expose

The wrapper had no real-time figures at all. `docs/cli.md` omits its timing
lines by choice, and every streaming test is a `SkippableFact` that returns
early on `Status.ErrNotImplemented`, so nothing had established whether a stream
keeps up with live audio. Added `samples/StreamingBench` and
[docs/streaming-bench.md](docs/streaming-bench.md), which records what it
measures and, just as importantly, what it does not.

Findings, on one machine, from `moonshine-streaming-tiny-Q8_0`:

- The incremental API behaves as documented: first partial text at 37–74 ms and
  first committed word at 134–221 ms.
- The model default does not keep up. Over 66 s of audio on the CPU backend the
  worst single `Feed()` took **11 248 ms** against a one-second chunk, and RTF
  was 1.224. A decode interval cut that worst feed to **1614 ms** and RTF to
  0.783, with an identical transcript; `WithCommitPolicy(StablePrefix)` was
  similar. Setting one of the two is not optional for a live pipeline.
- RTF **degrades as a stream grows**: 0.35 at 33 s, 1.280 at 132 s on the same
  hardware and model, because per-feed cost climbs with accumulated context and
  never returns to its starting value. A short clip flatters the number.
- On the CPU backend, **a stream of about 88 s of audio aborts the process**:
  `GGML_ASSERT(i01 >= 0 && i01 < ne01) failed` in `ggml-cpu/ops.cpp:5015`, an
  out-of-range KV-cache index. It is an abort inside the native library rather
  than a status code, so `StreamSession.Feed` never returns and no `try`/`catch`
  in .NET intercepts it. Reproduced with a decode interval, with
  `OnFinalize`, and on Vulkan at 132 s; **not** fixed by raising the session
  context to 16384 or 32768. This is upstream behaviour in transcribe.cpp 0.2.4,
  not something the wrapper can catch or work around in-process.

Documented rather than changed: the crash and the RTF growth need a fix in
transcribe.cpp. A live service should isolate the transcriber in a child
process it can restart. Only the Moonshine family was measured, only at a
1000 ms chunk, and on tiled rather than real audio — all stated on the page.

### Audio loading: peak memory no longer scales with the audio twice over

Two allocations in the audio path each held a second full-size copy of the
audio alongside the result, and both are on the way in for every transcription.

Fixed:

- The ffmpeg fallback fed the decoded PCM through a pipe into a `MemoryStream`,
  then converted it to `float[]`. A pipe carries no length, so the whole stream
  had to be buffered before its size was known, and the `MemoryStream` held up
  to three full-size copies at once: its growth buffer, the `ToArray()` copy,
  and the `float[]` being filled next to both. Measured peak RSS of the CLI for
  30 minutes of audio: **610 MiB**, against 299 MiB for a WAV read directly.
  ffmpeg now writes to a temporary file, whose length is known before
  allocating, so the `float[]` is the only large allocation — the same input
  now peaks at **274 MiB**, within 5 MiB of the direct reader. The temp file is
  always removed, and a temp directory that cannot be written now reports one
  line like every other load failure instead of a .NET stack trace.
- `PcmExtensions.ReadWavToPcm` read the entire data chunk into a `byte[]` and
  only then converted it, holding the audio twice: once as 16-bit integers, once
  as floats. For 30 minutes that was **164 MiB allocated for a 109 MiB result**
  (1.50x, all on the large object heap); it is now **109 MiB for 109 MiB**
  (1.00x), because the reader converts 64 KiB at a time.
- The CLI's window loop copied every window into a fresh `float[]` before
  calling `Session.Run`, which already takes a `ReadOnlySpan<float>`. A 300 s
  window is 19 MB, so each window was a large object heap allocation that lived
  only for the call. Peak RSS on 451 s of audio: 516 -> 498 MiB.
- `StreamSession.Feed` rented a 48-byte scratch struct from `ArrayPool` and
  pinned it with a `GCHandle` on every call, while `Complete()` and
  `GetCurrentText()` used `stackalloc` for the same struct. Now consistent
  (94 ns -> 12 ns per feed). This one is a consistency and allocation fix, not a
  performance claim: at 100 ms chunks it is 0.0008% of a second of audio.
- A cancellable `Run` (or `Batch.Run`) installed its token as
  `SetAbortCallback(() => ct.IsCancellationRequested)`, allocating a closure
  over the token, a second delegate to wrap it, and a third for the matching
  `ClearAbortCallback` — on every call. The token is now stored and a single
  interop delegate, created once per session, reads whichever abort source is
  current. Measured **89 bytes/call -> 0** with the delegates forced to escape.
  This closes the long-standing `FINDINGS_OPEN.md` §4.3.

Also cleaned up, on the way:

- The ffmpeg invocation left a `RedirectStandardOutput = true` behind when its
  output moved from a pipe to a file: .NET created the pipe and nothing drained
  it. It was dead code rather than a live hang — with that command line ffmpeg
  writes 0 bytes to stdout — but leaving it would have reintroduced a hang that
  no test catches the moment a future change made ffmpeg write there. ffmpeg is
  now also run with `-nostdin`, so it cannot consume the user's keystrokes or
  block on an input stream nobody feeds.
- `Session.GetLimits` and `Model.GetCapabilities` allocated their native struct
  with `Marshal.AllocHGlobal` while every other struct-shaped call goes through
  `StackAllocHelper`. Now consistent; both structs (56 and 32 bytes) use the
  stack path. A consistency change, not a performance one.

Corrected:

- The XML doc on `Session.Run` said it returns a `Transcript` with "FullText
  and DetectedLanguage eagerly loaded" and told the caller to call
  `ReadSegments()`, `ReadWords()`, `ReadTokens()` for the rest. `ReadResults()`
  has always populated segments, words, tokens and speaker segments
  unconditionally, so the doc described an opt-in API that did not exist and
  invited callers to re-read rows the returned `Transcript` already holds. The
  doc now says what happens. The eager loading itself is unchanged and intended:
  it costs 2.0 µs, against seconds of inference.
- The README did not mention that the ffmpeg fallback now needs a writable
  temporary directory.

Added:

- Tests for the paths these changes opened up: a WAV payload spanning several
  conversion chunks (both sides of the boundary, and the stereo downmix stride
  across one), a truncated data chunk, the ffmpeg path compared sample-for-sample
  against the WAV reader over 1.28 MB of decoded audio, resample plus stereo
  downmix, temp-file cleanup, the new `StackAllocHelper` overload, and the abort
  source (a token and a user callback staying distinguishable, and switching
  between them without allocating).

### Command-line tool: first-run robustness and test coverage

`transcribe` is what most people run first, and the paths a new user hits
before any model is loaded were untested. They are now covered, and five of
them no longer end in a crash, a hang or a needless download.

Fixed:

- A file that is not audio (a text file named `.wav`, a truncated file) ended
  the process with a .NET stack trace and exit code 134. It now produces one
  actionable line.
- `--out` into a directory that does not exist did the same. The parent
  directory is now checked while parsing, and a permission failure is reported
  instead of thrown.
- `--chunk 1` looped forever: consecutive windows overlap by 1 s, so a 1 s
  window never advanced. A window that leaves no room for the overlap is now
  rejected, with the smallest usable value in the message.
- The model was resolved (and downloaded — 667 MB for the default alias)
  *before* the input file, the flags and the compute choice were checked. Every
  check now happens first, so a mistyped filename or a `--backend cuda` on a
  machine without CUDA costs nothing.
- An unknown option was ignored: `--formt json` silently wrote the plain
  format. Unknown options, an extra positional argument, an unusable `--chunk`
  and an empty `--lang` are now reported.
- A HuggingFace spec naming a file in a subdirectory
  (`owner/repo/q4/model.gguf`) could never resolve and reported the file as
  "not found": only the bare file name was compared against the repo listing.
  The full path is accepted too.
- The README claimed that pinning `@<revision>` in a HuggingFace spec makes a
  later run offline. It does not: a spec carries no sha256, so the hash is read
  from the HuggingFace metadata on **every** run. Only the curated aliases are
  offline from the second run on, because the shipped manifest pins their
  revision *and* their hash. The README now says that.

Added:

- Test coverage for the CLI: argument parsing, the window/overlap math, the
  audio loader, the plain/WebVTT/JSON writers, the model manifest, the download
  and its sha256 verification (with a stubbed HTTP handler, so no 600 MB fetch
  is needed), the command in process, and the real executable end to end. The
  CLI assembly goes from effectively no coverage to ~92% line coverage
  (224 -> 360 tests).
- The README's "All options" block had drifted from `transcribe --help` (it was
  missing `--backend`, `--device` and `--list-devices`); a test now compares the
  two.
- A "Speaker diarization" section in the README: the four ways to ask for it
  (capability probe, per-run toggle, batch, CLI), verified against the MOSS
  diarization model, and the one that is not available — the streaming API,
  whose upstream `transcribe_stream_params` has no `diarize` field in
  transcribe.cpp v0.2.4.

## [0.3.1] - wrapper release

Binds to **transcribe.cpp v0.2.4** (was v0.2.3). No C# API change; this is a
packaging release, so the wrapper takes a patch bump while `Interop` and
`Native.*` move to 0.2.4.

- The `TranscribeCppSharp.Native.*` packages now redistribute the upstream
  v0.2.4 archives. On the native side that means ggml 0.25.3, an upstream fix
  for decode-budget scaling, lower Parakeet memory use, and an offline Voxtral
  patch — all authored upstream by the transcribe.cpp authors.
- **No ABI change**: the upstream Rust FFI file is byte-for-byte identical
  between v0.2.3 and v0.2.4, and the public header differs only by its version
  define and one doc comment. The only visible effect on this package is a
  corrected doc comment on `ItnMode.ItnModeDefault`: upstream v0.2.4 documents
  that `DEFAULT` resolves to **ON** for `sensevoice` (its ITN toggle is the only
  source of casing and punctuation there), while `funasr_nano` keeps the
  upstream `itn=False` default.

## [0.3.0] - wrapper release

Binds to **transcribe.cpp v0.2.3** (unchanged). No C# API change; this is a
packaging + tooling release.

**Packaging (breaking install behavior):**

- `TranscribeCppSharp.Interop` no longer depends on the native runtime
  packages. Previously every consumer pulled all five `Native.*` packages
  (~200 MB) regardless of platform. Add the native package for your RID
  (`dotnet add package TranscribeCppSharp.Native.linux-x64`), or the new
  `TranscribeCppSharp.Bundle` meta-package that pulls the wrapper plus every
  native runtime.
- The wrapper now depends only on the (platform-agnostic) Interop core.

**New command-line tool:**

- `TranscribeCppSharp.Cli` — a `.NET tool` exposing `transcribe`. Published
  RID-specific (SDK 10): `dotnet tool install` selects the package for your
  platform and only that RID's native binaries are embedded; an `any` fallback
  is framework-dependent. Install is a few MB, nothing is downloaded at first
  run for the native.
- Models are never bundled. `--model` accepts a file path, a curated alias
  (72 models across every family transcribe.cpp supports — Whisper, Moonshine,
  Parakeet, Canary, GigaAM, Voxtral, Qwen3-ASR, Granite-speech, MOSS and
  streaming/multitalker diarization, …), or a generic HuggingFace spec
  `<owner>/<repo>/<file.gguf>[@<revision>]`. Downloads use a pinned revision,
  are verified by sha256 (read from the HF LFS metadata) and cached.
- `--list-models` / `--model-info <alias>` show each model's license
  (non-commercial licenses are flagged); `--quant` selects a quantization.
- **GPU by default.** The tool no longer pins the CPU backend: it uses the
  upstream `AUTO` policy (every discrete GPU probed before the integrated ones,
  CPU as last resort) and prints the backend the model actually landed on.
  `--backend <auto|cpu|cpu-accel|metal|vulkan|cuda|rocm>` forces one and
  `--device <n>` pins an exact device (indices from `--list-devices`); a forced
  choice fails loudly rather than falling back silently.
- `tools/UpdateModelManifest` regenerates the model manifest from the
  HuggingFace API.

**Versioning:** `TranscribeCppSharp.Bundle` and `TranscribeCppSharp.Cli` follow
the wrapper's SemVer (this release / the tag); `Interop` and `Native.*` keep
tracking the upstream transcribe.cpp version.

## [0.2.0] - wrapper release

**Breaking API change** (wrapper minor bump per SemVer 0.x): the device-selection
API no longer uses integer GPU indices. Binds to **transcribe.cpp v0.2.3** (was
v0.1.3). Upstream v0.2.0 was a
deliberate pre-1.0 ABI break — see upstream
[docs/migrating-to-0.2.md](https://github.com/handy-computer/transcribe.cpp/blob/v0.2.3/docs/migrating-to-0.2.md).

- Device selection: `ModelLoadParamsBuilder.WithGpuDevice(int)` **removed**
  (obsolete error) — use `WithDevice(BackendDevice)` / `WithDevice(IntPtr)`
  with a handle from `Backends.EnumerateDevices()`. `BackendDevice` now
  carries the runtime-owned `Handle`; `Backends.GetDeviceInfo(handle)`
  resolves metadata for any handle; `Model.Device` reports the loaded
  model's device. `0` is now a selectable device, no longer the auto
  sentinel (omit `WithDevice` for automatic selection).
- New bindings: `BackendRequest.Rocm`, `Feature.Diarization`,
  `RunParamsBuilder.WithDiarize(DiarizeMode)`, `Session.RawText`,
  `Session.ReadSpeakerSegments()` / `SpeakerSegmentCount` (+ batch
  mirrors), `SegmentResult.SpeakerId`, `Transcript.RawText` /
  `Transcript.SpeakerSegments`, `SortformerStreamExtBuilder`
  (+ `StreamParamsBuilder.WithSortformerExt`).
- Regenerated `NativeMethods` from v0.2.3 (`DeviceInfo`,
  `SpeakerSegment`, `SortformerStreamExt`, `RawText`, …); native
  `sha256` hashes for all 5 RIDs in `build/native-sha256.json`.

## [0.1.0] - wrapper release

Wrapper SemVer baseline. This release binds to **transcribe.cpp v0.1.3**.

- First public packaging: `TranscribeCppSharp` (wrapper), `TranscribeCppSharp.Interop`,
  and per-RID `TranscribeCppSharp.Native.*` packages (win-x64, linux-x64, linux-arm64,
  osx-x64, osx-arm64).
- Explicit upstream attribution: the project is presented as bindings + packaging for
  transcribe.cpp, not affiliated with or endorsed by upstream; license texts of bundled
  native components ship inside the `Native.*` packages.
- Native library loading via a `DllImportResolver`: `libtranscribe` and its `libggml*`
  dependencies are resolved at runtime from the NuGet package folder or app output,
  with no `LD_LIBRARY_PATH` required.
- The wrapper's package version is decoupled from the upstream ABI version; the
  Interop/Native packages keep tracking the upstream transcribe.cpp version.

## Upstream version history (transcribe.cpp)

- **v0.6.0** — current version packaged by this project (wrapper 0.6.0).
- **v0.5.2** — packaged by wrapper 0.5.0.
- **v0.4.2** — packaged by wrapper 0.4.4.
- **v0.2.4** — packaged by earlier 0.2.x/0.3.x releases.
- **v0.2.3** — packaged by 0.2.0 and 0.3.0.
- **v0.1.3** — first version packaged by this project.

[0.4.0]: https://github.com/manuc66/TranscribeCppSharp/compare/v0.3.1...v0.4.0
[0.3.1]: https://github.com/manuc66/TranscribeCppSharp/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/manuc66/TranscribeCppSharp/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/manuc66/TranscribeCppSharp/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/manuc66/TranscribeCppSharp/compare/v0.1.3...v0.1.0
