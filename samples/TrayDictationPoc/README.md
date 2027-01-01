# TrayDictationPoc

Tray app + global shortcut POC for local live dictation on **Linux (Wayland and
X11)** and **Windows**. macOS is out of scope for now.

It wires `DictationEngine` (the same live microphone → `StreamSession` pipeline
verified in `DictationPoc`) to a tray icon and a global shortcut. Finished text
is typed into the focused application when auto-paste is available, and copied
to the clipboard otherwise (or when pasting fails).

## Run

```bash
dotnet run --project samples/TrayDictationPoc -- --model test-models/moonshine-streaming-tiny-Q8_0.gguf --cpu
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

Microphone and ffmpeg overrides follow the app's `TRANSCRIBE_MIC_*` /
`TRANSCRIBE_FFMPEG` variables.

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
(for example `Exec=env DOTNET_ROOT=/home/manu/.dotnet /path/to/TrayDictationPoc`),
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

## What is verified

- Build on Linux: 0 warnings / 0 errors.
- Unit and property tests (`FsCheck`) in `tests/TranscribeCppSharp.Dictation.Tests`:
  trigger state machine (toggle/hold/reset over arbitrary event sequences),
  shortcut chord parsing and X11 keysym mapping, X11 modifier masks and event
  layout constants, hold-mode fallback, paste-backend selection, paste delivery
  and clipboard fallback, CLI option parsing, injector argument builders and
  missing-tool failures.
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
  paste/clipboard) on any platform.
- No installer or autostart entry, no updater, no code signing.
