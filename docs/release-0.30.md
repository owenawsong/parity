# Parity 0.30.1 · Public beta candidate

**Windows 11 x64** · [Setup and removal](../README.md#install) · [Hardware checklist](private-beta.md)

This is a release candidate. Check [Releases](https://github.com/owenawsong/parity/releases) for published builds.

## What to try first

- **Now Playing.** Skip several tracks or switch between players while a cover loads. Parity now reads and closes artwork off the UI thread, so cancelling an old cover can’t tie up the desktop while Windows finishes decoding it.
- **Quick controls.** Open the tray and press **Ctrl+,** to choose your shortcuts. The default layout leaves Personalised Volume in Sound. Your custom selection carries over, even if you hid every optional control.
- **Reconnect after sleep.** Open the case again and check the volume before using the slider. If Windows announces an output before its volume control is available, Parity retries for a few seconds. A drag started on the old output cannot change the new one.
- **Microphone and music.** Record a sample, stop, and replay it while listening to music. Parity checks whether another app still has the mic open before waiting for stereo playback to return. If a channel drops, note whether it happened after Stop or during replay.
- **Updates.** The desktop can respond to a repeated exit request. Setup waits for a clean shutdown before replacing files and rolls back a failed file update.

## Installing the candidate

Check the download against the accompanying checksum before running the unsigned installer.

```powershell
Get-FileHash .\Parity-0.30.1-Setup-x64.exe -Algorithm SHA256
```

**Desktop only** keeps the current Bluetooth setup. **Desktop and AirPods controls** requires administrator approval and can temporarily disconnect Bluetooth accessories. If your only keyboard or mouse uses Bluetooth, have a wired alternative ready. Existing WPods users should read the [migration instructions](../README.md#install) first.

## What still needs a hardware check

The packaged UI tests simulate different AirPods models. A correct image and control layout cannot verify a real microphone, radio or firmware combination. Before broader rollout, repeat the [hardware checklist](private-beta.md) on another PC with a different adapter. Include sleep and wake, stereo after mic use, an upgrade and a full uninstall followed by a reboot.
