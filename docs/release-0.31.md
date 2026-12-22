# Parity 0.31.0 · Beta candidate

**Windows 11 x64** · [Setup and removal](../README.md#install) · [Hardware checklist](private-beta.md) · [Published builds](https://github.com/owenawsong/parity/releases)

## What changed

- **Know when both earbuds are ready.** In Battery history, set **Both earbuds** to 80%, 90%, or 100%. Parity sends one alert when fresh readings from both earbuds reach the target. You can still set a separate alert for an individual battery.
- **Check where music is going.** The connection check can flag a muted output, zero volume, or playback going to another device. When the AirPods output is available, you can switch to it there.
- **Return to music after a mic test.** Parity gives the stereo stream time to recover after recording stops. Minimizing stops a replay and keeps the completed sample available on the microphone page. It discards an unfinished recording.
- **Try the speaker tour.** Sound check now lets you cancel while the tour starts. If the audio engine stalls, the start attempt times out instead of leaving the controls stuck.
- **Update an existing installation.** Setup and the ZIP updater retire obsolete app files when they still match the previous version. Files you changed are preserved.

## Testing this build

Compare the installer hash with the accompanying checksum before running the unsigned candidate.

```powershell
Get-FileHash .\Parity-0.31.0-Setup-x64.exe -Algorithm SHA256
```

Choose **Desktop only** to keep your current Bluetooth setup. Adding AirPods controls requires administrator approval and may briefly disconnect Bluetooth accessories. If you use WPods, read the [migration instructions](../README.md#install) first.

The staged upgrade from 0.30.1 matched a clean installation. Physical testing still matters, particularly when a call ends while music is playing. If one ear goes quiet, note whether it happened during recording, just after Stop, or during replay. Include your AirPods model and Bluetooth adapter with the report.
