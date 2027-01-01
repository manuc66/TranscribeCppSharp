---
title: Dictation history
nav_order: 101
---

# Dictation history

Local history of dictations is stored as one JSON document per dictation in a
directory:

- Linux/other: `$XDG_DATA_HOME/TranscribeCppSharp/dictation-history` when
  `XDG_DATA_HOME` is absolute, else
  `~/.local/share/TranscribeCppSharp/dictation-history`
- Windows: `%LOCALAPPDATA%\TranscribeCppSharp\dictation-history`, else
  `%USERPROFILE%\AppData\Local\TranscribeCppSharp\dictation-history`
- override: `TRANSCRIBE_DICTATION_HISTORY_DIR` (absolute or relative; resolved
  to a full path)

The directory is created owner-only (`0700`) and each file owner-only (`0600`)
on Unix; on Windows the profile ACL applies. Files are **plaintext JSON, not
encrypted with the OS vault** — anyone who can read your user account or disk
can read them. Writes go through a temporary file and an atomic move, and
files over 1 MiB are refused.

## File format (version 1)

```json
{
  "version": 1,
  "savedAt": "2027-01-02T15:30:00.0000000+01:00",
  "rawText": "open ai release notes",
  "deliveredText": "OpenAI release notes",
  "model": "test-models/moonshine-streaming-tiny-Q8_0.gguf",
  "appId": "code",
  "durationMs": 4200,
  "delivery": "pasted",
  "error": null
}
```

- `version`: integer, must be `1`; other versions are skipped as unreadable.
- `savedAt`: ISO 8601 timestamp; must parse.
- `rawText` / `deliveredText`: required strings (the model output and the text
  after the output pipeline).
- `model`, `appId`, `delivery`, `error`: optional strings or null.
  `delivery` is `pasted`, `clipboard` or `failed`.
- `durationMs`: optional non-negative integer or null.
- Unknown properties are ignored so a later minor addition cannot make older
  readers drop every entry; a malformed, oversized or unparsable file is
  skipped and counted as unreadable by the listing.

The file name is the entry id: local time `yyyyMMdd-HHmmss-fff`, with `-1`,
`-2`, … suffixed when several dictations share the same millisecond. An entry
id is never used as a path: `transcribe history show <id>` and
`transcribe history delete <id> --yes` match the file stem exactly while
enumerating the directory. Deletion removes that one file permanently; the
CLI requires `--yes` because it cannot be undone.

## `--json` output contract

`transcribe history list --json` / `search ... --json` print an array;
`show <id> --json` prints one object. Each object has:

| Field | Type | Meaning |
|---|---|---|
| `id` | string or null | file stem |
| `savedAt` | string | ISO 8601 timestamp |
| `rawText` | string | model output |
| `deliveredText` | string | text after the pipeline |
| `model` | string or null | model used |
| `appId` | string or null | focused app id used for per-app rules |
| `durationMs` | number or null | capture duration |
| `delivery` | string or null | `pasted`, `clipboard` or `failed` |
| `error` | string or null | delivery or pipeline error |

## Managing entries

- **Desktop window** (tray menu **Historique…**, `TranscribeCppSharp.Dictation.Desktop`): list,
  live search, detail pane (raw/delivered text, model, app, duration,
  delivery, error), copy the delivered text, delete with a two-click
  confirmation, refresh. Its logic is in `HistoryViewModel` (tested); the
  Avalonia window itself has no headless UI test in this repository.
- **CLI**: `transcribe history list|search|show|delete`; deletion requires
  `--yes`.

## Search

Search is powered by [LexiSharp](https://github.com/manuc66/LexiSharp) (BM25)
over the raw and delivered text indexed together. Query tokens come from
LexiSharp's tokenizer (case and accents folded, split on non-letter/digit), and
each token is a required term, so every query word must appear in the entry.
Results are ranked by BM25; ties keep the newest entry first because entries
are indexed newest first. A blank query lists every entry newest first without
scoring; a non-blank query that tokenizes to nothing (punctuation only)
returns nothing. There is no stemming, no fuzzy matching, no persistent index
and no incremental update: the in-memory index is rebuilt for each query.
