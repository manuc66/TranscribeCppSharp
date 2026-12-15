# Mise à jour transcribe.cpp v0.6.0

Branche `feat/upgrade-transcribe-0.6.0` mergée dans `main`, wrapper/Interop/bundle/CLI **0.6.0**, natifs
`Native.*` **0.6.0**.

## Ce qui est en place

- Pin v0.6.0 (`fcdf11ce`), bindings régénérés (171 fonctions, 49 structs, 20 enums),
  5 natifs et catalogue 85 modèles re-épinglés.
- Surface C# : streaming diarisation (`DiarizeSession.BeginStream/Feed/Flush/Reset/
  ReadResult`), `metadata_only`, `transcript_style`, extension Nemotron-3-Diarization.
- `models.json` : 84 alias, soit tous les dépôts `-gguf` publics de `handy-computer`
  (ajout des 8 modèles manquants des catalogues 0.5 et 0.6 ; `phonon-2` reste bloqué par
  un dépôt HuggingFace en 401).
- CLI : `--transcript-style` ; UI : sélecteur de style de transcription, sonde de
  capacités en `metadata_only`, rôle `turn` étiqueté/filtrable.
- Tests réels sur modèles adaptés épinglés par `scripts/run-integration-tests.sh` :
  Cohere Transcribe 2 Nano Q4_K_M, Nemotron-3-Diarization Q8_0,
  nemotron-labs-unified-asr-0.6b Q4_K_M (buffered streaming), plus Sortformer.

## Limites connues

Voir la section « Reste non couvert (0.6) » dans
[functional-coverage-0.6.0.md](functional-coverage-0.6.0.md).
