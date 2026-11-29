# Note pour la personne qui travaille sur l'identification des locuteurs

*Concerne la branche `feat/upgrade-transcribe-0.5.2` (rebasée sur `origin/main` ; ne contient PAS la branche identification `feat/local-voiceprint`).*

## 1. Ce que fait cette branche

Montée de la version native épinglée **transcribe.cpp v0.4.2 → v0.5.2** (commit `af4ea6d4…`),
et tout ce qui en découle mécaniquement. **Rien n'est mergé, rien n'est poussé.**

- `build/TRANSCRIBE_VERSION` → `0.5.2`, `build/TRANSCRIBE_COMMIT` → `af4ea6d44ebf23ab6b70b6d698b8bb50d2ec3982`.
- Bindings régénérés (`scripts/regenerate-bindings.sh`, .NET SDK 10.0.403) :
  `ffi/c/transcribe.h`, `ffi/c/transcribe/*.h` (+ `transcribe/turn.h`), `ffi/rust/transcribe_sys.rs`,
  `generated/TranscribeCppSharp.Interop/NativeMethods.cs`. 164 fonctions, 47 structs, 18 enums.
- Natifs re-téléchargés pour les 5 RID + re-pin sha256 :
  `build/native-sha256.json`, `build/native-libs-sha256.json`
  (assets upstream `transcribe-native-0.5.2-…`, `FetchNative --verify --all` OK).
- Catalogue upstream re-épinglé v0.5.2 (79 modèles au lieu de 77 : **+ `smart-turn-v3.2`, `sava`**) :
  `catalog/catalog.zip`, `catalog/SHA256SUMS`, `catalog/PINNED.json`, `catalog/README.md`.
- Couche C# haut niveau, minimale et non cassante :
  `BackendDevice.DeviceUuid` (nouveau, `string?`, défaut `null`),
  `TranscribeRole.Turn` (= `Role.RoleTurn` = 1u<<4).
  L'API `transcribe_turn_*` existe dans l'interop générée mais **n'est pas encore enveloppée** en C# haut niveau.
- Tests ajustés : `CatalogPinningTests` (`v0.5.2`), compte catalogue `77 → 79`.
- **Build OK, `dotnet test` OK** : 685 + 382 + 65 + 60 tests, 0 échec (7 ignorés, tests sans modèle).

### Changements transcribe.cpp v0.4.2 → v0.5.2 à connaître

- **ABI cassée (pré-1.0, « minor peut casser »)** : version mineure 4→5 ;
  `transcribe.abihash` `f99ad4169374b8f3` → `d550d6960224e260` ;
  `transcribe_device_info` gagne `device_uuid` en fin de struct ;
  nouveaux ids ABI TURN 29–32 ; épinglage de version exact + bindings régénérés obligatoires.
- **Nouvelle fonctionnalité : détection de fin de tour** (rôle `TRANSCRIBE_ROLE_TURN`),
  `include/transcribe/turn.h`, `transcribe_turn_run`, `transcribe_turn_stream_feed`,
  `transcribe_turn_stream_feed_batch`, `transcribe_turn_stream_flush`, `transcribe_turn_get_result`,
  accesseurs `transcribe_turn_probs` / `transcribe_turn_speech_probs`, `docs/turn.md`.
- **`device_uuid`** sur `transcribe_device_info` (hex 8-4-4-4-12 minuscule, `NULL` si inconnu ;
  Vulkan + CUDA ; matcher `device_uuid`, puis `device_id`, comparer `kind` ; non garanti unique).
- **Phrase boosting vocabulaire Parakeet** : `transcribe_run_params.vocabulary` honoré
  (TDT + RNN-T, pas CTC ni streaming ; bonus 8.0, `TRANSCRIBE_VOCABULARY_BOOST` ;
  advertise `TRANSCRIBE_FEATURE_VOCABULARY`). Côté wrapper : `RunParamsBuilder.WithVocabulary`.
- **ggml 0.26.0 → 1.0.0 → 1.1.0** re-vendorisé ; **`TRANSCRIBE_USE_SYSTEM_BLAS` défaut ON→OFF** ;
  correctif Vulkan (handles physiques conservés, Windows peut réordonner les GPU).
- **VAD** : clarifications, API inchangée ; sémantique **lookahead** (`first_frame` = trames *jugées* ;
  `stream_flush` renvoie toutes les trames non jugées). **Silero sans lookahead, inchangé.**
- Côté upstream Rust seulement : crate `transcribe-types`, etc. (sans impact C#).

## 2. Ce que ça change pour l'identification des locuteurs

**Point clé : la plomberie locuteur de ce dépôt est largement indépendante du bump.**
`src/TranscribeCppSharp.Voiceprint` n'utilise **pas** la lib native transcribe.cpp pour les
embeddings : `SherpaOnnxSpeakerEmbedder` s'appuie sur **sherpa-onnx** (`org.k2fsa.sherpa.onnx` 1.13.8,
`.onnx` speaker embedding, CPU local, natif sherpa-onnx à fournir par l'app, poids non bundlés,
SHA-256 du modèle vérifiable). `ISpeakerEmbedder`, `IVoiceprintStore`, matching, `UnknownSpeakerTracker`,
`RetroactiveSpeakerRelabeler`, `AmbiguityRechecker`, `PersonCorrectEvaluation`, etc. sont des couches
au-dessus. `ModelSha256Verifier` vérifie le SHA-256 du modèle locuteur.

**transcribe.cpp, lui, n'a pas de reconnaissance de locuteur.** Comme noté dans le `CHANGELOG` du
wrapper : *« transcribe.cpp has no combined ASR+diarizer entry point »*. Le rôle `TRANSCRIBE_ROLE_DIARIZE`
(diarisation, ex. **Sortformer** : qui parle quand, `Model.CreateDiarizeSession`) est **distinct** de
l'identification (qui est qui, via embeddings sherpa-onnx + voiceprints ici). v0.5.2 n'ajoute **rien**
à la diarisation ni à la reconnaissance locuteur upstream.

Ce qui change pour la branche identification :

- Les branches locuteur doivent quand même suivre le bump natif pour tout ce qui passe par
  transcribe.cpp (ASR, diarisation, VAD Silero, `transcribe_run_params.vocabulary`).
- `device_uuid` peut servir à identifier de façon stable le périphérique audio/compute… attention,
  c'est un **GPU** (Vulkan/CUDA), pas un locuteur. Ne pas confondre `BackendDevice.DeviceUuid`
  avec un identifiant de personne.
- Segments amont plus propres (voir §3) → meilleure qualité des snippets voiceprint.

## 3. Potentiel lien : détection de fin de tour + identification des locuteurs

*Intention clarifiée : « potentiellement la détection de fin de tour peut être utile pour les
voiceprints, ou pas en fait ». Voir le verdict en §6. Le raisonnement ci-dessous reste à valider
par mesure, pas une décision prise.*

**Ce que la détection de fin de tour EST (v0.5.2, rôle TURN).**
Modèle qui écoute l'audio 16 kHz mono et renvoie une **probabilité que le locuteur a fini son tour**
(proche de 0 : continuera ; proche de 1 : terminé). Un silence seul est un mauvais signal ;
le modèle écoute *comment* on parle. Deux modèles (non bundlés, à télécharger) :

| | Smart Turn v3.2 (Pipecat) | SAVA (Inworld) |
|---|---|---|
| Mode | un clip à la fois (8 dernières s) | streaming 40 ms |
| `transcribe_turn_run` | oui | oui |
| `transcribe_turn_stream_*` | non (`frame_samples=0`) | oui |
| Proba parole/trame `has_speech` | non | oui (lookahead 3 trames) |
| Seuil par défaut | 0.5 | 0.9 |
| Autres rôles | aucun | **+ `TRANSCRIBE_ROLE_VAD`** |

**Ce que la détection de fin de tour N'EST PAS.** Ce n'est pas de la diarisation, pas de
l'identification de locuteur, pas un séparateur de locuteurs. Elle ne dit pas *qui* parle,
seulement *si* le tour est fini. Elle ne remplace pas Sortformer ni le voiceprint.

**Pourquoi c'est pertinent pour l'identification des locuteurs (hypothèses à tester).**

1. **Meilleure segmentation → meilleurs snippets voiceprint.**
   `SpeakerSnippetExtractor` / `SpeakerSnippet` produisent des extraits par locuteur à partir de
   segments amont. La fin de tour donne des **frontières de tour propres** (fin réelle de parole,
   pas juste un silence), ce qui peut améliorer la qualité d'enrôlement (`PersonCorrectEvaluation`,
   FAR/FRR) et les voiceprints propres → matching plus fiable. Comparer snippets à frontières
   TURN vs snippets à frontières VAD seulement, sur le même corpus.
2. **SAVA = VAD + fin de tour en un seul modèle.**
   Rôle `VAD` + `has_speech` + streaming 40 ms : une source unique de *trames de parole* et de
   *frontières de tour* pour découper l'audio avant diarisation/voiceprint, **sans VAD Silero séparé**
   (qui reste disponible et inchangé). Attention : SAVA renvoie « speech vs non-speech », pas la
   séparation de locuteurs.
3. **Multi-locuteurs / réunions.** `transcribe_turn_stream_feed_batch` traite plusieurs flux en un
   appel (« many users talk to one model, much faster than one feed each ») — pertinent pour
   `feat/meeting-analytics*`. Batching de flux ≠ attribution de locuteur ; combiner TURN (quand
   couper) + diarisation (qui parle) + voiceprint (quelle personne).
4. **Interaction avec une recherche anti-biais.**
   *(Cf. session LexiSharp « Biais humains dans le classement des corpus ».)*
   Si la segmentation change (frontières de tour vs silence), **les distributions d'entrée du
   classement/voiceprint changent** → risque de décalage de calibration, et tout audit de biais sur
   le classement des corpus/locuteurs devrait être refait sur les segments produits par TURN.
   FAR/FRR (`PersonCorrectEvaluation`) mesurés sur snippets à frontières VAD ≠ sur snippets à
   frontières TURN. À mesurer, pas supposer.
5. **VAD sans lookahead vs avec.**
   Les clarifications v0.5.2 `first_frame`/`flush` comptent les trames *jugées*. Silero (sans
   lookahead) est inchangé ; un consommateur streaming VAD doit lire `first_frame` correctement.
   SAVA (lookahead 3) a ses propres règles `speech_first_frame`/`n_speech_probs`.
6. **`TRANSCRIBE_VOCABULARY_BOOST` (Parakeet).**
   Avec le phrase boosting, on peut amorcer les **noms des locuteurs connus** (ex. enrôlés) pour
   l'ASR, indépendamment du voiceprint. ASR ≠ identification, mais ça réduit les erreurs sur les noms.

**Reste à faire si on poursuit (non fait ici).**
Exposer une surface C# haut niveau pour `transcribe_turn_*` (rôle `Turn`, sessions,
`transcribe_turn_result`, speech probs), fournir/épingler les modèles **Smart Turn v3.2** / **SAVA**
(`.gguf`, SHA-256, comme pour le modèle sherpa-onnx), décider de la règle de seuil
(`threshold`, 0.5 vs 0.9), et concevoir le pipeline segmentation → diarisation → voiceprint.
**Verdict honnête (voir §6).** Potentiellement utile, pas garanti ; probablement *complémentaire*
plutôt que remplaçante ; à mesurer.

## 4. Coordination entre branches (IMPORTANT)

Plusieurs branches touchent **les mêmes fichiers épinglés / générés**. Éviter un double bump
ou des `sha256` divergents. **Cette branche est la base recommandée** pour toute branche qui a
besoin de transcribe.cpp v0.5.2 ; sinon merger `feat/upgrade-transcribe-0.5.2` d'abord, puis rebaser.

- `build/TRANSCRIBE_VERSION`, `build/TRANSCRIBE_COMMIT`, `build/native-sha256.json`,
  `build/native-libs-sha256.json`, `build/WRAPPER_VERSION` (non touché ici)
- `ffi/c/**`, `ffi/rust/transcribe_sys.rs`, `generated/TranscribeCppSharp.Interop/NativeMethods.cs`
- `catalog/PINNED.json`, `catalog/SHA256SUMS`, `catalog/catalog.zip`, `catalog/README.md`
- `tests/.../CatalogPinningTests.cs`, `UpstreamCatalogEmbeddingTests.cs`, `UpstreamCatalogDetailTests.cs`

Branches locuteur connues : `feat/local-voiceprint`,
`feat/meeting-analytics`, `feat/meeting-analytics-voiceprint`
(worktree `/tmp/opencode/TranscribeCppSharp-meeting-voiceprint`), `feat/meeting-analytics-voiceprint`.
Si votre branche identification (ex. `feat/local-voiceprint`) n'inclut pas cette branche, rebasez
la vôtre sur `feat/upgrade-transcribe-0.5.2` plutôt que de refaire les étapes 1–4 à la main.

## 5. Faits vérifiés vs hypothèses

**Vérifié dans ce dépôt / upstream (v0.5.2 tag `2b6b5d23…`, commit `af4ea6d4…`).**
Versions/pins, `git diff v0.4.2..v0.5.2`, `docs/turn.md`, API `turn.h`, rôle `VAD` de SAVA,
`has_speech`, seuils 0.5/0.9, `transcribe_turn_stream_feed_batch`, `TRANSCRIBE_FEATURE_VOCABULARY`
(parakeet TDT/RNN-T), `device_uuid`, `TRANSCRIBE_USE_SYSTEM_BLAS`, ggml 1.1.0, Voiceprint =
sherpa-onnx, `SpeakerSnippetExtractor`, `PersonCorrectEvaluation`, branches existantes,
build + `dotnet test` verts, `check-upstream.sh`, `scripts/regenerate-bindings.sh`, `FetchNative`.

**Vérifié (API réelle, exécutée).** `TurnSessionTests` (Smart Turn v3.2 Q8_0) + `SavaTurnStreamingTests`
(SAVA Q8_0) sur audio réel `jfk.wav`, contre la lib native v0.5.2 : rôles, info, `run`, streaming,
`feed_batch`, `flush`, `reset`, seuils, `ErrNotImplemented`/`ErrUnsupportedRole`, timings. JFK
(`…and ask not what your country can do for you.`) → Smart Turn P≈0.946 / tour fini.
**Annulation** (`SetAbortCallback`, `CancellationToken`) testée (`TurnAbortTests`, `TurnSessionTests`).

**Non vérifié / hypothèse.** Aucune mesure de *qualité métier*. Que TURN améliore la segmentation
voiceprint, la calibration FAR/FRR, ou le classement des locuteurs est **à tester**, pas acquis.
TURN **ne** fait **pas** d'identification de locuteur.

## 6. Réponse directe : la détection de fin de tour est-elle utile pour les voiceprints ?

**« Peut-être. Pas garanti. À mesurer. »** La plupart du travail de segmentation nécessaire au
voiceprint est déjà couvert, et la détection de fin de tour n'attaque qu'une partie.

**D'abord, une précision de vocabulaire.** `SpeakerSnippetExtractor` appelle `turn` ce qui est en
réalité un **segment de diarisation** (`SpeakerSegmentResult(Start, End, SpeakerId, Probability)`,
sorti de `DiarizeSession`, ex. Sortformer). Le `turn` de `SpeakerSnippetExtractor`, ce n'est **pas**
un `transcribe_turn_*` TURN. La détection de fin de tour v0.5.2 serait une **raffinement en amont**,
pas un remplacement.

**Ce dont un voiceprint a réellement besoin d'une segmentation :**
1. **Pureté locuteur** — snippet = seulement la personne cible. → **Diarisation** (Sortformer),
   pas TURN. TURN ne sépare pas les locuteurs.
2. **Frontières propres** — ne pas couper un mot, ne pas inclure de silence/autre voix au bord. →
   **VAD Silero + `paddingMs`** aujourd'hui. TURN peut **nettoyer la fin de parole**.
3. **Durée suffisante** pour un embedding stable. → déjà `minTurnMs`, `MaxSnippetMs`, politiques
   `AudioQuality*` ; (cf. session précédente : **pas de durée universelle codée**, `minTurnMs=0`,
   `SourceSampleCount=1` possibles).
4. **Qualité acoustique** — pas d'overlap, pas de bruit, pas de musique. → `AudioQualityAnalyzer`,
   `AudioQualityPolicy`, `VoiceprintQualityAnalyzer` ; **TURN ne détecte pas l'overlap.**

**Ce que la fin de tour apporte, et ce qu'elle n'apporte pas.**
- ✅ Frontière *fin de parole* plus fiable que « silence dépassé X ms » (le modèle écoute comment on
  parle, pas juste une pause — une pause n'est pas une fin de tour).
- ✅ Souvent, fin de tour ≈ changement de locuteur en turn-taking propre → snippet mono-locuteur.
- ❌ Ne dit **pas qui** parle. Ne dit **pas** changement de locuteur. Un changement de locuteur peut
  arriver **sans** fin de tour (interruption/overlap, back-channel « mhm », intervention) ; une fin
  de tour peut arriver **sans** changement (même locuteur continue après une pause, pensée finie).
- ❌ N'enlève pas l'overlap ni améliore l'acoustique.
- ❌ Ne remplace pas la diarisation ni le voiceprint.

**Faut-il l'ajouter à la branche identification ?**
**Complémentaire, à évaluer** — pas un remplacement. Garder diarisation (pureté) + VAD (silence) +
qualité ; tester TURN pour **affiner les frontières** des snippets. **Mesurer avant de conclure**,
sur le même corpus, avec les outils déjà présents : `DiarizedVoiceprintSmoke`
(Sortformer → SpeakerSnippetExtractor → matcher), `PersonCorrectEvaluation`, **FAR/FRR**
(`PersonCorrectEvaluator`), `AmbiguityRechecker`, `VoiceprintQualityAnalyzer`.
Comparer trois configurations de segmentation identiques par ailleurs : (a) diarisation seule,
(b) diarisation + VAD/Silero, (c) (a ou b) + TURN. Regarder : score de match, FAR/FRR,
taux d'enrôlement accepté, durée moyenne snippet, et **toute métrique de calibration/biais**
(la segmentation change la distribution d'entrée ; refaire l'audit). Si (c) ne bat pas (b)
significativement sur les mêmes données, **ne pas en dépendre**.

**Réponse courte pour ton collègue :** « utile potentiellement pour nettoyer les frontières de tour
→ snippets voiceprint plus propres, surtout les fins de parole et le turn-taking simple ; à défaut,
la diarisation + VAD + qualité existantes suffisent souvent. Pas un substitut à l'identification.
À trancher par une mesure FAR/FRR. »
