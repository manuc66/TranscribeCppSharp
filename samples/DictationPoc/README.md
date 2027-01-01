# DictationPoc

Local live dictation POC: microphone → `transcribe.cpp` streaming session →
clipboard (plus an optional JSON result file).

It uses the shared `MicrophoneCapture`, `UtteranceRotation`, `DictationEngine`
and `ClipboardWriter` from `TranscribeCppSharp.Dictation`, so the capture and
utterance-bounding behaviour are the same ones the desktop app uses.

## Run

```bash
dotnet run --project samples/DictationPoc -- --model test-models/moonshine-streaming-tiny-Q8_0.gguf --seconds 10
```

Useful options:

- `--seconds N`: capture budget (default 10, max 60 in this POC). Ctrl+C stops earlier.
- `--utterance N`: close and restart the native utterance every N seconds of audio (default 15; `0` disables). Bounds the Moonshine streaming working set.
- `--commit auto|finalize|stable-prefix`: native commit policy (default `stable-prefix`).
- `--cpu`: force the CPU backend instead of `auto`.
- `--out result.json`: write the final text and capture metadata as JSON.
- `--no-clipboard`, `--quiet`: useful for scripted runs.

The microphone source follows the app's `TRANSCRIBE_MIC_FORMAT`,
`TRANSCRIBE_MIC_DEVICE` and `TRANSCRIBE_FFMPEG` overrides. On Linux,
`ClipboardWriter` uses `wl-copy` on Wayland (`WAYLAND_DISPLAY` set) or
`xclip`/`xsel` on X11; on Windows it uses the Win32 clipboard API.

## What is verified

- Build on Linux: 0 warnings / 0 errors.
- Real live dictation on Linux Wayland (PipeWire/Pulse), with `test-audio/jfk.wav`
  played to the default output and routed into the POC via
  `TRANSCRIBE_MIC_FORMAT=pulse TRANSCRIBE_MIC_DEVICE=@DEFAULT_MONITOR@`:
  - `moonshine-streaming-tiny-Q8_0.gguf`, CPU, 11.25 s, stable-prefix;
  - live committed/tentative updates during capture;
  - final text copied to the clipboard and confirmed with `wl-paste`;
  - `--out` JSON written with the text and metadata.

The transcript from that run was: *"fellow Americans. Ask not what your country
can do for you. Ask what you can do for your country."* — that is the upstream
tiny streaming model's output, not a claim about accuracy.

## What is not implemented or not verified

- **No global hotkey, push-to-talk or tray icon.** On Linux Wayland,
  `org.freedesktop.portal.GlobalShortcuts` exists here (v2), but calling
  `CreateSession` from a bare console process returns
  `org.freedesktop.portal.Error.NotAllowed: An app id is required`. The hotkey
  belongs to a packaged desktop app (`.desktop`/Flatpak app id), not this POC.
- **No MCP server.** The `--out` JSON is the handoff shape a later read-only or
  capture-triggering MCP server could consume; nothing serves MCP today.
- **No auto-paste into the active application.** Only clipboard copy.
- **Windows clipboard code compiles but was not runtime-tested on Windows.**
- **macOS is deliberately out of scope** for this POC: `ClipboardWriter` throws
  `PlatformNotSupportedException` there.
- No VAD end-of-utterance trigger: the current trigger is simply the capture
  duration (or Ctrl+C), with live `stable-prefix` commits while speaking.
