# Help test Parity

Parity is an open-source Windows 11 x64 app for AirPods. We're looking for feedback on the interactive browser preview and volunteers who can help check the Windows experience on different hardware.

## Try the browser preview in about two minutes

1. Open the [interactive preview](https://owenawsong.github.io/parity/?demo=home#experience).
2. Imagine you want to take your AirPods out of the charging case as soon as **both earbuds** have charged to at least **80%**. Starting in Overview, try to set that alert yourself.
3. Tell us where you looked first, whether you found the setting, and what you would expect if only one earbud had reached 80%.
4. If you get stuck, try opening a left or right battery reading in Overview, then look for **Charge alerts → Both earbuds**. You can still send us feedback on the original attempt.

[Share browser feedback](https://github.com/owenawsong/parity/issues/new?template=demo_feedback.yml)

The preview uses sample data. It does not connect to your AirPods, play audio, or send actual charge notifications. A successful demo task tells us about the interface. Hardware behavior needs a separate physical Windows test.

## Volunteer to test Windows

Owners of AirPods Pro 3, AirPods Pro 2 (either case), AirPods Pro 1 or standard AirPods are especially welcome. Different Bluetooth adapter families and Windows configurations help expand our coverage. You can volunteer with whatever setup you have, even if you are unsure whether the adapter supports full controls.

[Volunteer or share a hardware result](https://github.com/owenawsong/parity/issues/new?template=adapter_report.yml)

To volunteer, select the volunteering option and enter your AirPods model, Windows build and Bluetooth adapter if you know them. You do not need an installer or a test result to register your interest. Check [Releases](https://github.com/owenawsong/parity/releases) for published builds. The 0.33 interface is available in the browser preview. Windows candidate testing depends on having a matching, reviewed build. Availability of a new Windows build is not guaranteed by submitting an issue.

### Before testing a Windows build

- Use Windows 11 x64. Check the version in the installer or release notes, and verify the installer against its supplied SHA-256 digest. An unsigned installer requires a trusted source. Keep Windows security settings intact if you cannot establish trust.
- Keep a wired or built-in keyboard and mouse available. Start with **Desktop app only** to check native Windows pairing and playback. Full AirPods controls require an eligible USB Bluetooth radio and administrator approval, and can temporarily disconnect Bluetooth devices. Choose desktop-only for an unidentified or flagged adapter. See [Bluetooth compatibility and recovery](bluetooth-compatibility.md).
- If WPods manages your radio, review the migration instructions before switching. Shared Bluetooth controls can affect other Windows accounts. Use a suitable test PC and verify your choices before removing shared controls. See [Removal guidance](help.md#remove-parity).

### Choose the checks you can do

Only report checks you actually performed with your particular app, service and hardware versions. A single useful observation is welcome.

| Check | What to record |
| --- | --- |
| Pair and reconnect | Desktop-only or full controls, pairing and stereo playback, whether sleep/wake and manual reconnect work, and whether another Bluetooth peripheral reconnects. |
| Model controls and battery | Which listening modes work, whether battery data and charging indicators update, and whether supported settings persist. On a build with charge alerts, check that one earbud at 80% is insufficient and both reporting at least 80% trigger the alert once. |
| Music after microphone use | At a comfortable volume, play music in both ears. Record for 5–8 seconds, press Stop, wait five seconds, then replay. Check left and right separately during recording, after Stop, on replay and five seconds later. If safe, repeat across a few cycles and with a browser or call app. Record actual cycle counts and the audio route (Stereo, Fixed, or Head Tracked if supported). |
| Call microphone and playback | Check the selected Windows communications input, media output and volume. If supported, try a separate call mic and restore the previous choice. Check that manually paused music stays paused. |
| Install and recovery | Note installer warnings, restart requirements, existing Bluetooth service, and any native radio restoration result. Only test upgrades or shared removal on a machine where you are authorized to change those components. |

If Bluetooth fails to return, either ear stays silent, volume jumps, or a call redirects unexpectedly, stop testing. End mic use, select your intended stereo output and follow the [recovery guide](bluetooth-compatibility.md#recovery). If available, preview **Troubleshooting → Connection details → After mic use** while the pair is connected and within ten minutes of the fault. Record what you actually heard in both ears, alongside any diagnostic.

### Share observations

Use the [hardware compatibility form](https://github.com/owenawsong/parity/issues/new?template=adapter_report.yml). Mark checks **Pass**, **Fail** or **Skipped** (with a reason). Include the AirPods model/firmware, Windows build, adapter model and USB VID:PID/revision, app and actual running service versions, installation mode, and installer hash if available. A desktop-only or WPods result can help establish a baseline while compatibility of the packaged Parity service is still being assessed.

To report one reproducible Windows problem, use the [Windows desktop bug form](https://github.com/owenawsong/parity/issues/new?template=bug_report.yml). If it also affects a hardware report, link the issue so the reports can be followed together.

GitHub issues, comments and attachments are public. Please omit email addresses, real names, account details, device addresses, serial numbers, full device paths, app titles that reveal private activity, recordings and full logs. Review connection reports before posting. A short redacted error excerpt can be helpful. A full private diagnostic is never required to volunteer.
