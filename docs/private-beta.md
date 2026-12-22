# Parity 0.33 beta checklist

Use the [private 0.33.2 candidate](release-0.33.md) on Windows 11 x64. Record the installer SHA-256 with the results so a retest uses the same build. The desktop app installs for the current user. The optional AirPods controls install Parity’s Bluetooth service and reuse USB/IP if already installed and verified. A local Owner Preview using WPods cannot verify the packaged Bluetooth service.

Setup is unsigned. The bundled USB/IP driver signature was verified. Physical tests are pending. Record actual results separately from the simulated checks below.

## Test setups

| AirPods | Adapter | What to learn |
| --- | --- | --- |
| Pro 3 | Main development adapter | Confirm the package behaves like the current local installation. |
| Pro 2, either case | A different Bluetooth adapter | Check discovery, battery sources, listening modes, and the microphone route on another hardware combination. |
| Pro 1 or a standard pair | A second adapter if available | Check the controls the model exposes, including Off on Pro 1 and basic playback on a standard pair. |

Record the AirPods firmware, Bluetooth adapter name and USB hardware ID, Windows build, Parity version, and Bluetooth service version. Mark each check **Pass**, **Fail**, or **Skipped**.

## Setup and removal

1. Install desktop-only on a fresh Windows 11 x64 PC. Check that the native Bluetooth adapter and existing devices keep working. Open Parity, pair through the in-app guide, then confirm the detected pair opens with a shortcut to Windows Sound settings.
2. Select full controls, change the USB adapter and return to Setup. Confirm it returns to desktop-only and requests a fresh choice. Use **Check again** if shown. Run Setup with full AirPods controls selected and decline administrator approval. Check that the desktop app still opens and the adapter is untouched.
3. Run Setup again with approval. If a restart is required, check that Setup explains what remains and offers Close. Restart before pairing. Check the tray, Overview, and connection diagnostics. Pair a new set of AirPods, leave playback on speakers, then use the AirPods output action in Overview. Verify that a paired Bluetooth keyboard or mouse reconnects too.
4. On a PC with WPods installed, confirm Setup offers desktop-only. Test migration by removing WPods through Windows first and adding Parity controls afterward.
5. Upgrade from 0.19.7 and separately from 0.33.1. Confirm the saved update channel survives the latter upgrade. Verify the Start shortcut, tray preferences, and device selection. With the app idle, repeat the desktop update while Parity is open. Check that only one tray icon appears and the app opens from Start. Confirm the desktop and service versions separately.
6. Test a second Windows account with the desktop app only while the first account uses Parity Bluetooth. At the shared-controls prompt check **Cancel** keeps both, then **No** removes only the second account’s app. Confirm the first account still has its controls.
7. From the remaining account, uninstall from Installed apps and explicitly choose **Yes** at the shared-controls prompt. Verify that Parity restores the native Bluetooth adapter before removing the service, and that native Bluetooth playback still works after reboot. Check both choices for keeping and removing a Parity-installed USB/IP driver.

## Music after a call

Use both earbuds. Start with music playing quietly in Stereo. Verify both sides first and keep the volume untouched. Repeat the sequence below on the bundled Bluetooth service, then with spatial playback enabled. Run ten cycles per setup. Write down the side, the moment it changed, the length of any gap and whether it recovered on its own.

1. Record for 5–8 seconds in Parity. Press Stop. Wait five seconds before playing the sample. Mark the recording, stop and replay separately.
2. Repeat with browser dictation and a call app. Include a fast reopen and two apps sharing the mic. After one run, pause music deliberately. It must stay paused.
3. Check **Troubleshooting → After mic use** within ten minutes. Preview the connection report. Check that it omits names, Bluetooth addresses and app titles. A successful restart or packet count cannot establish that you heard sound on both sides.
4. Choose a separate input under **Microphone → Windows calls and playback**. Check the Windows communications input, music volume and playback device. Switch it back in Parity. Repeat, but change it elsewhere first. Parity must respect that newer selection.

**Stop wider testing** if Bluetooth fails to return, a channel stays silent, volume jumps unexpectedly, or a call moves without permission. Record the trigger and follow the [recovery guide](bluetooth-compatibility.md#recovery).

## AirPods checks

| Check | Expected behavior |
| --- | --- |
| Open from the tray | Start Parity at sign-in with its window hidden. Open the Start menu shortcut twice. Both launches must bring up the same visible window. Repeat after minimizing or closing to the tray, and after a launcher suppresses the first window. Background battery updates must leave a hidden window hidden. |
| Nearby discovery and reconnect | Open the case, connect from the prompt, disconnect, then reconnect after sleeping the PC. Try at least one reconnect with the AirPods already paired. |
| Bring audio to this PC | Try the tray action with a paired set, then with a second remembered set and no clear selection. Test a stale tray menu, manual disconnect, a new output choice during connection and an active microphone check. Confirm the selected pair, Windows media output and paused state. No repeated takeover attempts. |
| Versions and updates | Open **Settings → Updates** and check both channels. An older public build should show that you’re ahead. Go offline, confirm **Browse releases** appears after a failed check, then reconnect and retry. Verify no automatic download, downgrade or service restart. |
| Battery and charging | Verify each earbud and the case with the lid open. Close it with both buds out. Report whether there is a fresh broadcast or an aged last reading. Try one earbud in the case and verify the charging indicator. |
| Both earbuds alert | Start with one earbud below 80%. Set **Both earbuds** to 80%. Check that a single earbud reaching the target is insufficient, then verify one notification when both report 80% or more. |
| Pausing manually | Remove a bud and pause playback manually before reinserting it. Confirm the track stays paused. Then play it and check the next normal removal and return with automatic resume enabled. Reinsert quickly while the player is changing state. Expect one resume on the same paused track. Repeat with a track change or reconnect and expect no automatic resume. |
| Minimize during a mic test | Minimize while recording, restore and check that recording can start again. Repeat while replaying a completed take. The replay should stop and the sample should remain available on that page. |
| Listening modes | Cycle the available modes quickly, then leave one selected for a few seconds. Confirm the setting in the earbuds and the UI. Check that the available modes match the model. |
| Music and calls | Play music, start a call using the selected input, end the call, and check stereo playback afterward. If there is an issue, report the player's output, the call app's input, and how the route recovered. |
| Microphone replay | With music playing, record for 5–8 seconds. Stop and wait 5 seconds before replay. Repeat three times, including once with a browser mic open. Check both ears during capture, after stopping, and during replay. Record which phase loses a channel and whether it recovers. |
| Volume after wake | At a comfortable volume, reconnect after sleep. Before touching volume, compare the tray with the Windows mixer. Check that changing outputs mid-drag leaves the new output untouched. |
| Automatic playback | With ear detection enabled, remove and replace one bud within the configured resume window. Check that a track you paused manually stays paused. |
| Player changes | With Now Playing visible, skip tracks rapidly and switch between two players. Check the new cover and tray. Quit while the artwork is loading and verify the process exits. |
| 7.1 speaker tour | Start the tour from a cold launch, then again while a player is open. Check that the highlighted dot advances with the spoken or audible position and clears on Stop. Record any delay between pressing Play and the first highlight. |
| Device settings | Try an ear detection setting, stem action, or microphone side setting that the model exposes. Check the choice again after reconnecting. |

Share results in a [compatibility report](https://github.com/owenawsong/parity/issues/new?template=adapter_report.yml). When a failure needs logs, attach a short excerpt with device addresses and personal names removed. Setup writes its app-install log under `%LOCALAPPDATA%\Pairside\setup.log`.

## Development verification

The package smoke tests stage both payloads, verify the desktop files and bundled driver, exercise desktop file removal, and test the extracted UI with simulated devices. The administrator-approved Bluetooth changes, real pairing, sleep/wake, and radio restoration need the physical Windows tests above. [Development verification](development.md)
