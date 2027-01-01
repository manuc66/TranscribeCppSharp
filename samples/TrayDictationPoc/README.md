# TrayDictationPoc

Tray app + global shortcut POC for local live dictation on **Linux Wayland** and
**Windows**. macOS is out of scope for now.

It wires `DictationEngine` (the same live microphone → `StreamSession` pipeline
verified in `DictationPoc`) to a tray icon and a toggle shortcut. Finished text
is copied to the clipboard.

## Run

```bash
dotnet run --project samples/TrayDictationPoc -- --model test-models/moonshine-streaming-tiny-Q8_0.gguf --cpu
```

- Tray icon menu: status line, **Dictate (toggle)**, **Configure shortcut**, **Hide/Show indicator**, **Quit**.
  Clicking the tray icon also toggles dictation. On xdg-desktop-portal-kde 1.21 the portal's `ConfigureShortcuts` call
  fails, so **Configure shortcut** falls back to opening the desktop's shortcut settings
  (`systemsettings kcm_keys` / `kcmshell6 kcm_keys`) and reports the status in the menu.
- A small topmost floating window shows the app icon, a state label and a VU meter.
  Drag the pill with the left mouse button to move it; click the icon to toggle dictation; click
  **×** to hide it to the tray (re-show it from **Show indicator** in the tray menu). States, each with an emoji and a
  colour: **🎙️ PRÊT** (gray, idle), **⏳ CHARGEMENT…** (orange, model loading),
  **🎤 PARLEZ** (green + VU, microphone is live — start speaking), **⚙️ FINALISATION…** (blue),
  **✅ COPIÉ** (cyan, clipboard write succeeded; stays 4 s), **🔇 AUCUN TEXTE** (goldenrod),
  **❌ ERREUR** (red).
- When the portal registers the KGlobalAccel component but never answers `BindShortcuts`, the app
  assigns `Ctrl+Alt+Space` through KGlobalAccel directly (only if the action has no key yet), so
  the shortcut works without manual assignment on that portal.
- Shortcut: **Ctrl+Alt+Space** toggles dictation from any focused app.
- `--model`, `--cpu`, `--utterance N` and `TRANSCRIBE_DICTATION_MODEL` are
  supported; microphone and ffmpeg overrides follow the app's
  `TRANSCRIBE_MIC_*` / `TRANSCRIBE_FFMPEG` variables.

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

## What is verified

- Build on Linux: 0 warnings / 0 errors.
- Portal sequence on KDE Wayland 1.21+: `Register`, `CreateSession` with both
  `handle_token` and `session_handle_token` (omitting the latter crashes
  `xdg-desktop-portal` with `session->token != NULL`), `BindShortcuts` returning
  response 0, and the tray reporting `Shortcut active: Ctrl+Alt+Space`.
- The underlying live dictation → clipboard pipeline is verified in
  `DictationPoc/README.md`.

## What is not verified

- **End-to-end shortcut activation** (`Activated` → dictation → clipboard):
  the portal binding is active, but pressing Ctrl+Alt+Space and checking the
  resulting clipboard text needs a human on the Wayland desktop.
- **Windows runtime** (`RegisterHotKey`, hidden message window, Win32 clipboard):
  compiles but was not executed on Windows.
- **Linux X11** (`XGrabKey`) is not implemented; the factory throws a clear
  `PlatformNotSupportedException` when `WAYLAND_DISPLAY` is absent on Linux.
- **Push-to-talk** is not implemented: toggle mode is used on both platforms
  because Windows `RegisterHotKey` has no key-up event.
- No auto-paste into the active application, no MCP server, no installer or
  autostart entry, no updater, no code signing.
