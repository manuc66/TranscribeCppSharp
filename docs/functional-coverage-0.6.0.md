# Couverture fonctionnelle transcribe.cpp v0.6.0 — C# haut niveau

But : **scope fonctionnel complet** de la version native épinglée.

1. **Interop généré** `TranscribeCppSharp.Interop.NativeMethods` : **171 fonctions
   `transcribe_*`**, 49 structs et 20 enums, générés par `scripts/regenerate-bindings.sh`
   depuis les en-têtes et le FFI Rust de v0.6.0.
2. **Couche haut niveau** `TranscribeCppSharp` (`Model`, `Session`, `VadSession`,
   `DiarizeSession`, `LangIdSession`, `TurnSession`, builders, `Backends`,
   `BackendDevice`, `AbiValidation`…).

Audit mécanique : **166 / 171** fonctions sont appelées par la couche haut niveau. Les 5
restantes sont couvertes autrement, comme en 0.5.2 :

| Fonction native | Couverture |
|---|---|
| `transcribe_model_free` | `Model.Dispose()` |
| `transcribe_session_free` | `Session.Dispose()` |
| `transcribe_close` | alias de session free |
| `transcribe_get_model` | `Session.Model` |
| `transcribe_open` | `Model.Load` + `Model.CreateSession` |

## Nouveautés transcribe.cpp v0.6.0

### Streaming de diarisation (rôle DIARIZE)

| Native v0.6.0 | C# haut niveau |
|---|---|
| `transcribe_diarize_info::supports_streaming` | `DiarizeInfo.SupportsStreaming` |
| `transcribe_diarize_stream_begin` | `DiarizeSession.BeginStream` |
| `transcribe_diarize_stream_feed` | `DiarizeSession.Feed` |
| `transcribe_diarize_stream_flush` | `DiarizeSession.Flush` |
| `transcribe_diarize_stream_reset` | `DiarizeSession.Reset` |
| `transcribe_diarize_result_init` / `transcribe_diarize_get_result` | `DiarizeSession.ReadResult` → `DiarizeResult` |
| `transcribe_nemotron3_diar_diarize_ext_init` | `Nemotron3DiarDiarizeExtBuilder` + `DiarizeParamsBuilder.WithNemotron3DiarExt` |

Sortformer et Nemotron-3-Diarization exposent le stream ; `Flush` produit les mêmes
segments que `Run` sur le même audio. Les tests réels (`UpstreamV06Tests`) tournent sur les
deux modèles adaptés du dépôt : Sortformer et **Nemotron-3-Diarization Q8_0** (les cinq
presets + preset invalide, `Flush == Run`, `Reset`, annulation pré-appel, jeton actif et
**abort en cours de `Feed`**, extension N3DD, chargement `metadata_only`).

### Chargement `metadata_only`

`ModelLoadParamsBuilder.WithMetadataOnly` lit uniquement l'en-tête GGUF : rôles,
capacités, métadonnées, `Tokenize` et infos de rôle répondent comme après un chargement
complet, sans poids ni backend. Toute création de session échoue en `ErrInvalidArg`.
Testé sur Whisper, Sortformer et Nemotron-3-Diarization, y compris sur un GGUF tronqué à
1 Mio (en-tête seul) et sur un fichier invalide ; le `ModelCapabilityProbe` de l'UI
l'utilise désormais aussi pour sonder les modèles sans charger leurs poids, et un test UI
le vérifie sur un vrai modèle.

### Style de transcription

`RunParamsBuilder.WithTranscriptStyle(TranscriptStyle)` envoie le nouveau champ
`transcript_style` (`Default`, `Verbatim`, `Clean`) ; `Feature.FeatureTranscriptStyle`
sonde le support du modèle. Les familles qui ne le prennent pas en charge warning et
gardent leur défaut. Testé avec **Cohere Transcribe 2 Nano Q4_K_M** (DEFAULT == VERBATIM,
CLEAN retire les disfluences d'un audio dédié, batch et timestamps mot) et sur Whisper
pour le repli sans style. La CLI expose `--transcript-style default|verbatim|clean`,
testé bout-en-bout sur le modèle Cohere ; l'UI expose le même sélecteur (visible seulement
si le modèle déclare `TRANSCRIPT_STYLE`, valeur par défaut « Model default »).

La barrière de langue 0.6 est testée sur Whisper (langue annoncée acceptée, code inconnu
rejeté en `ErrUnsupportedLanguage`) ; le commentaire de `WithLanguage` a été mis à jour.

### Catalogue

Catalogue upstream re-épinglé à v0.6.0 : **85 modèles** (au lieu de 79), ajoutant les
deux Cohere Transcribe 2, GigaAM-v4, GigaAM Multilingual-v2, Nemotron-3-Diarization et
nemotron-labs-unified-asr-0.6b. `SHA256SUMS` et `catalog.zip` sont régénérés depuis le tag
et vérifiés par `CatalogPinningTests`.

Le manifeste `src/TranscribeCppSharp/models.json` passe de 76 à **84 alias** : tous les
modèles publics des catalogues 0.5.2 et 0.6.0 y sont désormais — smart-turn-v3.2, sava,
Nemotron-3-Diarization, Cohere Transcribe 2 et Nano, GigaAM-v4, GigaAM Multilingual-v2,
nemotron-labs-unified-asr-0.6b. Seul `phonon-2` reste absent : son dépôt HuggingFace
`handy-computer/phonon-2-gguf` répond 401 et n'apparaît plus dans la liste publique,
donc il n'y a ni révision ni sha256 à épingler. Le rôle `turn` est aussi étiqueté dans
la grille et le filtre de rôles de l'UI.

Le streaming buffered Parakeet 0.6 est testé sur **nemotron-labs-unified-asr-0.6b Q4_K_M** :
tuple hors menu 70/2/5 trames accepté, `chunk=0` rejeté, fenêtre > 120 s rejetée, sentinelle
`< -1` rejetée.

## Reste non couvert (0.6)

- `phonon-2` absent du manifeste : dépôt HuggingFace en 401.
- Pas de test réel de Cohere Transcribe 2 complet (1,4–4,3 Go), GigaAM-v4 ni
  GigaAM Multilingual-v2.
- Pas de modèle DIARIZE non-streaming pour tester le chemin `SupportsStreaming == false`.
- Alias régionaux/`auto` de langue non exercés (les modèles disponibles n'acceptent pas
  `en-US`).
- UI : pas de streaming diarisation ni de goal TURN ; CLI : pas de commande TURN ni de
  streaming diarisation.
- GPU (Vulkan/Metal/CUDA) non exercés en CI.
