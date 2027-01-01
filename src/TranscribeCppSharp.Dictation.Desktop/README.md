# TranscribeCppSharp.Dictation.Desktop

Tray app + global shortcut POC for local live dictation on **Linux (Wayland and
X11)** and **Windows**. macOS is out of scope for now.

It wires `DictationEngine` from `TranscribeCppSharp.Dictation` (the same live
microphone → `StreamSession` pipeline verified in `DictationPoc`) to a tray
icon and a global shortcut. Finished text is typed into the focused
application when auto-paste is available, and copied to the clipboard
otherwise (or when pasting fails).

## Run

```bash
dotnet run --project src/TranscribeCppSharp.Dictation.Desktop -- --model test-models/moonshine-streaming-tiny-Q8_0.gguf --cpu
```

Options:

- `--model PATH`: GGUF model (default `test-models/moonshine-streaming-tiny-Q8_0.gguf`);
  `TRANSCRIBE_DICTATION_MODEL` overrides it when set.
- `--cpu`: force the CPU backend.
- `--utterance N`: close and restart the native utterance every N seconds of
  audio (0–60, default 15; `0` disables).
- `--mode toggle|hold`: `toggle` (default) starts on one press and stops on the
  next; `hold` (push-to-talk) dictates while the shortcut is held and stops on
  release. Hold needs a shortcut backend that reports key release (X11, or the
  Wayland portal's `Deactivated` signal); otherwise the app says so and falls
  back to toggle. The tray menu, tray click and floating indicator always toggle,
  in both modes.
- `--no-paste`: skip auto-paste and always copy to the clipboard.
- `--config PATH`: dictation output config file (default
  `$XDG_CONFIG_HOME/TranscribeCppSharp/dictation.json` or
  `~/.config/TranscribeCppSharp/dictation.json` on Linux,
  `%APPDATA%\TranscribeCppSharp\dictation.json` on Windows).
- `--no-history`: do not save finished dictations to the local history.

Microphone and ffmpeg overrides follow the app's `TRANSCRIBE_MIC_*` /
`TRANSCRIBE_FFMPEG` variables.

### Choosing the model and language

**Modèle et langue…** in the tray menu opens a small window listing the downloaded
streaming ASR models with the languages their catalog record declares, and a
language picker passed as `r.WithLanguage(...)` (`(auto)` leaves the hint unset).
The choice is saved in `dictation-model.json` next to `dictation.json`; it is
reused on the next run. `TRANSCRIBE_DICTATION_MODEL` and a `--model` pointing at
another file still take precedence, while `--model` equal to the built-in default
keeps the remembered choice. `--config` only selects the text-pipeline config.
The floating indicator position is saved in `dictation-indicator.json` on move,
hide and exit, and restored on the next show/start when still on a screen. The default `moonshine-streaming-tiny` declares only
`en`: for French pick `nemotron-labs-unified-asr-0.6b` (25 languages, streaming
verified) or `nemotron-3.5-asr-streaming-0.6b` (declared, not verified).


## Shortcut backends

- **Linux Wayland** (`WAYLAND_DISPLAY` set): `xdg-desktop-portal` GlobalShortcuts
  (`Ctrl+Alt+Space`). `Activated` raises press, `Deactivated` raises release.
  The KDE `KGlobalAccel` fallback used when the portal never answers
  `BindShortcuts` only reports presses, so hold mode cannot receive a release
  through that fallback.
- **Linux X11** (`DISPLAY` set, no `WAYLAND_DISPLAY`): `XGrabKey` through
  `libX11.so.6` on the root window, in the four CapsLock/NumLock modifier
  variants, with detectable auto-repeat enabled so a held key does not emit a
  release between repeats. An X11 error handler catches a refused grab (another
  app owns the chord) instead of letting Xlib terminate the process.
- **Windows**: toggle mode uses `RegisterHotKey` (no key-up, so
  `SupportsRelease = false`); hold mode uses a low-level keyboard hook
  (`WH_KEYBOARD_LL`) that reports key down/up and swallows the chord.
- **macOS**: not implemented; the factory throws `PlatformNotSupportedException`.

### Wayland app id (required by the portal)

`xdg-desktop-portal` GlobalShortcuts rejects `CreateSession` with
`org.freedesktop.portal.Error.NotAllowed: An app id is required` unless the
caller has an app id. The app calls
`org.freedesktop.host.portal.Registry.Register("io.github.manuc66.TranscribeCppSharp.Dictation")`
and ships `io.github.manuc66.TranscribeCppSharp.Dictation.desktop`.

For a local dev run, install that `.desktop` file in
`~/.local/share/applications/` with `Exec` pointing at your built executable
(for example `Exec=env DOTNET_ROOT=/home/manu/.dotnet /path/to/TranscribeCppSharp.Dictation.Desktop`),
then run the executable. `BindShortcuts` opens a desktop permission dialog the
first time; dictation via the tray/menu works even before approval.

## Output: auto-paste, then clipboard fallback

After dictation the text goes through `DictationOutput`:

1. **Auto-paste** when available:
   - Windows: Win32 `SendInput` Unicode events (not runtime-tested on Windows;
     an elevated or secure window may reject them).
   - Linux Wayland: `wtype -` with the text on stdin.
   - Linux X11: `xdotool type --clearmodifiers --file <file>`; the text goes
     through an owner-only (`0600`) temporary file, not argv.
   - On success the clipboard is left untouched and the status says
     `Pasted N chars.`
2. **Clipboard fallback** when `--no-paste` is set, no injector is available
   (`wtype`/`xdotool` missing from a trusted `PATH` location, or no Wayland/X11
   session), or the injection fails or throws. The clipboard always receives the
   exact text and the status says why (`Auto-paste failed (<reason>); copied N
   chars to clipboard.`).
3. If both paste and clipboard fail, the status reports both errors.

`wtype` and `xdotool` are resolved by `SafeToolResolver` (absolute, trusted
`PATH` entries only).

## Output pipeline (config)

Before delivery, the finished text goes through `TextPipeline`: optional
cleanup, then global replacements, then replacements for the focused app when
an app id is supplied. Everything is deterministic (no network, no scripts).

```json
{
  "version": 1,
  "cleanup": {
    "trim": true,
    "collapseWhitespace": true,
    "capitalizeFirstLetter": true,
    "ensureFinalPunctuation": false
  },
  "replacements": [
    { "from": "open ai", "to": "OpenAI", "matchCase": false },
    { "from": "\\b(\\w+)-\\1\\b", "to": "$1", "regex": true }
  ],
  "apps": [
    { "appId": "code", "replacements": [ { "from": "TODO", "to": "TODO:" } ] }
  ],
  "vocabulary": [ "OpenAI", "Manu" ]
}
```

Rules and limits, stated plainly:

- No config file, or `{}`: the pipeline is the identity (the text is delivered
  unchanged). Every cleanup flag defaults to `false`; `matchCase` defaults to
  `true`; `regex` defaults to `false`.
- `cleanup` order is trim → collapse whitespace (any whitespace run becomes one
  space, including tabs/newlines) → capitalize the first character when it is
  a letter → append `.` unless the last character is `. ! ? … ; : ,`.
- Comments and trailing commas are accepted. Unknown properties or versions
  other than 1 are rejected with a message naming the problem; an invalid or
  unreadable config is reported once at startup and the default (identity)
  config is used instead.
- A regex has a 1 s timeout; if a replacement times out or throws, the original
  text is delivered and the status reports the pipeline error.
- App rules are matched case-insensitively on `appId`. The focused application
  is read **after** dictation (before delivery): on Windows from the foreground
  window's process name (`GetForegroundWindow` + `ProcessName`), on X11 from
  `xdotool getactivewindow getwindowclassname`. **Wayland exposes no standard
  focused-application API**, and X11 without `xdotool` cannot read it either;
  when app rules are configured but no detector is available, a startup status
  says so and the rules are not applied (they are not silently reported as
  applied).
- `vocabulary` terms are trimmed; blank terms are rejected at load time. They
  are passed to the model only when `model.Supports(FeatureVocabulary)` is
  true; otherwise no terms are passed and a status says the model ignores the
  vocabulary. Support is model-dependent (upstream gates it with
  `TRANSCRIBE_FEATURE_VOCABULARY`); the real effect on transcription is not
  verified in this repository.

## Dictation history

Every non-empty dictation is saved after delivery to the local history
(`TranscribeCppSharp/dictation-history` in the user data directory; override
with `TRANSCRIBE_DICTATION_HISTORY_DIR`; disable with `--no-history`):

- raw text, delivered text, timestamp, model path, focused app id, capture
  duration in milliseconds, delivery result (`pasted`, `clipboard`, `failed`)
  and any delivery/pipeline error;
- one versioned JSON file per entry, owner-only (`0600`, directory `0700` on
  Unix), written atomically; **plaintext, not encrypted with the OS vault**
  (see [Dictation history](../../docs/dictation-history.md) for the format and
  the protection caveat);
- read back with `transcribe history [list|search|show]` (see
  [Command-line tool](../../docs/cli.md#dictation-history)); search uses
  LexiSharp BM25 with every query word required;
- a failed save is reported in the status (`history save failed: ...`) and
  never loses or blocks the delivered text.

The tray menu **Historique…** opens a window to manage the history:

- search box filtered live through the same LexiSharp search (case/accents
  folded, every query word required, BM25 order);
- list of saved dictations (date, delivery, app, preview), newest first;
- detail pane with raw text, delivered text, model, app, duration, delivery
  and error;
- **Copier** copies the delivered text to the clipboard (errors shown in the
  status line); **Supprimer** asks for a second click before permanently
  deleting the entry; **Rafraîchir** reloads from disk.

The window's logic lives in `HistoryViewModel` (tested); the Avalonia window
itself is a thin control layer and is not covered by headless UI tests in this
POC.

## What is verified

- Build on Linux: 0 warnings / 0 errors.
- Unit and property tests (`FsCheck`) in `tests/TranscribeCppSharp.Dictation.Tests`:
  trigger state machine (toggle/hold/reset over arbitrary event sequences),
  shortcut chord parsing and X11 keysym mapping, X11 modifier masks and event
  layout constants, hold-mode fallback, paste-backend selection, paste delivery
  and clipboard fallback, CLI option parsing, injector argument builders and
  missing-tool failures, text pipeline identity/cleanup idempotence/replacement
  and app-rule scoping, config parsing/validation and config path resolution,
  vocabulary support policy and focused-app planning/normalization, history
  store round-trips/ordering/atomic owner-only files, history path resolution,
  LexiSharp-backed search (AND terms, tokenization, BM25 order determinism,
  limits), the JSON contract, the `transcribe history` CLI commands and the
  history window view model (search, selection, copy, deletion, error status),
  and the dictation controller orchestration with fake shortcut/engine/output
  (toggle/hold, cancellation, busy-during-finalisation, errors, pipeline errors,
  focused-app rules, vocabulary support, history save, model/language update,
  dispose, startup warnings, arbitrary text/events/app ids).
- Portal sequence on KDE Wayland 1.21+ (from the earlier POC run): `Register`,
  `CreateSession` with both `handle_token` and `session_handle_token`,
  `BindShortcuts` returning response 0, and the tray reporting
  `Shortcut active: Ctrl+Alt+Space`.
- The underlying live dictation → text pipeline is verified in
  `samples/DictationPoc/README.md`.

## What is not verified

- **End-to-end auto-paste on a real desktop** (Wayland `wtype`, X11 `xdotool`,
  Windows `SendInput`): the decision/delivery logic is tested with fakes and the
  argument builders are tested, but this environment has no `wtype`, `xdotool`
  or X server, so no real paste was executed.
- **X11 shortcut runtime**: `XGrabKey`, key press/release and `MappingNotify`
  regrab compile and the pure mapping/layout helpers are tested, but the X11
  path was not executed against an X server here.
- **Windows runtime**: the `RegisterHotKey` toggle path and the new low-level
  hook hold path compile but were not runtime-tested on Windows.
- **Wayland hold mode**: `Deactivated` handling compiles and the portal
  subscribes to it, but pressing/holding the real shortcut needs a human on the
  desktop; the KDE `KGlobalAccel` fallback reports no release.
- **End-to-end shortcut activation** (`Pressed`/`Released` → dictation →
  paste/clipboard) on any platform: the controller is tested with fake
  engine/shortcut/output, not with the real native model and desktop shortcut
  together.
- **Real vocabulary effect on transcription**: the policy (pass only when
  supported, warn otherwise) is tested and the engine passes the terms through
  `RunParamsBuilder.WithVocabulary` on stream `Begin`, but no real model run
  with a configured vocabulary was executed here.
- **Focused-app detection on a real desktop**: the planner and normalization
  are tested with fakes; `GetForegroundWindow`/`ProcessName` and
  `xdotool getactivewindow getwindowclassname` were not executed here (no
  Windows session and no X server), and Wayland has no backend by design.
- **History window rendering/input**: the view model is tested, but the
  Avalonia window (layout, two-click delete confirmation, clipboard button)
  was not launched on a desktop or covered by headless UI tests here.
- No installer or autostart entry, no updater, no code signing.
