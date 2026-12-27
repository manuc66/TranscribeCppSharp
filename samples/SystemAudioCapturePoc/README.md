# SystemAudioCapturePoc

Proof of concept for capturing the system's playback audio as 16 kHz mono float
PCM through one interface, without adding a capture library on Linux.

This is a POC, not a shipped feature. It is not wired into
`TranscribeCppSharp.UI` yet, and it does not record a second microphone track.

## Run

```bash
dotnet run --project samples/SystemAudioCapturePoc -- --seconds 5 --out /tmp/system-audio.wav
```

Make sure something is playing through the default output while it captures.

## Backends

| OS | Backend | Status |
|---|---|---|
| Linux | ffmpeg `-f pulse -i @DEFAULT_MONITOR@` | Verified on PipeWire 1.6.12 with Pulse compatibility (2026-12-27) |
| Windows | `NAudio.Wasapi` 3.4.0 `WasapiRecorderBuilder().WithLoopbackCapture()` | Compiles; not runtime-tested on Windows |
| macOS | none | Not implemented; factory throws `PlatformNotSupportedException` |

The Linux backend uses the same ffmpeg child-process pattern as the desktop
app's microphone capture: ffmpeg writes raw f32le to stdout and a pump feeds a
bounded pending buffer. `TRANSCRIBE_SYSTEM_AUDIO_FORMAT` and
`TRANSCRIBE_SYSTEM_AUDIO_DEVICE` override the ffmpeg input, and
`TRANSCRIBE_FFMPEG` names an absolute trusted ffmpeg path.

The Windows backend converts the WASAPI mix format to mono and resamples it to
16 kHz with NAudio's sample pipeline. It accepts mono and stereo devices only in
this POC.

## What is verified

- `dotnet build samples/SystemAudioCapturePoc` on Linux.
- A real capture run on Linux (PipeWire/Pulse, playing a 440 Hz tone with `pw-play`) produced a 16 kHz mono WAV from the monitor source with peak 0.1250 and RMS 0.0664.
- The build of the Windows code path on Linux (the package targets `net9.0`,
  compatible with `net10.0`).

## What is not verified

- Windows runtime capture, including device changes and event timing.
- macOS capture: no Core Audio tap / ScreenCaptureKit helper exists yet.
- Dual-track (microphone + system) recording, synchronisation, long recordings,
  and integration into the desktop app.
- Audio quality of the WASAPI mono/resample pipeline.

## Honest caveats

- `NAudio.Wasapi` is Windows-only at runtime; the sample references it
  unconditionally so one `net10.0` project builds everywhere. The Linux code
  path never calls it.
- Bundling ffmpeg in a future release changes licensing and packaging work; this
  POC keeps the existing external ffmpeg dependency.
