# Parity 0.33 · Calls and connections

**Preview for Windows 11 x64** · [Setup](../README.md#install) · [Bluetooth compatibility](bluetooth-compatibility.md) · [Test checklist](private-beta.md)

Check [Releases](https://github.com/owenawsong/parity/releases) for the published version. The browser preview has sample data. Changes below need the desktop version indicated, and Bluetooth restart diagnostics need its matching service.

### Private candidate · 0.33.2

- **Settings → Updates** opens the manual checker directly. If your build is ahead of the selected channel, keep it. If the check fails, retry or use **Browse releases**.
- Setup rechecks Bluetooth before installation. If the adapter changes after you select controls, Setup returns to desktop-only and asks you to review the choice.
- The 0.33.2 Bluetooth service no longer counts a late restart reply during a new recording as evidence that stereo returned after the previous one. It also discards queued microphone stop commands after a Bluetooth connection ID is reused or the controller resets.
- When you put an earbud back in, Parity waits briefly for a changing player to confirm the pause. A manual action, track change or reconnect cancels that pending resume.

These changes still need physical adapter and listening tests.

### Take a call while keeping music on your AirPods

Open **Microphone → Windows calls and playback → Use another mic for calls**. Select the laptop mic or a USB input. This changes the Windows communications input. Music output and the regular recording default stay where they were. If a calling app picks its own input, select that mic inside the app too.

**Switch back** restores the previous call mic while it is still available and Parity’s selection is still current. A change made elsewhere takes precedence.

### Bring playback back to the PC

Right-click the tray icon and choose **Use [your AirPods] on this PC**. You can also bind **Bring audio to this PC** in Hotkeys. Parity tries to connect to a remembered pair and select its Windows stereo output. Start playback when you're ready. The shortcut leaves paused music paused.

If there is no clear pair, select one in Overview. Wait until a call or mic test ends before switching. This action cannot inspect an iPhone call or send sound back to a phone. A Bluetooth connection can interrupt another device.

### Check a missing channel

If one ear goes quiet after a recording, open **Settings → Advanced settings → Troubleshooting → Connection details** within ten minutes. Keep the same pair connected. **After mic use** distinguishes a restart that was accepted from a stream Windows actually resumed. The check needs the bundled 0.33 Bluetooth service. Older services can still report basic connection status.

The service now checks each restart reply against the expected command. It rejects stale replies and ends attempts when the stream changes. We still need listening tests for each adapter. If one side is silent, include the side and whether you pressed Stop or Play when sharing the [connection report](https://github.com/owenawsong/parity/issues/new?template=bug_report.yml). Preview it before copying. **Open GitHub** opens a blank form. You decide what to paste and submit.

**Settings → About & legal** shows the app version and the service version when the service reports one. If there is no reply, **Service for this build** names the service Parity expects. **Copy version** includes these details.

### Choose when to update

In 0.33.0 and 0.33.1 use **Settings → About & legal → Check for updates**. Earlier versions can use [Releases](https://github.com/owenawsong/parity/releases) directly. Parity contacts the public GitHub release list when you ask. Choose **Stable only** or **Include previews**. For releases from 0.33.1 onward, the app looks for the matching installer, checksum and source archive with SHA-256 metadata. It opens the release page so you can read the notes before downloading. [Verify the file](help.md#check-the-installer) after download.

### Shared PCs and adapter checks in 0.33.1

Removing the desktop app and removing the shared Bluetooth service are separate choices. **No** at the shared-controls prompt keeps the service for other accounts. **Cancel** leaves both installed. [All removal options](help.md#remove-parity)

If Windows omits the hardware revision on USB devices `2357:0604` or `0489:E0CD`, Setup now asks you to verify it in Device Manager. Use **Desktop app only** while the revision is unknown.

### Before installing

Setup shows the active USB radio on first installation when it can identify one. For a reported adapter problem, leave **Desktop app only** selected. Upgrading just the desktop app keeps an existing service at its current version. Choose **Desktop app and AirPods controls** on a compatible test machine to test changes to the service.

The 0.33.2 Setup file is unsigned. The bundled USB/IP driver signature was verified separately. A checksum verifies that the file matches the supplied digest. It does not identify the publisher. Use a trusted copy and keep the checksum with your test results.
