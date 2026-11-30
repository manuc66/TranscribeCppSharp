# VoiceprintEval

Local **enroll + identify evaluation harness**. No diarization, no re-verification, no UI, no cloud.

## Requirements

- sherpa-onnx speaker embedding model (not bundled)
- sherpa-onnx native runtime for target RID
- **16-bit PCM WAV, 16 kHz**, mono or stereo (downmixed); **no resampling** in this harness
- `TranscribeCppSharp.PcmExtensions.ReadWavToPcm`

This sample includes linux-x64 runtime only. Other platforms replace package.

## Corpus

```json
{
  "persons": [
    {
      "id": "alice",
      "displayName": "Alice",
      "language": "fr",
      "condition": "clean",
      "enrollment": ["alice-fr-a.wav", "alice-en-a.wav"],
      "test": ["alice-fr-test.wav", "alice-en-test.wav"]
    },
    {
      "id": "bob",
      "displayName": "Bob",
      "language": "en",
      "condition": "noisy",
      "enrollment": ["bob-en-a.wav", "bob-fr-a.wav"],
      "test": ["bob-en-test.wav", "bob-fr-test.wav"]
    }
  ],
  "unknown": ["stranger.wav", "short.wav", "overlap.wav"],
  "unknownCases": [
    { "path": "unknown-fr.wav", "language": "fr", "condition": "clean" },
    { "path": "unknown-en.wav", "language": "en", "condition": "noisy" }
  ]
}
```

Each file in `enrollment` is embedded independently and stored in the same local `Voiceprint`; matching
uses the best cosine across those enrollment embeddings. Multiple enrollment files are supported.

Paths resolve relative to manifest. `language` per known person / `unknownCases`; `condition` output.
`fr`, `en`, `cross`, `""`; not validated. `unknown` plain strings unlabeled.
No per-utterance `testLanguage`. `eval` builds transient voiceprints; no audio stored.
No diarization/turn extraction. Unreadable/too-short/unsupported/nonfinite -> `Finite=false`, `HasCandidate=false`.
`corpus.fr-en.example.json` template.

## Commands

```bash
dotnet run --project samples/VoiceprintEval -- eval \
  --model /local/model.onnx \
  --model-id tidyvoicex_samresnet34@hr16-ONNX-sherpa-1.13.8 \
  --manifest corpus.json \
  --out results.json \
  --num-threads 1

dotnet run --project samples/VoiceprintEval -- calibrate \
  --results results.json --out thresholds.json

dotnet run --project samples/VoiceprintEval -- calibrate \
  --results results.json --out thresholds-by-language.json --by-language
```

`dotnet run` syntax varies by SDK; built DLL invocation also works. WAVs must already be 16 kHz 16-bit PCM.
`--model-id` default `filename@sherpa-onnx-1.13.8`; pin explicitly.

`enroll` and `identify` accept `--backend sherpa|redimnet` (default `sherpa`). ReDimNet2 requires a
dynamic feature-input ONNX model and a distinct `ModelId`:

```bash
dotnet run --project samples/VoiceprintEval -- enroll \
  --backend redimnet --model redimnet2-b6-dynamic.onnx \
  --model-id redimnet2-b6-vb2-vox2-lm --model-sha256 <sha256> \
  --manifest corpus.json --store voiceprints.json --num-threads 1
```

## Recommended `fr` + `en` candidate

**`hr16/tidyvoicex-samresnet34-onnx`**, `tidyvoicex_samresnet34.onnx`, ~101 MB, **Apache-2.0**,
ONNX + sherpa-onnx, **cross-lingual/multilingual**, **256-d**, **16 kHz**, **80-d log Mel**,
`VoxCeleb2` + `VoxBlink2` + `TidyVoiceX`; model card `EER 3.07%`, `MinDCF 0.82`, **not measured here**,
**not `fr/en` proof**. `hr16` tested on `sr-data`, not `fr/en`.

## Outputs

`eval`: `bestScore`, `secondBestScore`, `margin`, `personCorrect`, `hasCandidate`, `finite`, `dimension`,
`durationMs`, `pcmSamples`, `embeddingWallMs`, `embeddingCpuMs`, `embeddingAllocatedBytes`, `enrollmentCount`,
`language`, `condition`, `embeddingModelId`; summary CPU/wall totals + `embeddingCpuMsPerAudioSecond`.
Raw top-1; no `SpeakerMatch.Decision`. no `skipped`. no `SpeakerSegmentResult.Probability`.

`calibrate`: sweep `MinScore` + `MinMargin`, `trueAccept`, `falseAccept`, `falseReject`, `unknownRejected`,
`FAR/FRR`, unknown rejection, accuracy, `balancedErrorRate`, `coverage`, `ambiguousCount`, `language`;
best provisional candidate; global + `byLanguage`. **No automatic production threshold.**
`VoiceprintMatcher` actual output uses `Known/Unknown/Ambiguous` + `NeedsReverification`.
Calibration outputs thresholds; apply manually. no `--by-condition`, no `--by-cross-lingual`.

See `docs/voiceprint.md` for full findings, diarization, CPU, storage, `fr/en`, model candidates.

`identify --max-rechecks` + `--recheck-audio` uses `MatchWithRechecks`.
