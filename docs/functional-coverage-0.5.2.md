# Couverture fonctionnelle transcribe.cpp v0.5.2 — C# haut niveau

But : **scope fonctionnel complet**. Deux couches :

1. **Interop généré** `TranscribeCppSharp.Interop.NativeMethods` (`generated/...`, produit par
   `scripts/regenerate-bindings.sh`) : **les 164 `transcribe_*` sont exposés 1:1**, rien n'est
   inatteignable. `AbiLayout` + `AbiValidation` vérifient tailles/alignements/offsets.
2. **Couche haut niveau** `TranscribeCppSharp` (`Model`, `Session`, `VadSession`, `DiarizeSession`,
   `LangIdSession`, **`TurnSession`**, `Backends`, `BackendDevice`, builders, `AbiValidation`…).

Audit mécanique (scan de `src/**`, hors généré) : **159 / 164** fonctions sont appelées par la
couche haut niveau. Restent 5, **toutes couvertes autrement** :

| Fonction native | Couverture |
|---|---|
| `transcribe_model_free` | `Model.Dispose()` ; `ModelHandle.ReleaseHandle()` → `ModelFree` (généré) |
| `transcribe_session_free` | `Session.Dispose()` ; `SessionHandle.ReleaseHandle()` → `SessionFree` (généré) |
| `transcribe_close` | **alias** de `transcribe_session_free` ; `Session.Dispose()` ; `NativeMethods.Close` brut |
| `transcribe_get_model` | `Session.Model` (déjà tenu côté managé) ; `NativeMethods.GetModel` brut |
| `transcribe_open` | équivalent `Model.Load(...)` + `Model.CreateSession(...)` ; `NativeMethods.Open` brut |

Les `transcribe_*_init` (`transcribe_turn_*`, `transcribe_vad_*`, `transcribe_diarize_*`,
`transcribe_langid_*`, `transcribe_*_params_init`, `transcribe_model_load_params_init`,
`transcribe_backend_init_params_init`, `transcribe_whisper_chunk_trace_init`, `transcribe_ext…`…)
sont appelés en interne par les builders / `ReadResult` ; `*_ext_init` restent disponibles en brut.
`transcribe_ext_check` → `Model.CheckExt` ; `transcribe_model_accepts_ext_kind` → `Model.AcceptsExtKind` ;
`transcribe_abi_struct_size`/`_align` → `AbiValidation.StructSize`/`StructAlign` (+ `NativeMethods`).

## Surface complète transcribe.cpp v0.5.2

### Base (héritée, inchangée en 0.5.2 sauf `device_uuid`)

- **Cycle de vie** : `transcribe_model_load_file`, `transcribe_model_free`, `transcribe_session_init`,
  `transcribe_session_free`, `transcribe_open`, `transcribe_close`, `transcribe_get_model`,
  `transcribe_model_load_params_init`, `transcribe_session_params_init`, `transcribe_backend_init_params_init`,
  `transcribe_init_backends`, `transcribe_init_backends_default`, `transcribe_init_backends_ex`.
  → `Model.Load`, `Model.CreateSession`, `Model.Dispose`, `Session.Dispose`, `Backends.*`, builders.
- **Version / ABI** : `transcribe_version`, `transcribe_version_commit`, `transcribe_abi_struct_size`,
  `transcribe_abi_struct_align` → `Backends.Version`, `Backends.VersionCommit`,
  `AbiValidation`, `AbiStruct`.
- **Appareils** : `transcribe_device_count`, `transcribe_device_get`, `transcribe_device_get_info`,
  `transcribe_device_info_init`, `transcribe_model_device`, `transcribe_model_load_params…device`,
  `transcribe_allowed_backends` → `Backends`, `BackendDevice`, `Model.Device`, `ModelLoadParamsBuilder`.
  **v0.5.2** : `transcribe_device_info.device_uuid` → `BackendDevice.DeviceUuid`.
- **Capacités / rôles** : `transcribe_model_supports`, `transcribe_model_get_capabilities`,
  `transcribe_capabilities_init`, `transcribe_model_roles`, `transcribe_model_arch_string`,
  `transcribe_model_variant_string`, `transcribe_model_meta_val_str`, `transcribe_returned_timestamp_kind` →
  `Model.*`, `TranscribeRole`. **v0.5.2** : `TRANSCRIBE_ROLE_TURN` → `TranscribeRole.Turn`.
- **Extensions** : `transcribe_ext`, `transcribe_ext_check`, `transcribe_model_accepts_ext_kind`,
  `transcribe_ext_slot`, `transcribe_*_ext_init` → `Model.AcceptsExtKind`, `Model.CheckExt`,
  extension builders, raw `*ExtInit`.
- **ASR run / batch** : `transcribe_run`, `transcribe_run_params_init`, `transcribe_run_batch`,
  `transcribe_batch_*`, `transcribe_status_string`, `transcribe_set_abort_callback` → `Session.Run*`,
  `BatchResult`, `CancellationToken`, `Status`.
  **v0.5.2 interne** : parakeet `vocabulary` phrase boosting (déjà `WithVocabulary` + `FeatureVocabulary`).
- **Résultats** : `transcribe_full_text`, `transcribe_raw_text`, `transcribe_detected_language`,
  `transcribe_n_segments`, `transcribe_get_segment`, `transcribe_segment_init`, `transcribe_n_words`,
  `transcribe_get_word`, `transcribe_word_init`, `transcribe_n_tokens`, `transcribe_get_token`,
  `transcribe_token_init`, `transcribe_tokenize`, `transcribe_returned_timestamp_kind`,
  `transcribe_get_timings`, `transcribe_timings_init`, `transcribe_print_timings`, `transcribe_reset_timings`,
  `transcribe_batch_returned_timestamp_kind`, `transcribe_session_get_limits`, `transcribe_session_limits_init`,
  `transcribe_get_whisper_chunk_count`, `transcribe_get_whisper_chunk_trace`, `transcribe_whisper_chunk_trace_init` →
  `Session.*`, `SegmentResult`, `WordResult`, `TokenResult`, `TimingsResult`, `Session.GetBatchReturnedTimestampKind`,
  `Session.GetWhisperChunk*`, `WhisperChunkTrace`.
- **Streaming** : `transcribe_stream_begin`, `transcribe_stream_params_init`, `transcribe_stream_feed`,
  `transcribe_stream_finalize`, `transcribe_stream_reset`, `transcribe_stream_get_state`,
  `transcribe_stream_text_init`, `transcribe_stream_update_init`, `transcribe_stream_get_text`,
  `transcribe_stream_last_status`, `transcribe_stream_revision`, `transcribe_stream_n_committed_*` →
  `Session.Stream*`, streaming builders/results.
- **Diarisation** : `transcribe_diarize_*`, `transcribe_sortformer_diarize_ext_init` → `DiarizeSession`.
  (Rappel : transcribe.cpp n'a pas d'ASR+diariseur combiné ; pas de reconnaissance de locuteur.)
- **LangID** : `transcribe_langid_*` → `LangIdSession`.
- **VAD** : `transcribe_vad_*` → `VadSession`. **v0.5.2** : clarifications lookahead/`first_frame`/flush
  (doc ; API inchangée). Silero inchangé.
- **Extensions famille (0.4)** : `transcribe_whisper_run_ext_init`, `transcribe_whisper_*`,
  `transcribe_parakeet_*_ext_init`, `transcribe_moonshine_streaming_stream_ext_init`,
  `transcribe_voxtral_realtime_stream_ext_init`, `transcribe_sortformer_diarize_ext_init`,
  `transcribe_get_whisper_chunk_*` → raw + `Session` + builders.

### NOUVEAU transcribe.cpp v0.5.2 — détection de fin de tour (rôle TURN)

Header `include/transcribe/turn.h`, `TRANSCRIBE_ROLE_TURN`, ABI 29–32. **Toutes les fonctions couvertes
en haut niveau** par `TurnSession` + `TurnParamsBuilder` + `TurnSessionParamsBuilder`, créé via
`Model.CreateTurnSession`, info via `Model.GetTurnInfo` / `TurnSession.GetInfo` :

| Native v0.5.2 | C# haut niveau |
|---|---|
| `transcribe_turn_info_init` | `TurnParamsBuilder`/`TurnSessionParamsBuilder`, `TurnInfoInit` interne ; brut |
| `transcribe_turn_session_params_init` | `TurnSessionParamsBuilder` ; brut |
| `transcribe_turn_params_init` | `TurnParamsBuilder` ; brut |
| `transcribe_turn_result_init` | `ReadResult` ; brut |
| `transcribe_turn_get_info` | `Model.GetTurnInfo()`, `TurnSession.GetInfo()` |
| `transcribe_turn_session_init` | `Model.CreateTurnSession(...)` |
| `transcribe_turn_session_free` | `TurnSession.Dispose()` |
| `transcribe_turn_set_abort_callback` | `TurnSession.SetAbortCallback(Func<bool>?)` + `CancellationToken` sur `Run` ; brut |
| `transcribe_turn_run` | `TurnSession.Run(pcm, configure, ct)` |
| `transcribe_turn_stream_feed` | `TurnSession.Feed(pcm)` |
| `transcribe_turn_stream_feed_batch` | `TurnSession.FeedBatch(sessions, pcm, nSamples)` |
| `transcribe_turn_stream_flush` | `TurnSession.Flush()` |
| `transcribe_turn_stream_reset` | `TurnSession.Reset()` |
| `transcribe_turn_get_result` | `TurnSession.ReadResult()` → `TurnResult` |
| `transcribe_turn_probs` | `TurnResult.Probabilities` + `TurnSession.ReadProbabilities()` |
| `transcribe_turn_speech_probs` | `TurnResult.SpeechProbabilities` + `TurnSession.ReadSpeechProbabilities()` |
| `transcribe_turn_get_timings` | `TurnSession.GetTimings()` → `TimingsResult` |

`TurnResult` : `P`, `Ended`, `Probabilities`, `FirstFrame`, `SpeechProbabilities`, `SpeechFirstFrame`.
`TurnInfo` : `SampleRate`, `MaxAudioMs`, `FrameSamples`, `HasSpeech`, `Threshold`.
`TurnParams.threshold` : `TurnParamsBuilder.WithThreshold` (négatif → défaut modèle).
`TurnSessionParams.n_threads` : `TurnSessionParamsBuilder.WithThreads`.

**Vérifié en exécution réelle** : `TurnSessionTests` (Smart Turn v3.2 Q8_0, 8 tests) +
`SavaTurnStreamingTests` (SAVA Q8_0, 5 tests) + vérification console manuelle, contre le natif
v0.5.2 et `jfk.wav`. Modèles téléchargés avec SHA-256 épinglé dans `scripts/run-integration-tests.sh`.
**Annulation** (`SetAbortCallback`, `CancellationToken`) testée (`TurnAbortTests`).

**Modèles** (non bundlés upstream) : `smart-turn-v3.2` (Pipecat; clip 8 s; pas streaming; seuil 0.5),
`sava` (Inworld; streaming 40 ms; `has_speech`; seuil 0.9; rôle VAD aussi). Catalogue v0.5.2 inclus ;
non ajoutés au `models.json` de l'app (décision produit).
