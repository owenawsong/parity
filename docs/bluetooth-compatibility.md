# Bluetooth compatibility

For ordinary Windows pairing and playback, keep **Desktop app only**. This leaves the computer’s existing Bluetooth setup alone. If you depend on a Bluetooth mouse or keyboard, have a wired or built-in alternative available before trying the full installation.

**Desktop app and AirPods controls** enables Parity’s Bluetooth service for battery readings, listening modes and other device settings. The service needs an eligible USB Bluetooth radio, which can be internal to the PC. Setup includes a signed USB/IP driver. Installing controls requires administrator approval and can temporarily disconnect other devices.

## What Setup found

| Result | Next step |
| --- | --- |
| One USB model | Check its code below. Detection alone cannot predict whether pairing or microphone recovery will work. |
| Several radios | Parity prefers a radio paired with your AirPods. Check the adapter it used in Troubleshooting after installation. |
| No active radio | Turn on Bluetooth or connect the adapter. Select **Check again**. |
| Non-USB radio | Windows can still pair and play audio. Full controls need an eligible USB radio. |
| Unidentified radio or unavailable service details | Keep the desktop option. Retry when Windows can identify the device and service. |
| WPods installed | Only one service can manage the radio. If you want to migrate, uninstall WPods normally and confirm Windows Bluetooth works before adding Parity controls. |

## Adapters to test separately

These reports concern related Windows projects. They guide the warnings in Parity Setup. They do not establish failure rates in Parity. If you see a warning, we recommend the desktop option.

| USB model | Reported behavior |
| --- | --- |
| 0BDA:0852 | [Realtek adapter takeover and restoration failed](https://github.com/FPNDev/wpods/issues/62) |
| 0489:E0CD rev 0100 | [MediaTek adapter stopped responding during identification](https://github.com/FPNDev/wpods/issues/66) |
| 2357:0604 rev 0200 | [TP-Link UB500 V3 stopped working after installation](https://github.com/FPNDev/wpods/issues/69) |
| 13D3:3563 | [Virtual radio unavailable on a MediaTek adapter](https://github.com/Gumko/airpods-native-win/issues/1) |

## Recovery

1. If Setup requested a restart, restart Windows before pairing or testing. If you're already connected and only music is affected, stop any mic test or call first. Choose the intended stereo output in Windows Sound settings.
2. In Parity, open **Settings → Advanced → Troubleshooting**. Check the service, USB model, playback device and call input. Preview **Connection report** before sharing it. The copied report omits personal device names and Bluetooth addresses.
3. If Bluetooth is still unavailable after installing Parity controls, use **Settings → Apps → Installed apps → Parity → Uninstall** in Windows. Approve restoration of the native Bluetooth adapter. Keep any shared USB/IP driver another app needs. Restart if prompted and verify Windows pairing and playback.
4. If the adapter fails to return, stop installation attempts. Keep the exact error and a short, redacted excerpt from `%LOCALAPPDATA%\Pairside\setup.log` for a [compatibility report](https://github.com/owenawsong/parity/issues/new?template=adapter_report.yml). Omit serials, full device paths, names and addresses.
