# MeetingAnalyticsEval

Corpus runner for the real meeting pipeline:

```text
corpus -> ASR -> Sortformer -> MeetingAnalyzer -> MeetingSpeakerResolver
       -> PersonCorrect / FAR / FRR / unknown rejection / CPU
       -> results.json + summary.json/csv + thresholds.json
```

No production threshold, no raw transcript rewrite.

## Corpus

```json
{
  "meetings": [
    {
      "audio": "meeting-fr.wav",
      "language": "fr",
      "condition": "clean",
      "expectedSpeakers": {
        "1": "alice",
        "2": "bob"
      }
    },
    {
      "audio": "meeting-fr-unknown.wav",
      "language": "fr",
      "condition": "noisy",
      "expectedSpeakers": {
        "1": "alice",
        "2": null
      }
    }
  ]
}
```

Paths resolve relative to the manifest. Keys are **per-run numeric `SpeakerId`** in arrival order;
inspect a first run before annotating. Missing keys are unlabeled and excluded from metrics.
`null` means expected unknown. No per-utterance language/condition.

### Time-aligned reference corpora

For real meeting corpora, use reference intervals instead of annotating diarizer ids by hand:

```json
{
  "audio": "meeting.wav",
  "language": "fr",
  "condition": "ecological",
  "collarMs": 250,
  "referenceSegments": [
    { "speakerId": "A", "start": 0.0, "end": 2.4 },
    { "speakerId": "B", "start": 2.1, "end": 5.8 }
  ],
  "expectedPersonIds": {
    "A": "alice",
    "B": null
  }
}
```

`start`/`end` are seconds from the beginning of the meeting audio. The evaluator finds the
maximum-overlap one-to-one mapping between diarizer clusters and reference speakers. The mapping uses
uncollared overlap and is shared by DER/JER and identity evaluation, so the DER collar cannot alter
identity labels. `expectedPersonIds` maps reference speaker ids to enrolled person ids; `null` means
expected unknown. Missing ids are excluded from identity metrics. A diarizer cluster with no reference
match is treated as expected unknown; a completely missed reference speaker remains in the identity
denominator as a failed target or rejected unknown. When `referenceSegments` is present, it takes
precedence over manual `expectedSpeakers`.

## Run

```bash
dotnet run --project samples/MeetingAnalyticsEval -- \
  --corpus corpus.json \
  --asr-model whisper-tiny.gguf \
  --diarizer-model diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf \
  --speaker-model tidyvoicex_samresnet34.onnx \
  --model-id tidyvoicex_samresnet34@hr16-ONNX-sherpa-1.13.8 \
  --model-sha256 <sha256> \
  --voiceprints voiceprints.json \
  --unknowns unknown-speakers.json \
  --out-dir eval-out \
  --min-score 0.5 --min-margin 0 --max-rechecks 1 --num-threads 1
```

`--speaker-backend sherpa|redimnet` selects the local embedder (default `sherpa`). The ReDimNet2
backend requires a dynamic `[1,1,72,T]` ONNX export, 1–30 s snippets and a distinct `ModelId`;
enroll matching embeddings with `VoiceprintEval enroll --backend redimnet` first.

Add `--reject-duplicate-person-matches` to enable the optional duplicate-identity veto. It keeps the
cluster with the highest mean matching Known-snippet score when multiple clusters claim the same
`PersonId`, and marks the others `Ambiguous`. Add `--max-snippet-overlap-ratio X` to skip snippets
whose overlap with other diarized speakers exceeds `X` (0..1). Both policies are disabled by default.
Unknown persistence remains enabled by default; `--no-persist-unknowns` isolates embedding/matching
CPU when comparing models that do not persist unknown clusters.

`--oracle-identity` evaluates identity with turns built from `referenceSegments`, while `Diarization`
still scores the real Sortformer output. Use it to separate matcher errors from diarization errors.
It requires temporal reference segments and is never a production mode.

`--query-aggregation best|mean|median` controls how evaluated query snippets are combined. `best`
preserves the existing behavior; `mean` and `median` match one aggregate embedding. Raw per-snippet
diagnostics remain available. `--enrollment-aggregation max|mean|median` controls how multiple stored
enrollment embeddings are scored; `max` preserves the existing behavior. The duplicate veto uses
aggregate evidence when query aggregation is enabled.

`--score-normalization asnorm` applies optional cohort z-score normalization mapped to (0,1). Raw
cosine values remain in `rawBestScore`, `rawSecondBestScore`, `rawMargin`, `cohortMean` and
`cohortStdDev`. The target person is excluded from the cohort. Normalization falls back to raw
scores when fewer than four enrolled people (three impostors) or a near-zero cohort deviation are
available.

WAV input: 16-bit PCM, 16 kHz, mono/stereo. linux-x64 native packages are sample-only.

## Metrics

- `PersonCorrect`, target/non-target counts;
- `TrueAccept`, `FalseAccept`, `FalseReject`, `TrueReject`;
- open-set `FAR = falseAccept / (falseAccept + trueReject)` over expected unknown/non-target speakers;
- `FRR = target identification failures / targets`; a target accepted as the wrong person is a false reject;
- undefined rates are `NaN`, not zero;
- unknown rejection, ambiguous count, accuracy, balanced error, coverage;
- resolve wall/CPU and CPU per audio second;
- per-speaker raw scores/margins/rechecks/`UnknownId`;
- per-snippet diagnostics: selected/embedded status, actual duration and extracted interval, overlap
  ratio on the audio actually embedded, quality, individual match, winning snippet and overlap/recheck-budget
  skips. `WinningSnippet` is specific to query aggregation `best`. No raw PCM or embedding vectors are exported;
- `AcceptancePolicyRejected` marks speaker ids explicitly downgraded by an acceptance policy
  (currently the duplicate veto) in the original run.

### Confidence intervals

`summary.json` and `summary.csv` carry a 95 % uncertainty block for `FAR`, `FRR`,
`UnknownRejectionRate`, `Accuracy` and `DER`:

- **`ClusterBootstrap`** resamples **whole meetings** with replacement
  (`MeetingEvalIntervals`, 5000 replicates, fixed seed `0x56434943`), so speaker rows
  from the same meeting are never treated as independent. It is defined only when at
  least two meetings contribute trials to that rate; otherwise bounds are `NaN`. The
  nonparametric bootstrap also collapses to `[0, 0]` when no error was observed, even
  though an unobserved error is still possible.
- **`IndependentWilson`** is a Wilson score interval over the pooled trial counts. It
  assumes every evaluated speaker row is independent, ignores meeting clustering and is
  therefore optimistic; it is reported beside the bootstrap so a zero observed error
  keeps a non-zero upper bound (for example 0/15 trials gives `[0, 0.204]`). `DER` is a
  ratio of seconds, not a binary proportion, so it has the cluster bootstrap only.

Intervals describe how much the corpus itself supports; with a handful of meetings the
intervals are wide and remain a corpus-size statement, not production calibration.
Calibration candidates do not carry intervals yet.

When `referenceSegments` is present, diarization is scored independently:

- overlap-aware active-speaker DER with configurable reference-boundary collar (`collarMs`, default 250 ms);
- exact mapped active-speaker set equality is correct, including perfect multi-speaker overlap;
- adjacent/overlapping same-speaker reference annotations are merged before collar placement;
- missed speech, false alarm and speaker confusion durations;
- JER from per-reference-speaker Jaccard scores after optimal overlap mapping;
- reference/hypothesis speaker counts, missed and extra speakers;
- `diarization.json` plus per-meeting mappings in `results.json`.

`MeetingEvalCalibrator` sweeps `MinScore` and `MinMargin`; `MaxRechecks` is fixed per run.
For query `best`, every candidate replays per-snippet classification and ranking. When the duplicate
veto is enabled, every candidate also recomputes duplicate groups and their keeper across all resolved
speakers, including unlabeled competitors, using the same raw-margin tie-break as production. Exact observed
score/margin breakpoints are retained. The best candidate is provisional. A corpus with only positive
examples can select `MinScore=-1`; that is not a usable production threshold.

Every JSON artifact and the summary CSV include run configuration and corpus/model provenance.
`run-context.json` is emitted separately as well, including corpus SHA-256, oracle/system mode,
thresholds, snippet limits, overlap/veto policy, aggregation, normalization and model identifiers.

## Actual E2E runs on this branch

The numerical runs below predate the evaluation-accounting audit and are retained as historical
regression evidence. Do not mix them with post-audit runs.

Same 10 s `sr-data` two-speaker mix, `whisper-tiny`, Sortformer Q8_0, `hr16` speaker model.

### Known

Enrolled `fangjun` and `leijun`; `MinScore=0.5`, `MinMargin=0`:

- 2 speakers, 2 evaluated, 2 PersonCorrect;
- FAR 0, FRR 0, accuracy 1, coverage 1;
- resolve CPU ~111.9 ms/audio s;
- best calibrated threshold `-1 / 0` because there are no negative examples — **not production**.

### Unknown

Empty voiceprint store; both expected unknown:

- 2 speakers, 2 true rejects, 2 unknown rejected;
- unknown rejection 1, FAR 0, coverage 0;
- 2 pending `UnknownSpeaker` clusters persisted.

### Ambiguous

Duplicate identical `fangjun` voiceprint + `MinMargin=0.1`:

- speaker 1 `Ambiguous`, margin 0;
- speaker 2 Known;
- FAR 0, FRR 0.5, ambiguous 1, coverage 0.5.

These prove the **E2E eval paths execute**, not `fr/en`, production accuracy,
diarization accuracy, or calibrated thresholds.

## Per-language and per-condition calibration

Outputs also include:

- `thresholds-by-language.json`
- `thresholds-by-condition.json`

`MeetingEvalCalibrator.CalibrateSet` groups raw rows by `Language` and `Condition`.
A global threshold can hide French/English or clean/noisy/overlap differences.

## Real Common Voice fr/en corpus run

A 16-meeting corpus was generated from `fixie-ai/common_voice_17_0` (unofficial mirror,
CC-0) with 6 French + 6 English speakers, 5 clips each. Audio is not committed.
Meetings cover clean known, known+unknown, unknown+unknown, pink-noise, 1 s turns,
2 s overlap, and close-voice candidates.

Run configuration: `whisper-tiny`, Sortformer Q8_0, `hr16`, `MinScore=0.5`,
`MinMargin=0.05`, `MaxRechecks=1`, CPU 1 thread.

Aggregate:

- 16 meetings, 30 diarized speakers, 29 evaluated;
- target 19, non-target/unknown 10;
- PersonCorrect 17/19;
- FAR 0.10, FRR 0.2632, unknown rejection 0.90;
- accuracy 0.7931, balanced error 0.1816, coverage 0.5172;
- resolve CPU ~160.4 ms/audio s;
- global provisional best `MinScore=0.468`, `MinMargin=0.039`.

Per language:

- `en`: FAR 0, FRR 0, unknown rejection 1; provisional best `-1 / 0.072`;
- `fr`: FAR 0.25, FRR 0.444, unknown rejection 0.75; provisional best `0.635 / 0.039`.

Important failures:

- one French unknown close-voice candidate was falsely accepted as an English known speaker
  (score ~0.635, margin ~0.381);
- French overlap swapped the two expected identities;
- diarization itself was inconsistent: one French clean meeting produced 3 speaker ids,
  while French known+unknown/noisy/short meetings produced only 1;
- therefore these metrics mix diarization, segmentation and identity errors.

This is **not production calibration**. It is evidence that `fr` and close-voice cases need
more data, better diarization/segmentation, and language-specific thresholds.

## Ecological long-form corpus

Two small long-form cases complement the adversarial corpus:

- **SUMM-RE `004c_PAPH`** (`linagora/SUMM-RE`, CC BY-SA 4.0): four French speakers, individual
  headset tracks. The test mix is the sum of tracks from 120-300 s; enrollment uses annotated
  speech from 0-120 s. Speakers `013`/`014` are known, `015`/`016` unknown. This preserves natural
  turn-taking and overlap, but the meeting scenario is designed and the mix is derived.
- **AMI `EN2001a`** (official corpus via `ggfox00000/dia-AMICorpus-all`, CC BY 4.0): a real English
  non-scenario meeting. The test is the native headset mix from 600-900 s; enrollment uses annotated
  speech from 300-600 s. Speakers `B`/`D` are known, `A`/`C`/`E` unknown.

The expanded lot adds:

- **SUMM-RE `020c_EBPZ`**: a Zoom meeting with four French speakers; `053`/`057` known,
  `017`/`063` unknown;
- **AMI `EN2001b`**: cross-session test of participant `FEO066` (channel `A`), enrolled from
  `EN2001a` channel `B`; the other three participants are unknown;
- **AMI `EN2002a`**: a second English group; `A`/`B` known, `C`/`D` unknown;
- **AMI `EN2001d` / `EN2001e`**: two more cross-session meetings for `FEO066` and `MEE067`;
- **AMI `EN2002b`**: cross-session second-group test for `FEO070` and `MEE073`.

Audio is not committed. Enrollment and test audio are disjoint. These cases are too small for
production calibration; they separate long-form diarization/segmentation failures from identity
matching failures.

### Actual ecological E2E run

Configuration: `whisper-tiny`, Sortformer Q8_0, `hr16`, `MinScore=0.5`, `MinMargin=0.05`,
`MaxRechecks=1`, CPU 1 thread, DER collar 250 ms.

Aggregate over 480 s:

- 2 meetings, 8 diarizer clusters, 8 evaluated; 4 targets and 4 unknowns;
- PersonCorrect 4/4; true accept 4, false accept 2, false reject 0, true reject 2;
- FAR 0.50, FRR 0, unknown rejection 0.50;
- accuracy 0.75, balanced error 0.25, coverage 0.75;
- resolve CPU ~39.4 ms/audio s;
- DER 0.2089, JER 0.2836; reference/hypothesis speakers 8/8, missed/extra 0/0;
- reference speech 339.08 s: correct 268.49 s, missed 28.39 s, false alarm 0.25 s,
  speaker confusion 42.20 s.

Per meeting:

| Meeting | DER | JER | FAR | FRR | Unknown rejection |
|---|---:|---:|---:|---:|---:|
| SUMM-RE FR | 0.0600 | 0.1945 | 0.50 | 0 | 0.50 |
| AMI EN | 0.2776 | 0.3727 | 0.50 | 0 | 0.50 |

Important failures:

- SUMM-RE unknown `015` was accepted as known `013` (score ~0.600, margin ~0.116);
- AMI unknown `C` was accepted as known `B` (score ~0.873, margin ~0.545);
- AMI diarization missed 27.52 s and confused 36.90 s despite finding the right speaker count;
- therefore speaker-count accuracy alone is insufficient, and identity errors remain even when
  all known speakers are correctly recognized.

Provisional calibration on these eight rows selects global `MinScore=0.599755`, `MinMargin=0`
(FAR 0.25, FRR 0, unknown rejection 0.75), still with one false acceptance. French selects
`0.600 / 0`; English selects `-1 / 0.55` with FRR 0.5. These are **not production thresholds**.

### Expanded five-meeting run and duplicate veto

The expanded lot contains 5 meetings / 1260 s, 20 diarizer clusters, 9 targets and 11 unknowns.
With the same models and `MinScore=0.5`, `MinMargin=0.05`, `MaxRechecks=1`:

| Policy | FAR | FRR | Unknown rejection | Accuracy | Coverage | Ambiguous |
|---|---:|---:|---:|---:|---:|---:|
| Default best-of-snippets | 0.3636 | 0.1111 | 0.6364 | 0.7500 | 0.6000 | 2 |
| Duplicate-person veto | **0.0000** | 0.1111 | **1.0000** | **0.9500** | 0.4000 | 6 |

Diarization is unchanged: DER 0.2175, JER 0.2385, reference/hypothesis speakers 20/20,
missed/extra 0/0. Resolve CPU is ~33.0 ms/audio s.

Diagnostics showed that all four false accepts had two snippets agreeing on the same wrong person.
A majority vote alone would therefore keep them. Each false identity also collided with a stronger
cluster in the same meeting. The optional veto keeps the cluster with the highest **mean matching Known-snippet
score**, not the highest single score; this matters for AMI unknown `C`, whose best snippet scored
higher than true `B` but whose mean score was lower.

The four downgraded rows set `AcceptancePolicyRejected=true`, so threshold calibration cannot
silently reaccept them. The remaining false reject is the AMI cross-session known speaker, whose
two snippets are both `Ambiguous`. Provisional calibration still selects `0.427234 / 0` and can
reintroduce a different false acceptance by lowering thresholds; this remains **non-production**.

### Eight-meeting cross-session run

The corpus now has 8 meetings / 2160 s, 32 diarizer clusters, 15 targets and 17 unknowns. With the
duplicate veto enabled:

| Overlap policy | FAR | FRR | Unknown rejection | Accuracy | Coverage |
|---|---:|---:|---:|---:|---:|
| Disabled | 0.0556 | 0.1429 | 1.0000 | 0.9063 | 0.4063 |
| Max ratio 0.50 | 0.0556 | 0.1429 | 1.0000 | 0.9063 | 0.4063 |

Diarization is unchanged: DER 0.2811, JER 0.3252, 34 reference vs 32 hypothesis speakers, with
2 missed and 0 extra. The remaining false acceptance is AMI `EN2001e` channel `A` (`FEO066`),
matched to `ami2002-B` instead of `ami-B`; the false rejects are cross-session known speakers in
`EN2001b` and `EN2001d`.

The 0.50 overlap filter skipped 7 selected snippets, but aggregate identity metrics did not change.
It also promoted lower-ranked clean snippets: one true AMI score improved, while the remaining false
acceptance became stronger. Therefore overlap filtering is useful diagnostics and an optional
conservative rule, not an automatic fix.

### Oracle identity comparison

`--oracle-identity` builds resolver turns from `referenceSegments`; DER/JER still describe the real
Sortformer output. On the same 8 meetings:

| Identity input | Speakers | FAR | FRR | Unknown rejection | Accuracy | Coverage |
|---|---:|---:|---:|---:|---:|---:|
| System + duplicate veto | 32 | 0.0556 | 0.1429 | 1.0000 | 0.9063 | 0.4063 |
| Oracle reference turns | 35 | 0.0500 | 0.2000 | 0.9500 | 0.8857 | 0.3714 |
| Oracle + overlap 0.50 | 35 | **0.0476** | **0.0714** | **1.0000** | **0.9429** | 0.4000 |

DER remains 0.2811 and JER 0.3252 in all three runs. Perfect segments alone do not fix identity:
they expose more reference speakers and more short/overlapping snippets. With overlap filtering,
one false accept and one false reject remain, both involving confusion between enrolled `ami-B`
and `ami2002-B` in AMI `EN2001e`/`EN2001b`. This points to the matcher, enrollment diversity and
open-set normalization rather than diarization alone.

### Query and enrollment aggregation comparison

All rows below use oracle turns, overlap ratio 0.50 and the duplicate veto:

| Enrollment | Query | Enrollment scoring | FAR | FRR |
|---|---|---|---:|---:|
| 1 clip | best | max | 0.0476 | 0.0714 |
| 3 clips | best | max | 0.1000 | 0.2000 |
| 3 clips | mean | max | 0.1000 | 0.2000 |
| 3 clips | best | mean | 0.0500 | 0.1333 |
| 3 clips | best | median | **0.0476** | **0.0714** |
| 3-clip centroid | best | max | 0.0476 | 0.0714 |
| 3-clip centroid | mean | max | 0.0952 | 0.0714 |

On this small corpus, raw multi-enrollment `max` overfits and query `mean` can introduce new false
accepts. Enrollment `median` matches the single-enrollment baseline without the `max` degradation.
Defaults remain `best` query + `max` enrollment for compatibility; alternatives are opt-in.

### AS-Norm experiment

Leave-one-out AS-Norm was tested on the same oracle + overlap 0.50 setup with raw cosine diagnostics
preserved. At `MinScore=0.65`, `MinMargin=0.05`, FAR rose to 0.40 and FRR to 0.3333, versus the raw
baseline FAR 0.0476 / FRR 0.0714. Provisional calibration still gave FAR 0.30 / FRR 0.3333.

The eight enrolled people are not a representative impostor cohort: z-score normalization amplified
low raw cosine scores when the rest of the cohort scored even lower. `--score-normalization asnorm`
is therefore experimental and disabled by default. A useful AS-Norm needs an independent impostor
utterance cohort, not only the enrolled profiles.

### Larger embedding model A/B

Candidate: `MCplayer/voxblink2_samresnet100_ft` (`avg_model.onnx`), SimAM-ResNet100 + ASP,
~50.2 M parameters, 256 dimensions, multilingual, 201 MB, repository-declared Apache-2.0.
Source SHA-256 `0d92ee34668d8eb24a02df4e7869fd4bde661220a137e045f29e4a0c85eb4004`;
the sherpa-compatible metadata-added copy used here has SHA-256
`d5cf1f2239d1baa26aa54e667809f9a83e064e5c7bfb1c54b42b7493496f3122`.

Same 8 meetings, oracle turns, overlap 0.50, one enrollment clip, query `best`, enrollment `max`,
no score normalization:

| Model / threshold | FAR | FRR | Unknown rejection | Accuracy | CPU ms/audio s |
|---|---:|---:|---:|---:|---:|
| ResNet34, 0.50 / 0.05 | **0.0476** | 0.0714 | **1.0000** | 0.9429 | **66.8** |
| ResNet100, 0.50 / 0.05 | 0.2500 | **0.0667** | 0.7500 | 0.8286 | 201.3 |
| ResNet100, 0.55 / 0.184625 | 0.0500 | **0.0000** | 0.9500 | **0.9714** | 202.6 |

The calibrated ResNet100 run is a real rerun, not only a threshold simulation. It improves FRR but
not FAR, at roughly 3x CPU. The exact calibrated margin was unstable between runs: a false acceptance
moved from 0.18462 to 0.18929, while the weakest true match had margin 0.1874. No stable margin
separated them on this corpus.

Recommendation: keep ResNet34 as default. ResNet100 remains a candidate for a larger, disjoint dev
set with repeated runs; it is not adopted from this tiny corpus.
