<h1>
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/media/parity-banner.webp">
    <img src="docs/media/parity-banner-motion.webp" alt="Parity, AirPods for Windows">
  </picture>
</h1>

**AirPods controls in the Windows tray.** Check each battery, switch listening modes and control your music in one place. Open Sound to tune compatible AirPods, or pick a laptop mic for calls while your music stays on your earbuds.

**[Try the interactive preview](https://owenawsong.github.io/parity/)** · [Find your pair](https://owenawsong.github.io/parity/#models) · [Volunteer for the Windows beta](docs/beta.md) · [Get help](docs/help.md)

Free and open source for **Windows 11 x64**. The interactive preview runs the 0.33 interface with sample data, without playing audio or accessing your devices. The [published Windows builds](https://github.com/owenawsong/parity/releases) are versioned separately. Check the tag before downloading.

**Try it in a minute.** One earbud is at 78% and the other is at 64%. Can you set an alert for when both reach 80%? [Open Overview](https://owenawsong.github.io/parity/?demo=home#experience) · [Tell us how it went](https://github.com/owenawsong/parity/issues/new?template=demo_feedback.yml)

**Already own a pair?** [Look up the A-number](https://owenawsong.github.io/parity/#models) printed on an earbud, drag to rotate the case, then try the controls for that model. Compare [AirPods Pro 1](https://owenawsong.github.io/parity/?model=pro1#models), [AirPods 4 with ANC](https://owenawsong.github.io/parity/?model=airpods4-anc#models) or [AirPods Max in green](https://owenawsong.github.io/parity/?model=max1&finish=green#models). The preview simulates each layout. Check [hardware compatibility](docs/bluetooth-compatibility.md) before installing.

> **Before installing** · Setup is unsigned. Full controls need a compatible USB Bluetooth radio, administrator approval and the bundled service and [USB/IP driver](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1). Bluetooth devices may briefly disconnect. [Check your adapter](https://owenawsong.github.io/parity/#models) or [read the setup guide](docs/bluetooth-compatibility.md).

<p align="center">
  <a href="https://owenawsong.github.io/parity/?demo=home#experience"><img src="docs/media/overview-033.png" alt="Overview with three battery readings, Adaptive selected and Cry for Me playing in Spotify" width="55%"></a>
  &nbsp;
  <a href="https://owenawsong.github.io/parity/?demo=tray#experience"><img src="docs/media/tray-033.png" alt="Quick controls showing the earbuds, case, listening modes, spatial audio and volume" width="36%"></a>
</p>

<p align="center"><a href="https://owenawsong.github.io/parity/?demo=tray#experience">Try Quick controls</a> · <a href="https://owenawsong.github.io/parity/?demo=audioMotion#experience">Adjust the EQ</a> · <a href="https://owenawsong.github.io/parity/?demo=micSetup#experience">Choose a call mic</a></p>

## From the case to the tray

Open a recognized case near your PC and choose **Connect**. For a paired set you use every day, enable **Connect when nearby** to skip that step.

**Quick controls** lets you check batteries, change listening modes, skip a song or recenter Head Tracked audio from the Windows tray. When this pair is the Windows output, you can also adjust volume and mute. Press **Ctrl+,** in the tray to choose which controls appear or assign a keyboard shortcut to open it.

Control playback from Overview, including seeking when the player supports it, or switch between the listening modes your AirPods expose. Pick Adaptive on a supported pair to adjust its balance between transparency and cancellation.

| In Overview | What you can do |
| --- | --- |
| **Battery** | Open a reading for charge history and estimated time remaining. Set a one-time alert for one battery or for when **both earbuds** reach 80%, 90% or 100%. |
| **Case status** | See a fresh reading while the case is reporting. When it goes quiet, Parity keeps the last reading with its age. |
| **Now Playing** | See the track, artwork, and player, then play, pause, skip, or seek when the Windows media session supports it. |
| **Connection history** | Check time connected today and see how much you used this pair over the past week. |

## Sound that fits how you listen

**On-device EQ.** The Recommended setting lets the earbuds manage their own tuning. Switch to Custom on compatible firmware to adjust bass, midrange, and treble. Parity sends the changes to your AirPods so you can hear them while you adjust.

**Spatial Audio on Windows.** Open **Sound → Spatial Audio → Speaker setup** to set the distance between the virtual speakers and choose how much room you hear around them. Try **Subtle** for a close vocal or **Spacious** for stronger side and rear reflections. Choose **Match Stereo** to compare the effect at a similar loudness.

| Mode | What it does |
| --- | --- |
| **Stereo** | Uses the normal left and right output. |
| **Fixed** | The speakers and room stay in the same position relative to your ears. |
| **Head Tracked** | The speakers and reflections stay anchored as you turn. Use **Recenter** to set forward again. |

Parity renders spatial audio on the PC. Live Windows playback needs a compatible audio route. **Audio routing** shows which applications are going through Parity, and **Sound Check** can play a directional sample or a local audio file before you change the Windows route. [Windows audio validation](docs/windows-audio-validation.md)

**Follow playback.** Save Spatial Audio and PC EQ settings for an app under **Audio routing**, then enable **Follow playback** for your AirPods. Parity applies the saved settings when Windows identifies a single active player on the pair. Overview shows the active setup and lets you pause automatic switching.

**Try the room.** In **Sound → Spatial Audio → Sound check**, choose **7.1 speaker tour** and press **Play**. Follow the taps clockwise from the center speaker, then listen for the bass pulse. Switch modes while it plays. The tour and supported multichannel WAV files use separate speaker channels inside Sound check. Ordinary stereo music keeps its two source channels.

## Calls and physical controls

**Use a separate mic for calls.** In 0.33, go to **Microphone → Windows calls and playback → Use another mic for calls**. Pick a laptop or USB mic. Parity changes the Windows communications input and keeps your playback output. Apps that choose their own input need the same selection inside the app.

**Testing with music playing.** The Microphone page shows which apps are already using the selected input. If the music changes when a recording ends, try **Pause music while recording**. Parity checks that the same track, player, AirPods and output are still available before resuming. The switch starts off.

**Check the input before a call.** See the AirPods input level, record a sample, and listen back. Check the separate Windows call default and select the AirPods for apps that follow it. Choose the microphone side, switch between Standard, Voice Isolation, and Wide Spectrum, and choose a processing model. With a compatible pair and route, stereo playback can continue while the AirPods mic is in use.

**Get the stem and gestures right.** Pick the modes that press-and-hold cycles through, set press timing and tone volume, or bind keyboard shortcuts to actions you use from other apps. Practice nodding and shaking, adjust sensitivity, and assign each gesture to a shortcut such as play/pause or changing listening mode.

## Pulse

On AirPods Pro 3, start a recording to see your heart rate as it changes. Adjust the time window, check the session’s range and average, or open an earlier recording and inspect a specific part of it. An optional local feed supplies the latest reading to a streaming overlay or another app on the same PC.

<details>
<summary>Device and Windows settings</summary>

- **Playback behavior.** Automatic ear detection, a configurable resume window, Conversation Awareness, Personalized Volume, and sleep pause where supported.
- **Charging and case tools.** Optimized charging on supported firmware, battery history and alerts, and a nearby signal view for a case that’s broadcasting.
- **Listening controls.** Allow Off on supported models, allow Noise Cancellation with one earbud where available, and choose the stem’s listening modes.
- **PC audio tools.** Playback levels, microphone monitoring, voice enhancement, and Windows input and output controls. Parity’s digital playback meter reads signal level in dBFS, which is distinct from calibrated sound pressure at your ears.
- **Appearance.** Light and dark modes, reduced motion, adjustable window size, reorderable sidebar, startup, and language.

</details>

## Install

The beta targets **Windows 11 on x64**. Check the release tag and [0.33 testing notes](docs/release-0.33.md) first. A channel can still go quiet after microphone use on some setups. [How to recover and report it](docs/help.md#one-ear-went-quiet-after-a-call).

1. Download **Parity Setup** and its SHA-256 checksum from [Releases](https://github.com/owenawsong/parity/releases). [Verify the file](docs/help.md#check-the-installer). Quit Parity from the tray before updating.
2. Keep **Desktop app only** to pair and play through Windows. For battery readings, listening modes and AirPods EQ, select **Desktop app and AirPods controls**. This option installs a Bluetooth service and uses a signed USB/IP driver. It needs administrator approval and can temporarily disconnect Bluetooth devices. [Check your adapter](docs/bluetooth-compatibility.md) first.
3. Restart Windows if Setup asks, then pair your AirPods in Windows and open **Parity** from Start.

One installer includes Parity’s Bluetooth service and a separately signed USB/IP driver. If needed, Setup downloads .NET 10 Desktop and WebView2 from Microsoft. Secure Boot and Windows Test Mode can stay as configured. If WPods already manages Bluetooth and you decide to switch, uninstall it through **Installed apps** first. Confirm Windows Bluetooth works before enabling Parity’s service.

In version 0.33, open **Settings → About & legal → Check for updates** to check for a newer release. Pick **Include previews** for beta builds. Downloads and installation stay in your hands.

To remove Parity, use **Installed apps** in Windows Settings. Starting with 0.33.1, the uninstaller asks separately about shared Bluetooth controls. Choose **No** to leave them available to other accounts or **Yes** to request administrator approval to restore Windows Bluetooth for everyone. Parity keeps your preferences. [Removal guide](docs/help.md#remove-parity) · [Beta checklist](docs/private-beta.md)

## Compatibility

**AirPods Pro 3 is the primary pair tested with real hardware.** The other model layouts and listening-mode combinations below have been checked in simulation. Firmware, the Bluetooth adapter, and audio routing affect which features are available.

| AirPods family | Listening modes exposed in Parity |
| --- | --- |
| AirPods 1–4 without ANC | Standard playback |
| AirPods Pro 1 and AirPods Max 1 | Off, Transparency, Noise Cancellation |
| AirPods 4 with ANC, AirPods 5, and AirPods Max 2 | Off, Transparency, Adaptive, Noise Cancellation |
| AirPods Pro 2 and AirPods Pro 3 | Transparency, Adaptive, Noise Cancellation. Enable Off in Advanced settings. |

### A few common questions

**Why does the case sometimes show an older charge?** Some cases stop reporting while closed. Opening the lid or placing an earbud in the case can provide a new reading. Parity labels an older reading with the time since it last received one.

**Why does one app still sound like stereo?** With **Windows playback** selected, an app can send audio directly to the AirPods even while other apps play through Parity. Open **Sound → Spatial Audio → Audio routing** and look for **Through Parity** beside your player. If the player uses a separate output, choose **Open volume mixer** and set that app’s output to **Default**. You can keep whole-PC processing enabled.

**Can I use the microphone and keep listening in stereo?** On supported hardware, the Parity Bluetooth service can expose an AirPods microphone alongside stereo playback. The Microphone page lets you check what Parity sees and what Windows is using for calls.

**Does Setup include the animations?** Yes. The official Setup includes model-specific AirPods renders and animations for Overview and the nearby popup. They work offline and are selected when Parity identifies the model. You can import a custom pack in Settings → Appearance → Device artwork. [Artwork and motion tools](docs/local-artwork.md)

## Development and credits

- [Build Parity, preview the UI, and run checks](docs/development.md)
- [Build the interactive tour and verify its behavior](tools/launch/README.md)
- [Read the Windows audio validation notes](docs/windows-audio-validation.md)
- [Report a problem or share a hardware result](https://github.com/owenawsong/parity/issues/new/choose)

Parity takes design inspiration from [MagicPods](https://magicpods.app/), [AirPodsDesktop](https://github.com/SpriteOvO/AirPodsDesktop), and Apple’s AirPods experience. Its Bluetooth and device-control code builds on [WPods by FPNDev](https://github.com/FPNDev/wpods).

This modified version of WPods v0.4.1 (commit `0019866`) is dated **November 22, 2026** and is licensed under the [GNU General Public License v3.0](LICENSE). See the [third-party notices](THIRD-PARTY-NOTICES.txt) and [original WPods documentation](docs/wpods-upstream.md).

Parity is independent of Apple. AirPods and related Apple product names are trademarks of Apple Inc.
