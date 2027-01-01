---
title: Testing
nav_order: 13.5
---

# Testing

The suite has four layers. They answer different questions, and each one stays
cheap enough to run routinely:

| Layer | Question it answers | Where it runs |
|---|---|---|
| Example tests (xUnit) | Does this known input still produce this known output? | Every PR (`ci.yml`) |
| Property tests (FsCheck) | Does the invariant hold for **every** input in the domain? | Every PR (`ci.yml`) |
| Mutation testing (Stryker) | Would the tests notice if the code changed? | Weekly/manual (`mutation.yml`) |
| Fuzzing | Does hostile or malformed input still reach a defined outcome? | Seeded in `InputRobustnessTests`; coverage-guided is not wired |

## Example tests

These are the bulk of the suite: `tests/TranscribeCppSharp.Interop.Tests`
(xUnit v2) for the wrapper, CLI and server, and `tests/TranscribeCppSharp.UI.Tests`
(xUnit v3) for the view models. They are the regression net for behaviour that is
already understood.

## Property-based tests

`FsCheck.Xunit` is used by the interop, voiceprint and dictation test projects,
which run xUnit v2. The UI project is xUnit v3 and cannot mix with
`FsCheck.Xunit`'s xUnit v2 dependency, so its property test
(`StreamingPauseProperties.cs`) uses core FsCheck through its fluent API inside
`[Fact]` methods. It checks the streaming block-pause detector: a pause is
detected over stationary or fluctuating background noise above the old fixed
threshold, boundaries follow the configured silence for arbitrary chunk
sequences and durations, any split of exactly the configured silence counts as a
pause, and a zero or negative pause never reports one. The split property found
the rounding counterexample (5334 + 5333 + 5333 samples at 16 kHz is one second
but summed as doubles it is 0.9999999999999999 s) that the detector now pins in
samples.

`StreamingPauseAudioTests` checks the pause detectors on real speech instead of
synthetic levels: excerpts of `test-audio/jfk.wav` are joined with 1.5 s, 0.5 s
and 2.5 s silences, and optionally a synthetic noise bed. Clean cases exercise
the level fallback (fixture boundaries, chunk sizes, the natural pauses in
jfk.wav); noisy cases exercise the Silero VAD tracker the app uses first and skip
when `test-models/silero-vad-v6.2-F32.gguf` is absent. On jfk.wav the VAD gives
the same boundaries clean and noisy; the level fallback produced an extra
boundary inside noisy real speech, which is why the VAD is the primary path.
Set `TRANSCRIBE_PAUSE_AUDIO=<path>` to run the fixture on another recording
(decodable by the wrapper); the pinned natural-pause assertions only run on
jfk.wav. Example with a public-domain LibriVox recording (Internet Archive item
`threehundredaesopsfables_2611_librivox`, file
`threehundredaesopsfables_004_aesop_64kb.mp3`, Public Domain Mark 1.0, SHA-256
`ec29f8476307308b856035badad99b40431aee5840efa78819d0baea308f2096`):

```bash
curl -fSL -o /tmp/aesop_004.mp3 https://archive.org/download/threehundredaesopsfables_2611_librivox/threehundredaesopsfables_004_aesop_64kb.mp3
TRANSCRIBE_PAUSE_AUDIO=/tmp/aesop_004.mp3 dotnet test tests/TranscribeCppSharp.UI.Tests -f net10.0 \
  --filter "FullyQualifiedName~StreamingPauseAudioTests"
```

The audio stays outside the repository; check the source page's licence before
using any other recording. Properties currently cover the pure managed code that
sits between the native boundary and the front ends:

- `WindowPlannerProperties.cs` — any accepted plan covers the audio, never
  stalls, keeps the tail longer than the overlap, and does not overflow on a huge
  window;
- `PcmExtensionsProperties.cs` — the chunked reader matches the documented
  downmix for 1 to 8 channels across the 64 KiB conversion boundary, clamps a
  truncated data chunk, and rejects the malformed shapes the examples name;
- `ModelSizeFormatProperties.cs` — unit and value follow the binary thresholds
  for every `long`, including the exact 1 MiB / 1 GiB boundaries;
- `SubtitleWriterProperties.cs` — cue text and speaker names collapse to one
  line for every input, markup is escaped where the format needs it, blank cues
  are skipped, SRT numbering stays contiguous, and timestamps round-trip at each
  format's precision.
- `TranscriptMergerProperties.cs` — the seam keeps exactly the segments the
  500 ms rule describes, timestamps shift by the window offset, `retain:false`
  keeps the same bookkeeping without storing, and `BuildText` joins the kept
  texts;
- `SpeechWindowsProperties.cs` — every padded speech interval is covered by a
  window, windows stay inside the file and in order, the minimum applies before
  padding, the merge gap is inclusive, and a window that cannot hold the
  overlap is refused;
- `HtmlTranscriptWriterProperties.cs` — one numbered row per segment, hostile
  text is encoded and cannot forge a row, pause rows follow the threshold and
  cap, and `lang` appears only for a real language tag;
- `TranscriptWriterProperties.cs` — plain output is one normalized line per
  segment, WebVTT has one escaped cue per segment, and the JSON document always
  parses and round-trips every segment.

Run them with:

```bash
dotnet test tests/TranscribeCppSharp.Interop.Tests -f net10.0 \
  --filter "FullyQualifiedName~WindowPlanner|FullyQualifiedName~PcmExtensions|FullyQualifiedName~TranscriptMerger|FullyQualifiedName~ModelSizeFormat|FullyQualifiedName~SubtitleWriter|FullyQualifiedName~SpeechWindows|FullyQualifiedName~HtmlTranscriptWriter|FullyQualifiedName~TranscriptWriter|FullyQualifiedName~WavFuzz"
```

### Voiceprint and UI

The voiceprint tests are split between `TranscribeCppSharp.Voiceprint.Tests`
(matcher, stores, snippets, frontend) and `TranscribeCppSharp.UI.Tests`
(headless Avalonia view models and the local voice service).

- The ReDimNet frontend has golden values from the official implementation and
  metamorphic checks: a positive gain, a sign flip and a constant DC offset must
  not change its log-Mel features beyond float rounding.
- `VoiceprintMatcherProperties.cs` checks policy consistency, permutation
  invariance, weak-candidate behaviour, Max ≥ Mean/Median aggregation, bounded
  rechecks and model/schema isolation for arbitrary finite unit embeddings.
- The matcher tests also cover an empty detailed embedding (no snippets, no
  winner) and null rechecks (skipped without consuming the bound).
- `VoiceprintQualityAnalyzerPolicyTests` covers single-sample pairwise/self-match
  reporting, relaxed model requirements, required dimension, norm/source/count
  boundaries and pairwise/self/outlier boundaries. One current behaviour is
  explicit: `RequireSameDimension = false` does not suppress a per-sample
  dimension mismatch; the loop still records it.
- `UnknownSpeakerTrackerLifecycleTests` covers the embedding/source caps
  (`MaxEmbeddingsPerUnknown`, `MaxSources`, `MaxSourcesPerTranscript`) and the
  rollback to `Pending` when the voiceprint store rejects the write.
- `JsonVoiceprintStore` serializes writers in this process across store
  instances; a concurrent-add test asserts no update is lost and a `[Trait("Category","Stress")]` test runs
  200 write/load/remove cycles and checks that no temporary file is left.
- On the UI side, switching the transcript cancels an in-flight voice save and
  the resulting profile is not written; the late-recognition test asserts an old
  epoch cannot populate a newer transcript. A stress test switches transcripts
  100 times and checks that the speaker list does not accumulate.
- The opt-in ONNX stress test loads, infers and disposes the ReDimNet embedder
  20 times and checks that the process handle count does not grow beyond a
  small tolerance (Windows and Linux).
- The opt-in OS vault round-trip (`OsVaultSecretStoreRoundTripsWhenOptedIn`)
  runs in CI on all three platforms. Linux uses
  `scripts/run-linux-vault-test.sh` under `dbus-run-session` with a headless
  GNOME Keyring login collection; Windows DPAPI and macOS Keychain use their
  native stores.

```bash
dotnet test tests/TranscribeCppSharp.Voiceprint.Tests -f net10.0
dotnet test tests/TranscribeCppSharp.UI.Tests -f net10.0
```

The real ONNX tests are opt-in (`TRANSCRIBE_REDIMNET_MODEL`,
`TRANSCRIBE_SHERPA_MODEL`, `TRANSCRIBE_UI_VOICE_MODEL`/`_WAV`) and skip without
them. Resource stress for ONNX sessions belongs in that opt-in set; the store
stress runs everywhere.

### Fault injection

- `AudioLoaderFaultTests` sets `PATH` to an empty directory (missing ffmpeg), to a
  fake `ffmpeg` that exits non-zero, and to one that writes a truncated f32
  stream. Each failure must be an `AudioLoadException` that names the way out,
  and no `transcribe-<pid>-*.f32` staging file may survive. A fourth fake sleeps
  before writing a valid sample, so the test fails if `WaitForExit` is removed.
  `SafeToolResolverTests` pins the trust rules: relative entries and
  directories/files writable by other users are ignored; `TRANSCRIBE_FFMPEG`
  must be absolute and trusted too.
- `DirectWavPathTests` reads a stereo WAV with distinct channel values through
  `WavPcmSource`, pinning the per-frame stride and the arithmetic downmix.
- `FfplaySegmentPlayerFaultTests` covers a missing audio file and an empty
  `PATH`: `TryPlay` returns false with a sentence instead of starting anything.
- `ModelStoreDownloadTests` already injects a 404, a checksum mismatch and a
  cancellation through the HTTP handler seam; those paths leave no partial file.
- The ONNX tests already cover a missing model and a wrong model hash before
  inference. A stub native library for deeper I/O failure injection is still to
  be built.
- `ServerEndpointTests.AClientDisconnectCancelsTheBackendRequest` checks that a
  client disconnect reaches `TranscriptionRequest.CancellationToken` at the
  backend, instead of leaving the native run going after the caller is gone.
  `AShutdownCancelsAnInFlightRequest` does the same for server disposal, and
  `TwoConcurrentRequestsKeepTheirOwnResults` gives each concurrent call a
  distinct answer so response cross-talk is visible.
- `RoleErrorTests` exercises the native role checks without a stub: an ASR model
  refuses diarize/lang-id/VAD/turn sessions and their info calls with
  `ErrUnsupportedRole`, each non-ASR test model refuses `CreateSession`, and a
  local text file passed as `*.gguf` is rejected by the loader.

### Resource stress

Stress checks carry `[Trait("Category","Stress")]` and run in
`.github/workflows/stress.yml` (nightly and manual), not in the PR matrix:

- `NativeSessionStressTests` loads and disposes the tiny model and a session ten
  times, then checks that process handles stay flat and the working set does not
  grow beyond a generous native-allocator bound. It requires
  `TRANSCRIBE_STRESS=1` and the test model.
- The voiceprint store stress runs 200 write/load/remove cycles and checks that
  no temporary file is left.
- The UI stress switches transcripts 100 times and checks that the speaker list
  does not accumulate.
- The ONNX load/infer/dispose stress is env-gated by the real model variables.

For native or ONNX memory, handle count and RSS are the metrics; a managed
`GC.GetTotalMemory` alone does not see native allocations.

### Before freezing a property

A property test is an executable spec. Before adding one:

1. write down the intended behaviour and its source of truth (`docs/`, the
   changelog, the upstream header) — not the current code;
2. list the ambiguities and decide them;
3. encode only the decided points; leave the rest as an open question rather
   than turning an accident into a regression.

Boundary values that a random `long` never hits (1 MiB, exactly 500 ms) belong in
a `[Theory]` next to the property, not in the generator. Error messages are not
part of the contract: a property or test should check success, failure, and the
result, not the prose.

## Mutation testing

[Stryker.NET](https://stryker-mutator.io/docs/stryker-net/) is pinned as a local
tool in `.config/dotnet-tools.json`. There are six scopes:

- `tests/TranscribeCppSharp.Interop.Tests/stryker-config.json` mutates the four
  pure wrapper files (`WindowPlanner`, `TranscriptMerger`, `PcmExtensions`,
  `ModelSizeFormat`);
- `tests/TranscribeCppSharp.Interop.Tests/stryker-cli-config.json` mutates the
  shared CLI sources `Shared/SubtitleWriter.cs`, `Shared/SpeechWindows.cs`,
  `Shared/HtmlTranscriptWriter.cs` and `TranscriptWriter.cs` through
  `TranscribeCppSharp.Cli.csproj`;
- `tests/TranscribeCppSharp.Interop.Tests/stryker-cli-options-config.json`
  mutates `CliOptions.cs` (argument parsing, including `--transcript-style`);
- `tests/TranscribeCppSharp.UI.Tests/stryker-options-config.json` mutates
  `Services/ModelCapabilityProbe.cs` (option visibility and the capability
  probe). The UI suite is xUnit v3, so this scope must use the MTP test runner
  (`"test-runner": "mtp"`): the default VsTest runner does not activate
  mutations under xUnit v3 (stryker-net#3920/#3117) and reports every mutant as
  surviving. It also needs the test models fetched by the integration script;
- `tests/TranscribeCppSharp.Voiceprint.Tests/stryker-config.json` mutates the
  pure voiceprint core (matcher, tracker, snippet/quality, JSON stores);
- `tests/TranscribeCppSharp.Interop.Tests/stryker-io-config.json` mutates the
  I/O and lifecycle files: `AudioLoader`, `StagingFile`, `WavPcmSource`,
  `ModelStore` and `PrivateTempFile`.

Each uses the focused test selection for its project. The run is a diagnostic,
not a PR gate.

```bash
dotnet tool restore
cd tests/TranscribeCppSharp.Interop.Tests
dotnet stryker
dotnet stryker --config-file stryker-cli-config.json
dotnet stryker --config-file stryker-cli-options-config.json
dotnet stryker --config-file stryker-io-config.json
cd ../TranscribeCppSharp.UI.Tests
dotnet stryker --config-file stryker-options-config.json
cd ../TranscribeCppSharp.Voiceprint.Tests
dotnet stryker
```

The HTML and JSON reports are written to `StrykerOutput/` (ignored by git) and
uploaded by `mutation.yml`.

### Why `coverage-analysis: off`

The suite parallelises xUnit collections. On this combination (Stryker 5.2,
xUnit v2, .NET 10):

- `perTest` attributes mutants to the wrong test: a `TranscriptMerger.Shift`
  mutant was credited to a `PcmExtensions` 8-bit test that never calls `Shift`;
- `perTestInIsolation` produced false survivors: applying the mutation by hand
  made `WordsAndSpeakerRowsAreShiftedIntoTheWholeFile` fail, while Stryker
  reported the mutant as survived;
- `off` is the only mode verified here. Every mutant replays the whole selection,
  which is slower, but the result matches a manual mutation.

Before trusting a survivor, apply the mutation and run the test that is supposed
to kill it. A green mutation score is not worth more than the test behind it.

Mutant mixing is disabled in both configurations. Stryker can combine independent
mutants into one test run; when the selection changes, a survivor's attribution
then depends on the batch it landed in. Disabling it costs time but makes each
survivor the result of that mutant against the selected tests.

A score is also not comparable across a change that alters the exception
contract. When `ReadWavToPcm` started normalizing a truncated header to
`InvalidDataException`, mutants that used to fail with `EndOfStreamException`
now fail with the type the tests expect; they survive by contract, not because a
test was lost.

### Reading the survivors

Not every survivor is a gap. The current baseline leaves three kinds:

- **equivalent mutants** — the mutated instruction cannot change an observable
  result (for example `offset < totalSamples` → `<=` in `WindowPlanner`, because
  the loop's own `break` makes the extra iteration unreachable);
- **messages** — string mutations inside `InvalidDataException`; the message is
  not contract, so asserting it would freeze prose;
- **open spec** — behaviour not yet decided (a zero-frame data chunk currently
  throws rather than returning an empty array).

Do not add a test just to make the number move. Either the behaviour is wanted,
in which case write the spec and the test, or it is noise, in which case record it
as such.

Snapshot on 2026-12-12, 245 focused tests:

- wrapper scope: **84.34 %** (198 mutants: 164 killed, 31 survived, 3 timeouts),
  per file `ModelSizeFormat` 100 %, `WindowPlanner` 96.15 %,
  `TranscriptMerger` 95.24 %, `PcmExtensions` 78.52 %. This is not comparable
  with the 85.93 % measured before the truncation fix: normalizing a truncated
  header to `InvalidDataException` makes malformed-input mutants that used to
  fail with `EndOfStreamException` equivalent by contract;
- shared CLI scope (406 tested):
  - `TranscriptWriter` **100 %** (70 tested, 6 ignored);
  - `SubtitleWriter` **95.12 %** (123 tested: 117 killed, 6 survived), with
    exception messages, ASS style boilerplate deliberately not pinned, and one
    equivalent left;
  - `SpeechWindows` **89.47 %** (57 tested: 50 killed, 6 survived, 1 timeout);
  - `HtmlTranscriptWriter` **76.92 %** (156 tested: 120 killed, 36 survived);
    the survivors are almost all CSS/style and meta boilerplate, deliberately
    not pinned;
  - combined **88.18 %** (406 tested: 357 killed, 48 survived, 1 timeout).
- voiceprint scope: **64.98 %** (671 tested: 434 killed, 235 survived,
  2 timeouts). The first baseline was 57.53 %; the policy-boundary,
  tracker-cap/rollback, empty-detailed and store-validation tests moved
  `VoiceprintQualityAnalyzer` to 73.25 % and `JsonVoiceprintStore` to 56.10 %.
  Much of the remainder is null guards, exception messages and equivalents; the
  tracker lifecycle and snippet-extractor branches still need triage.
- I/O and lifecycle scope: **89.49 %** (495 tested: 441 killed, 52 survived,
  2 timeouts). `AudioLoader` 90.77 %, `WavPcmSource` 90.52 %, `StagingFile`
  94.23 %, `ModelStore` 87.64 %, `PrivateTempFile` 100 %. The first baseline was
  83.03 %; the stereo streaming-WAV test and the slow-ffmpeg test moved the
  staging and loader paths. The remaining survivors still need triage.

Treat the snapshot as a starting point, not a target to game.

## Fuzzing

`InputRobustnessTests` feeds random byte arrays to the reader, with a third of
them carrying a RIFF/WAVE skeleton, and checks that no allocation is sized by a
header claim and that random input never reads past the file.

`WavFuzzProperties` adds the structured half: seventeen deliberate shapes (a
declared size larger than the file or negative, `fmt` shorter/longer than 16,
`JUNK`/`LIST` before `fmt` or between `fmt` and `data`, zero-size and odd chunks,
`data` before `fmt`, duplicate `data`, missing `data`, a present but empty
`data` chunk, wrong sample rate / bits / format, zero and absurd channel counts,
and truncation at a random point). It asserts that both readers either refuse
the file with `InvalidDataException` or decode at most what the file holds; any
other exception is a failure. A second property is differential: when
`WavPcmSource.TryOpen` accepts a file, `ReadWavToPcm` must accept it too and
return the same number of samples. Together they found a truncated RIFF header
escaping as `EndOfStreamException` and the empty-data disagreement (both in the
changelog).

The next fuzzing step is coverage-guided (SharpFuzz), and only if the WAV reader
or subtitle writer becomes a security boundary; it needs a separate instrumented
console project, a Linux nightly job, and a versioned corpus. The P/Invoke
boundary is not a fuzzing target: the memory is managed on this side and the
parsing is upstream's.

## CI

`ci.yml` runs the example and property tests on Linux, macOS and Windows, plus
the integration tests that need the native library and models. `mutation.yml`
runs the five model-free Stryker scopes weekly and on demand, on Linux only, and uploads
the reports. The mutation job is intentionally not a pull-request gate: a 4–6
minute run per pull request buys little over running it on a schedule, and a
falling score is a prompt to look, not a build failure.
