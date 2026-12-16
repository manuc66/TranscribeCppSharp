---
title: Anonymous meeting analytics
nav_order: 100
---

# Anonymous meeting analytics

`src/TranscribeCppSharp.MeetingAnalytics` is an **additive, per-recording analytics** prototype.
It consumes `SpeakerSegmentResult` / `WordResult`; it does **not** change `transcribe.cpp`,
does not extract voiceprints and does not identify people.

## What it computes

- per `SpeakerId`: talk time (union of that speaker's turns), talk share, turn count,
  average/longest turn, first/last speech, assigned words, words/minute;
- recording: duration, union speech time, silence, longest silence, overlap, overlap ratio,
  dominant speaker, talk-share standard deviation, speaker changes;
- events: pairwise overlaps, silence gaps, heuristic interruptions, heuristic backchannels;
- exports: JSON, CSV, Markdown.

## API

```csharp
MeetingAnalytics analytics = MeetingAnalyzer.Analyze(
    transcript.SpeakerSegments,
    transcript.Words,
    MeetingAnalyticsOptions.Default);

string json = MeetingAnalyticsJson.Write(analytics);
string csv = MeetingAnalyticsCsv.Write(analytics);
string markdown = MeetingAnalyticsMarkdown.Write(analytics);
```

Or `MeetingAnalyzer.Analyze(transcript, options)`. Duration is inferred from the latest
turn/word unless `RecordingDuration` is supplied; a longer supplied duration wins.

## Honest limits

- `SpeakerId` is **per recording**, not `PersonId`, not cross-meeting identity.
- `Speaker 0`, negative-start and reversed/empty turns are ignored and counted.
- `SpeakerSegmentResult.Probability` is not used as identity and may be `NaN`.
- Talk time is unioned per speaker; recording speech is unioned across speakers.
- Pairwise overlap events can produce multiple rows for a multi-speaker overlap;
  summary overlap time is the union of overlap intervals.
- Silence is a gap in the union of attributed speech. Leading/trailing gaps are included
  when at least one valid turn exists; with no valid turns, total silence equals duration
  and no silence event is emitted.
- Words are assigned to the speaker turn with largest overlap; ties go to lower `SpeakerId`.
  Words with no overlap are not assigned.
- Interruptions/backchannels are **heuristics**: later turn starts after minimum earlier speech;
  a short later turn ending before the earlier turn is classified as a possible backchannel.
  No `PersonCorrect`, no acoustic proof, no emotion/intent inference.
- Talk share can sum above 100% when speakers overlap because it is talk time / recording duration.
- No biometrics, no `UnknownSpeaker`, no voiceprint, no `SpeakerEmbeddingManager`,
  no `SpeakerAssignment` text join, no UI, no production thresholds.
- `MeetingAnalyticsOptions.Default` thresholds are provisional; calibrate for the domain.

## Tests

`tests/TranscribeCppSharp.MeetingAnalytics.Tests`: pure timeline tests for union talk time,
silence, overlap, invalid turns, empty input, word assignment, words/minute, interruption vs
backchannel, speaker changes, silence/overlap thresholds, transcript overload, JSON/CSV/Markdown.

## Desktop UI workflow

The desktop app exposes this optional layer in its **Voices** tab and from the Transcription
**Speakers** view. The guided flow is: choose a local model, enroll a voice, identify the current
speakers, then explicitly apply recognized names to exports. Possible/unknown speakers stay unnamed,
raw transcripts are unchanged, and no audio is uploaded. See [Desktop app · Voices](ui.md#voices).

## Optional voiceprint resolution

`TranscribeCppSharp.MeetingAnalytics.Voiceprint` is an **opt-in integration** with
`TranscribeCppSharp.Voiceprint`. Core analytics remains anonymous.

```csharp
var resolver = new MeetingSpeakerResolver(
    embedder,
    voiceprintStore,
    unknownSpeakerStore,
    new MeetingSpeakerResolutionOptions(
        IdentityPolicy: new AmbiguityPolicy(0.75, 0.10, MaxRechecks: 1),
        PersistUnknownSpeakers: true,
        MaxSnippetsPerSpeaker: 3,
        AudioQuality: new AudioQualityPolicy(MinRms: 0.01)));

MeetingSpeakerResolution resolved = await resolver.ResolveAsync(
    pcm16kMono,
    transcript.SpeakerSegments,
    transcript.Words,
    transcriptId: "meeting-1",
    language: "fr",
    condition: "clean");

MeetingAnalytics labelled = resolved.Analytics;
Dictionary<int, string> knownNames = resolved.SpeakerNames;
```

- `MeetingSpeakerLabel` = `SpeakerId`, optional `PersonId`, `DisplayName`,
  `Anonymous/Known/Unknown/Ambiguous`, optional `UnknownId`.
- `MeetingAnalytics.WithSpeakerLabels`; statistics unchanged.
- JSON/CSV/Markdown include labels; anonymous output remains `Speaker N`.
- `MeetingSpeakerResolver` uses `SpeakerSnippetExtractor`, `ISpeakerEmbedder`,
  `VoiceprintMatcher.MatchWithRechecks`, `UnknownSpeakerTracker`, `SpeakerNameMapper`.
- Rechecks are bounded by `AmbiguityPolicy.MaxRechecks`; only the longest snippets are considered.
- Unknown/ambiguous speakers can be persisted as pending `UnknownSpeaker`; `SpeakerNames`
  contains **Known only**. Unknown labels are not `PersonId`.
- `AudioQualityPolicy` can reject snippets before embedding.
- No snippet -> no embedding, no invented `UnknownId`.
- No raw transcript rewrite, no `SpeakerAssignment`, no `SubtitleWriter`, no `PersonCorrect`,
  no production identity guarantee.
- `ModelSha256` is optional and propagated to `UnknownSpeakerTracker`; model-file verification
  remains the embedder's responsibility.

## Real end-to-end smoke

`samples/MeetingAnalyticsSmoke` runs the full pipeline with real models:

```text
WAV -> ASR -> Sortformer -> SpeakerAssignment -> MeetingAnalyzer
    -> MeetingSpeakerResolver -> JSON/CSV/Markdown + transcript.vtt
```

Actual run on this branch:

- 10 s two-speaker `sr-data` mix (`fangjun`, `leijun`);
- `whisper-tiny` ASR;
- `diar_streaming_sortformer_4spk-v2.1-Q8_0` diarizer;
- `hr16/tidyvoicex-samresnet34-onnx` speaker embedder;
- enrolled `sr-data` voiceprints;
- `MinScore=0.5`, `MinMargin=0`, `MaxRechecks=1` — smoke only;
- **2 speakers, 2 Known, 0 Unknown, 0 Ambiguous**;
- speech `6.56 s`, silence `3.44 s`, overlap `0 s`, speaker changes `1`;
- `analytics.json`, `analytics.csv`, `analytics.md`, `transcript.vtt` produced.

This proves the real pipeline runs. It does **not** prove `fr/en`, identity/diarization
accuracy, production thresholds, or word-rate accuracy (`whisper-tiny` emitted no word timings).
See `samples/MeetingAnalyticsSmoke/README.md`.

## `MeetingAnalyticsEval`

`samples/MeetingAnalyticsEval` runs the real pipeline over an annotated corpus and computes
`PersonCorrect`, target/non-target counts, `FAR/FRR`, unknown rejection, ambiguous count,
accuracy, balanced error, coverage, resolve wall/CPU and CPU per audio second.

Every summary also carries a confidence-interval block: a 95 % cluster bootstrap over
whole meetings for FAR/FRR/unknown rejection/accuracy/DER, plus an independence-assuming
Wilson interval for the count-based rates. The cluster bootstrap keeps same-meeting
speaker rows dependent; the Wilson bounds are kept because the bootstrap collapses to
zero width when no error is observed. Cluster-bootstrap intervals are undefined when
fewer than two meetings contribute trials.

Open-set accounting is explicit: `FAR = falseAccept / (falseAccept + trueReject)` over expected
unknown/non-target speakers; `FRR = target identification failures / targets`. A target accepted as
the wrong enrolled person is a false reject, not a false accept. Completely missed reference speakers
remain in the identity denominators, and an undefined rate is `NaN`, never zero.
`MeetingEvalCalibrator` sweeps `MinScore`/`MinMargin`; `MaxRechecks` is fixed per run. With query
`best`, it replays every embedded snippet under each candidate threshold. With the duplicate veto
enabled, it recomputes duplicate groups and their keeper at every threshold instead of freezing the
original run's decisions.

Corpus `expectedSpeakers` keys are per-run numeric `SpeakerId`; `null` means expected unknown.
Missing keys are unlabeled and excluded. No per-utterance language/condition.

The numerical runs in the following historical sections were recorded before the evaluation-accounting
audit. They remain useful as regression evidence, but post-audit runs must not be mixed with them.
New artifacts embed a shared `runContext` (corpus hash, oracle/system mode, thresholds, aggregation,
normalization, overlap/veto policy and model identifiers); `run-context.json` is also emitted.

### Evaluation correctness audit

The evaluation pipeline was reviewed before comparing stronger embedding models. Confirmed issues
were fixed with regression tests:

- target misidentification now counts as a target failure, keeping FAR/FRR denominators consistent;
- completely missed known/unknown reference speakers remain in identity metrics and calibration;
- identity mapping uses raw overlap and is isolated from the DER collar;
- calibration replays best-snippet ranking and threshold-dependent duplicate vetoes across all resolved
  speakers (including unlabeled competitors), with raw-margin tie-breaking identical to production;
- a single enrolled person's infinite margin is valid, and exact observed breakpoints are not rounded;
- perfect overlapping active-speaker sets are correct DER intervals;
- contiguous same-speaker reference annotations are merged before collars and oracle turns;
- snippet overlap uses the actual padded/truncated PCM interval;
- mean/median aggregation no longer marks an individual snippet as the winner;
- zero-reference meetings no longer poison aggregate JER with `NaN`;
- later identification accepts only `Pending` clusters and cannot overwrite an existing voiceprint;
- oracle/system mappings are stored separately, and every artifact carries run provenance.

Undefined FAR/FRR are `NaN`; calibration candidates missing a target or non-target population sort
after fully defined candidates. These fixes change metric semantics and make old/new numerical runs
non-interchangeable.

Actual E2E runs on the 10 s `sr-data` mix with `whisper-tiny`, Sortformer Q8_0 and `hr16`:

- **Known**: 2/2 PersonCorrect, FAR 0, FRR 0, accuracy 1, coverage 1;
  resolve CPU ~111.9 ms/audio s. Calibration selects `-1/0` because no negatives — not production.
- **Unknown**: empty voiceprint store; 2 true rejects, unknown rejection 1, FAR 0,
  coverage 0; 2 pending `UnknownSpeaker` clusters persisted.
- **Ambiguous**: duplicate identical `fangjun` voiceprint + `MinMargin=0.1`;
  one Ambiguous, one Known, FAR 0, FRR 0.5, ambiguous 1, coverage 0.5.

These prove E2E eval paths execute. They do not prove `fr/en`, production accuracy,
diarization accuracy, or calibrated thresholds. See `samples/MeetingAnalyticsEval/README.md`.

## Real `fr`/`en` Common Voice corpus

A 16-meeting corpus was built from `fixie-ai/common_voice_17_0` (CC-0): 6 French + 6 English
speakers, 5 clips each, covering clean known, known+unknown, unknown+unknown, pink noise,
1 s turns, overlap and close-voice candidates. Audio is not committed.

With `whisper-tiny`, Sortformer Q8_0, `hr16`, `MinScore=0.5`, `MinMargin=0.05`,
`MaxRechecks=1`, CPU 1 thread:

- 30 diarized speakers, 29 evaluated;
- PersonCorrect 17/19;
- FAR 0.10, FRR 0.2632, unknown rejection 0.90;
- accuracy 0.7931, balanced error 0.1816, coverage 0.5172;
- resolve CPU ~160.4 ms/audio s;
- global provisional best `0.468 / 0.039`.

Per language: `en` FAR 0 / FRR 0 / unknown rejection 1; `fr` FAR 0.25 / FRR 0.444 /
unknown rejection 0.75. One French unknown close-voice candidate was falsely accepted as
an English known speaker. Diarization also merged/split speakers inconsistently, so the
metrics mix diarization, segmentation and identity errors. Not production calibration;
The evaluated language scope remains `fr/en`.

## Time-aligned diarization evaluation

`MeetingAnalyticsEval` also accepts `referenceSegments` with `speakerId`, `start` and `end`
(in seconds). It aligns diarizer clusters to reference speakers with a maximum-overlap one-to-one
assignment, then reports diarization separately from identity:

- overlap-aware active-speaker DER with a configurable collar (`collarMs`, default 250 ms);
- missed speech, false alarm and speaker confusion;
- JER, reference/hypothesis speaker counts, missed and extra speakers;
- automatic reference-to-run mapping for `PersonCorrect`, FAR and FRR.

Speaker mapping uses **uncollared** overlap, so changing the DER collar cannot change identity labels.
Adjacent/overlapping annotations for the same reference speaker are merged before collar placement and
oracle snippet extraction. DER counts an interval as correct when the mapped active-speaker sets match,
including perfect multi-speaker overlap; it is not a singleton-only speaker-time DER.

This avoids attributing segmentation or diarization failures to the voiceprint matcher.
Outputs include `diarization.json` and per-meeting mappings in `results.json`.
Identity results also include bounded per-snippet diagnostics (duration, actual extracted start/end,
overlap ratio, quality, individual match, winning snippet and overlap/recheck-budget skips), without raw
PCM or embedding vectors. Overlap is measured on the padded/truncated PCM interval actually embedded,
not only on the original turn timestamps. `WinningSnippet` is emitted only for query aggregation `best`. `--max-snippet-overlap-ratio X` optionally rejects snippets whose overlap with other
diarized speakers exceeds `X`. `--oracle-identity` uses reference turns for identity only; system
DER/JER are still reported from the real diarizer. `--query-aggregation best|mean|median` optionally
combines evaluated query embeddings before matching; `--enrollment-aggregation max|mean|median`
scores multiple stored enrollment embeddings. Optional `--score-normalization asnorm` normalizes
the enrolled-person cohort while preserving raw cosine diagnostics.

## Ecological corpus sources

The next evaluation complements the adversarial Common Voice mixes with long-form corpora:

- **SUMM-RE** (`linagora/SUMM-RE`, CC BY-SA 4.0): spontaneous French meeting-style conversations,
  3-4 participants, individual tracks and aligned segments. Scenarios are designed, so this is
  more ecological than concatenated clips but is not a recording of real workplace meetings.
- **AMI** (`ggfox00000/dia-AMICorpus-all` mirror of the official corpus, CC BY 4.0): English
  non-scenario meetings `EN2001a`, cross-session `EN2001b`, and second-group `EN2002a`, with manual
  segment annotations and headset mixes.

The expanded lot also includes SUMM-RE Zoom meeting `020c_EBPZ`. AMI `EN2001b`, `EN2001d` and
`EN2001e` test group-1 participants across sessions; `EN2002a` and `EN2002b` do the same for group 2.
Participant mapping uses the corpus global ids, not channel letters alone.

Audio is not committed. Enrollment and test intervals are disjoint. The adversarial corpus remains
a regression suite for plausible failures; the ecological corpus measures how often related failures
occur in long-form speech.

### Actual ecological E2E run

With `whisper-tiny`, Sortformer Q8_0, `hr16`, `MinScore=0.5`, `MinMargin=0.05`,
`MaxRechecks=1`, CPU 1 thread and a 250 ms DER collar:

- 2 meetings / 480 s, 8 diarizer clusters / 8 evaluated; 4 targets and 4 unknowns;
- PersonCorrect 4/4; FAR 0.50, FRR 0, unknown rejection 0.50;
- accuracy 0.75, balanced error 0.25, coverage 0.75;
- DER 0.2089, JER 0.2836; reference/hypothesis speakers 8/8, missed/extra 0/0;
- reference speech 339.08 s: correct 268.49 s, missed 28.39 s, false alarm 0.25 s,
  confusion 42.20 s;
- resolve CPU ~39.4 ms/audio s.

SUMM-RE FR: DER 0.0600 / JER 0.1945. AMI EN: DER 0.2776 / JER 0.3727.
Two unknown speakers were falsely accepted: SUMM-RE `015` as `013` (~0.600) and AMI `C` as
`B` (~0.873). AMI also missed 27.52 s and confused 36.90 s while finding the correct speaker count.

Global provisional calibration selects `0.599755 / 0` (FAR 0.25, FRR 0), still with one false
acceptance. French selects `0.600 / 0`; English selects `-1 / 0.55` with FRR 0.5. This tiny corpus
is evidence, not production calibration. The evaluated language scope remains `fr/en`.

### Expanded corpus and duplicate-identity veto

The five-meeting / 1260 s lot has 20 diarizer clusters, 9 targets and 11 unknowns. At
`MinScore=0.5`, `MinMargin=0.05`, `MaxRechecks=1`:

| Policy | FAR | FRR | Unknown rejection | Accuracy | Coverage |
|---|---:|---:|---:|---:|---:|
| Default | 0.3636 | 0.1111 | 0.6364 | 0.7500 | 0.6000 |
| Duplicate veto | **0.0000** | 0.1111 | **1.0000** | **0.9500** | 0.4000 |

DER remains 0.2175 and JER 0.2385, with 20/20 reference/hypothesis speakers and no missed or
extra speakers. The four default false accepts all had two snippets agreeing on the wrong person,
so majority voting alone does not help. Each also collided with a stronger cluster for the same
`PersonId`. The opt-in `--reject-duplicate-person-matches` policy keeps the highest mean matching
Known-snippet score and marks the other clusters `Ambiguous`.

`AcceptancePolicyRejected` records the four vetoes from the original run. Post-audit calibration with
the veto enabled replays snippet decisions, duplicate groups and keeper selection at every candidate
threshold; it does not treat that original flag as permanent. The remaining false reject is the AMI
cross-session known speaker, with two `Ambiguous` snippets. Calibration can still reintroduce a different
false acceptance by lowering thresholds, so this is not a production policy.

### Eight-meeting cross-session result

On 8 meetings / 2160 s with the duplicate veto, FAR is 0.0556, FRR 0.1429, unknown rejection 1,
accuracy 0.9063 and coverage 0.4063. DER is 0.2811 and JER 0.3252, with 34 reference vs 32
hypothesis speakers (2 missed, 0 extra). The remaining false acceptance is AMI `EN2001e` `FEO066`
matched to the wrong enrolled person; two cross-session known speakers remain false rejects.

Adding `--max-snippet-overlap-ratio 0.50` skipped 7 selected snippets but did not change aggregate
identity metrics. It promoted lower-ranked clean snippets, improving one true score but also
strengthening the remaining false acceptance. The filter stays optional and is not presented as a
production fix.

### Oracle identity result

`--oracle-identity` uses reference turns for identity while keeping system DER/JER:

| Identity input | FAR | FRR | Unknown rejection | Accuracy |
|---|---:|---:|---:|---:|
| System + veto | 0.0556 | 0.1429 | 1.0000 | 0.9063 |
| Oracle turns | 0.0500 | 0.2000 | 0.9500 | 0.8857 |
| Oracle + overlap 0.50 | **0.0476** | **0.0714** | **1.0000** | **0.9429** |

Perfect segments alone are not sufficient: they expose more reference speakers and short/overlapping
snippets. After overlap filtering, the remaining false accept and false reject both confuse enrolled
`ami-B` with `ami2002-B` in AMI `EN2001e`/`EN2001b`. The next priority is therefore multi-enrollment,
better query aggregation and open-set score normalization, not more threshold tuning alone.

### Aggregation experiment

With oracle turns and overlap 0.50, three-clip enrollment scored by `max` degraded to FAR 0.10 /
FRR 0.20. Query `mean` did not help. Enrollment `mean` gave FAR 0.05 / FRR 0.1333, while enrollment
`median` matched the single-enrollment baseline at FAR 0.0476 / FRR 0.0714. A normalized enrollment
centroid also matched the baseline with query `best`, but query `mean` raised FAR to 0.0952.

The options are retained for opt-in evaluation; defaults remain query `best` and enrollment `max`.
The next missing component is open-set score normalization rather than more aggregation variants.

### AS-Norm experiment

Leave-one-out AS-Norm was tested with raw cosine diagnostics preserved. At `MinScore=0.65`,
`MinMargin=0.05`, FAR was 0.40 and FRR 0.3333, versus raw FAR 0.0476 / FRR 0.0714. The small
enrolled-person cohort is not a representative impostor population and amplified low raw scores.
The option is experimental and disabled by default; proper AS-Norm requires an independent impostor
utterance cohort.

### Larger embedding model A/B

A multilingual SimAM-ResNet100 + ASP model (`MCplayer/voxblink2_samresnet100_ft`, ~50.2 M parameters,
256-d, 201 MB, repository-declared Apache-2.0) was evaluated after adding sherpa metadata. Source
SHA-256: `0d92ee34668d8eb24a02df4e7869fd4bde661220a137e045f29e4a0c85eb4004`; metadata-added copy:
`d5cf1f2239d1baa26aa54e667809f9a83e064e5c7bfb1c54b42b7493496f3122`.

On the same oracle + overlap 0.50 setup:

| Model / threshold | FAR | FRR | Unknown rejection | CPU ms/audio s |
|---|---:|---:|---:|---:|
| ResNet34, 0.50 / 0.05 | 0.0476 | 0.0714 | 1.0000 | 66.8 |
| ResNet100, 0.50 / 0.05 | 0.2500 | 0.0667 | 0.7500 | 201.3 |
| ResNet100, 0.55 / 0.184625 | 0.0500 | 0.0000 | 0.9500 | 202.6 |

ResNet100 improves FRR after recalibration but not FAR, at about 3x CPU. The exact margin was not
stable across repeated runs, and the weakest true match and remaining false acceptance had nearly
identical margins. ResNet34 remains the default; ResNet100 needs a larger disjoint dev set before
adoption.

### ReDimNet2-B6 dynamic frontend prototype

ReDimNet2-B6 was evaluated outside the product as the next multilingual candidate. The upstream
[PalabraAI implementation](https://github.com/PalabraAI/redimnet2) and the
[MediaInbox ONNX wrapper](https://github.com/mediainbox/redimnet2-onnx) are MIT-licensed. The selected
checkpoint is `b6-vb2+vox2_v0-lm` (VoxBlink2 + VoxCeleb2, large-margin fine-tuning), with 12,460,014
parameters and 192-dimensional L2-normalized output.

Provenance:

- upstream commit `c5bbe0b76e37df698c403f8844e41304ceab6307`;
- source checkpoint SHA-256 `e0a7d340a92f798720d1208949aa6a6bd0cddcb0ba7d4cec33596a17a484e6a2`;
- official waveform ONNX SHA-256 `18cd7331fb48b95182df78cdc7dc1ad24b69a0eea10aab1778ce7e6f5c3eba5b`;
- dynamic feature-input export SHA-256 `cdc69a3498f9d954cab263971df8faf3b97eae15197120dffb89119efb4fa21f`.

The dynamic export has exactly the same 578 initializers, shapes and values as the official waveform
ONNX. Only the frontend placement/input signature differs. A fixed 6 s waveform export was rejected
because cropping every query to 6 s would change the ResNet34 evaluation protocol.

The prototype reproduces the official
[NumPy/PyTorch frontend](https://github.com/mediainbox/redimnet2-onnx/blob/main/redimnet2_onnx/frontend.py)
in FP32 NumPy: 16 kHz, waveform mean/std normalization, pre-emphasis `-0.97`, 400-sample Hamming-window
frames, step 160, FFT 512, 72 Mel bins over 20–7600 Hz, log-Mel, temporal CMN and time alignment to a
multiple of four. ONNX Runtime receives `[1, 1, 72, T]` and returns `[1, 192]`; 1–30 s shapes and
finite unit-norm embeddings were smoke-tested.

The fair comparison uses the same 8 meetings / 2160 s, one 30 s enrollment clip per person, oracle
turns, `MinTurnMs=1000`, `MaxSnippetMs=30000`, three selected snippets, one recheck, overlap limit 0.50,
query `best`, enrollment `max`, raw cosine and the duplicate veto. Unknown persistence is disabled in
both runs so CPU measures extraction/embedding/matching rather than repeated JSON store writes.
Audio/model binaries and the Python prototype remain outside Git.

### ReDimNet2-B6 A/B result

At the common fixed threshold `0.50 / 0.05`:

| Model | FAR | FRR | Unknown rejection | Accuracy | Coverage | CPU ms/audio s |
|---|---:|---:|---:|---:|---:|---:|
| ResNet34, 30 s enrollment | 0.0500 | 0.1333 | 0.9500 | 0.9143 | 0.4000 | 66.0 |
| ReDimNet2-B6, 30 s enrollment | 0.0500 | **0.0000** | 0.9500 | **0.9714** | **0.4571** | 89.9 |

ReDimNet2 removes the two ResNet34 target failures: one correct AMI match rejected because its margin
was `0.0431 < 0.05`, and one cross-session target matched as `ami2002-B` with margin `0.0092`.
FAR does not improve: the remaining ReDimNet false accept is AMI `EN2002b` speaker `B` accepted as
`ami-D` at score `0.525130`.

In-sample replay calibration selects `0.546712935 / 0` for ReDimNet2 (FAR 0, FRR 0), versus
`0.50 / 0` for ResNet34 (FAR 0, FRR 0.0667). The ReDimNet threshold sits just above the remaining
false accept and is **not** a production threshold: the corpus has only 15 targets and 20 unknowns,
with no independent impostor cohort or disjoint final test set. Two prototype runs produced identical
aggregate metrics and the same calibrated threshold.

The managed `.NET` frontend is covered by official-reference feature tests. On two real 30 s SUMM-RE/AMI
enrollment WAVs, .NET and Python embeddings have cosine `1.0` and maximum absolute difference about
`1e-7`. The full `.NET` E2E run reproduces the prototype's aggregate metrics and calibrated threshold
(`0.546712882 / 0`) at 89.9 ms CPU/audio s. The opt-in implementation is therefore justified for further
evaluation, while ResNet34 remains the default pending a larger disjoint corpus.
