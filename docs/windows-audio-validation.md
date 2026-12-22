# Windows audio validation

## Quick controls and speaker tour

Use a connected pair as the default Windows output. Open Quick controls, mute, adjust the slider, and confirm that the endpoint stays muted. Change output while dragging the slider. The slider should disappear and neither releasing the pointer nor pressing a key should adjust the new output. Check that **Ctrl+,** opens customization and **Set a shortcut** focuses the Quick controls binding even after filtering shortcuts to assigned ones.

In **Sound → Spatial Audio → Sound check**, play **7.1 speaker tour**. The order is center, front right, right, rear right, rear left, left, front left, then a bass pulse. Switch between Stereo and Fixed during playback. The position should advance without starting over. Stop and confirm that no speaker stays highlighted. For file tests use WAVEFORMATEXTENSIBLE masks `0x3f` (5.1 rear), `0x60f` (5.1 side) and `0x63f` (7.1). Verify both the stereo fold-down and the spatial render with one channel active at a time. These tests exercise the local player. They do not establish a multichannel Windows output or verify Bluetooth playback at the earbuds.

## Service and driver

On November 22 the development PC reported WPods.Service 0.4.2 over WinUSB with its adapter guard clear. Parity has its own desktop executable and preferences. Both clients depend on the installed Bluetooth service.

WPods 0.4.3 adds experimental HD voice for older AirPods and improves how its service recognizes Windows Hands-Free channels. Builds of both tags passed in separate directories. I replayed a normal compound L2CAP signaling frame inside the 0.4.3 source and its parent before the split signaling fix. Only the fixed build recognized the embedded incoming RFCOMM connection, kept it through a pending response, and consumed it on success. That verifies the parser path without an adapter takeover. [WPods 0.4.3 release](https://github.com/FPNDev/wpods/releases/tag/v0.4.3) · [Split signaling fix](https://github.com/FPNDev/wpods/commit/6a406c3d94e944ce9c6fc2b5aefce0875703af64)

A second replay varied the signaling ID, channel ID and position in the command list. The fixed build passed 64 single-command and 64 compound exchanges. The parent revision missed those requests on the tested receive path. The replay verified parser state without starting a Bluetooth service.

Parity 0.19.8 incorporates USB/IP attachment and Bluetooth lifecycle changes from [WPods 0.4.5](https://github.com/FPNDev/wpods/releases/tag/v0.4.5). Release tests cover version-specific USB/IP arguments, microphone removal when the selected Classic link closes, and Windows device-start failure handling. The installer tracks its own USB/IP shutdown task across setup and removal. The ownership fixtures also cover a borrowed installation and a task changed by its owner. Physical adapter failure recovery still needs testing on representative radios.

Generic Windows VoIP call events belong to the calling application. The AirPods service tells Parity when Hands-Free audio starts, which is useful for routing but arrives too late to identify an unanswered call. A nod-to-answer feature needs a verified incoming-call signal and a verified call action for the chosen Windows calling app before it can be offered in the UI. [Windows VoipPhoneCall](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.calls.voipphonecall)

## Media handoff

Parity snapshots the current playback choices before enabling Spatial Audio or PC Equalizer. It restores those choices when Hands-Free audio needs the earbuds. It resumes processing when the same AirPods are attached, no conflicting capture is active, and the original output choices are back. A change in Windows or the player's output wins. **Skip automatic restore** stops recovery for the current session from Overview or Sound. Saved sound profiles are available for later use. Repeated audio initialization failures also stop automatic recovery.

After an unexpected loss of the control channel, Parity gives the same pair up to 25 seconds to reconnect. An explicit Disconnect clears the request. The playback queue holds at most 100 milliseconds of PCM at 48 kHz. If the reader stalls, the queue retains the newest frames and applies a short ramp over the discontinuity. This bounds queue backlog independently of Bluetooth transport latency.

Playback diagnostics identify current streams by Core Audio endpoint ID. **Through Parity** means the app is routed to the virtual input of the renderer. **Direct to AirPods** means that app is using the earbuds' physical output. The status reflects active sessions, including sessions between audible samples. Whole-PC playback shows track details when the media session matches a player with an unambiguous route through Parity. [Windows audio sessions](https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-sessions)

On Bluetooth stacks with separate stereo and mono playback endpoints, Parity checks channel counts before choosing an endpoint for Spatial Audio. An exact existing default is preferred when it is suitable. With several candidates and no suitable default, the stereo endpoint must be unambiguous.

On this PC the AudioRelay render endpoint currently mixes two channels at 48 kHz. This is sufficient for Parity's binaural stereo rendering. Live discrete surround would need a playback endpoint that exposes the original multichannel samples. The file-based Sound check can already use separately decoded 5.1 channels.

On December 2 the endpoint loopback test identified where the rear channels were lost. A six-channel source sent a different tone to each speaker. The left and right front tones appeared separately, while both rear tones, center and LFE appeared in both captured channels. Reproduce this with `dotnet run --project tools/tests/windows-spatial-mix -c Release -- --surround-input` when the virtual output is idle. The probe reports the tones actually present at capture and checks the Windows output roles afterward. **Sound → Spatial Audio → Audio routing** shows the current renderer input format during live routing.

The [six-channel USB playback prototype](../tools/tests/spatial-usb-output/README.md) preserved 12,483 frames per channel through an in-memory USB/IP transfer. Its candidate endpoint declares six speaker positions. The next step is to enumerate it in an isolated Windows guest, observe the actual speaker mask and repeat the six-tone test before binaural rendering.

I tested Windows process loopback against a synthetic stream that belonged to the probe's own process. It captured cleanly, but muting that process's Windows audio session dropped captured RMS from 0.001414 to 0.000015. Unmuting returned it to 0.001414. All playback defaults stayed in place. So capturing a player and muting its session would also silence the audio Parity needs to render. Microsoft documents a per-device audio processing effect or separate virtual endpoint as possible foundations for deeper integration. A virtual endpoint would need to expose discrete input channels and implement real loopback. The SysVAD sample simulates loopback with a tone and would need additional work plus a signed driver package. [Process loopback sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) · [Componentized audio effects](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/implementing-audio-processing-objects) · [SysVAD sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample/)

This Windows build accepted process-loopback requests for two, six and eight channels. To check the actual content, I sent six distinct tones to the two-channel virtual endpoint and measured 168,000 frames from this process alone. Windows mixed all six tones into the first two channels and returned silence on channels three through six. A wider capture format therefore still received stereo content on this path. Windows kept all default playback roles during the experiment.

The packaged Sound check preserved all six tones on separate channels when decoding a 5.1 WAV file in the WebView. Switching from Fixed to Head Tracked kept the same file playback instance. This verifies that the file decoder and channel graph can supply discrete surround to Parity's binaural renderer.

For a sample of 39 unambiguous listening-mode writes followed by a matching AirPods report, the median was about 0.95 seconds. These are device report timings measured from the existing log. They do not measure when the audio changed inside the earbuds or how soon the app displayed the pending selection.

## Head tracking across models

Parity has received usable head motion from AirPods Pro 3 on service 16. Two other models have public hardware findings that matter when extending support.

- On AirPods 3 (A2564/A2565), one tested firmware delivered motion through RemoteHID. The project publishes captured reports to replay when developing a decoder. [MousePods device findings](https://github.com/starman-tech/mousepods/blob/main/docs/DISCOVERIES.md#2-airpods-3-do-not-speak-sensordatawx)
- On AirPods Max 2 (A3454, firmware 8E258), a Windows bridge reports motion on service 6 and uses a different axis mapping. Verify a full left and right turn, upward and downward pitch, and a return across the rear boundary against a device recording before enabling the model in Parity. [AirPods Max 2 Windows bridge](https://github.com/FIocker/aap-head-tracker)

Fixed Spatial Audio can be tested independently because it uses the speaker positions without motion input.

### Comparing the two rooms

1. Play a familiar stereo track with a centered voice. Under **Sound → Spatial Audio → Speaker setup**, choose **Standard**, **Natural** and **Match Stereo**. Make sure the app is routed through Parity.
2. Start in Fixed. Face forward, select Head Tracked and recenter. Listen for a shift in the voice or a level jump. Turn right and check that the voice moves left. Turn through the rear boundary slowly in both directions and listen for an abrupt swap.
3. Try **Subtle** and **Spacious** during the same passage. The direct center should stay focused while the reflected sound changes. Immersion is shared across apps. Spacing and volume can also be saved per app.
4. Switch back to Stereo and open **Sound check**. Play a local stereo file and change speaker setup without restarting it. The voice and tap references are isolated direction checks. Use a file to audition the room.

The live renderer uses two front directions and four reflection directions. Stereo material remains a two-channel source. The three volume settings target −1.5, 0 and +1.35 LU relative to the input after settling. These are relative digital measurements. The limiter can reduce gain on loud peaks.

After changing the renderer, regenerate the Fixed file responses with `dotnet run --project tools/tests/spatial-render -c Release -- --export-fixed ui/src/assets/fixed-room.bin`. Then run `python tools/tests/run-regressions.py` and `python ui/tools/test-spatial-levels.py`. The file player uses browser HRTF panners for moving sources, so its tracked output can differ from the native renderer.

## Microphone sample and stereo handoff

**December 12 comparison.** With music playing, the user reported both sides stayed audible after a browser mic test, with a small change in music quality during capture. Windows reported Microsoft Edge using the AirPods input, and the desktop saw two virtual capture sessions close. The service accepted stereo START 854 and 755 ms after those stops. A third session continued for several minutes. Check the active input in Parity before comparing another run. Simultaneous users sharing the microphone can prevent the last-capture stop.

The endpoint can report mic-off while the previous stereo stream is still active. In the second trace the audio state was `02` at +294 ms, `00` at +528 ms, and `02` at +762 ms. Immediate replay and re-record now account for this transition, with a 350 ms suspend window and a 950 ms total restart window from mic-off. They skip that extra wait when the mic stays shared or the stream was already quiet. These state bits cannot establish which ear is audible.

When Windows exposes a controllable song, **Pause music while recording** offers an opt-in comparison. Leave it off to reproduce the original conditions. Turn it on for a second recording. Resume requires the original media session, track, output, and unchanged wear state. A call, disconnection, manual playback, or leaving the page cancels automatic resume. No change to the global Low mic latency setting is required.

In the 0.24 comparison with Edge still capturing, the first Parity sample peaked at −16 dBFS in Windows and −15 dBFS in the Parity feed. The wearer reported both ears audible through replay. A second brief recording registered at the Windows meter floor while the Parity feed peaked at −32 dBFS. Neither sample closed the final microphone stream, so this run does not verify the last-client transition or establish the reason for the second reading.

On November 25, AirPods Pro 3 lost audible playback in one ear after Parity stopped the microphone recording. In the monitored stops, the AirPods reported mic-off within 250–380 ms of the STOP command. Windows loopback measured both channels at similar levels across the next two seconds. The Bluetooth service recorded no Hands-Free or controller reconnection at that time. Loopback measures the Windows mix before the endpoint's hardware output. [Microsoft on loopback recording](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording)

With **Low mic latency** on, Windows still closed the recording stream when Stop was pressed. Parity left the AirPods microphone stream active, and both ears kept playing in the live test. This identifies the microphone shutdown transition as a suspect and gives users an opt-in workaround. Confirming the underlying fault requires observing the output as the earbuds leave microphone mode.

Separately, starting a new recording during replay could leave a disposed token attached to the microphone page. A regression test now verifies that canceling the old replay releases ownership and that its eventual completion cannot interrupt the new sample.

The desktop allows up to 450 ms from capture close for the virtual microphone to go idle, then up to one second for the earbuds to acknowledge STOP. Parity’s service can retry STOP once after 500 ms if the same pair still reports an active microphone. Another call or capture cancels the retry. This service change is separate from desktop updates on PCs running the stock WPods service. Test stopping a recording with music playing first, then test immediate replay separately.

With the updated Parity Bluetooth service, an accepted Windows playback START establishes which stream is playing. If the same pair then reports its microphone going idle while playback is active, the service requests SUSPEND and waits for acceptance before requesting START. Pausing playback, starting a call or disconnecting cancels recovery. The Release packet replays cover both directions, fragmented signaling, timeout and two simultaneous pairs. The desktop separately waits ten seconds before applying an automatic Hands-Free disable on attach and rechecks for an active call at the point of the change.

A temporary service test on December 2 reached this path on a physical AirPods Pro 3. The pair acknowledged the original Windows stereo START, reported the microphone turning on and off, then accepted SUSPEND and START on the same stream. The Windows render client stayed open. The test counted 44,624 decoded mic samples and retained no recording. Stock WPods then reopened the control channel, Parity reported the pair ready, and both Windows audio endpoints returned. The service exchange alone cannot establish what the wearer heard in each ear.

The guided runs submitted alternating left and right tones at a peak of −24 dBFS to the selected AirPods stereo endpoint, before mic stop and after the earbuds accepted the restart. On the final repeat the wearer had Spotify playing and heard only the Bluetooth disconnect and reconnect sounds. Neither tone sequence was audible to the wearer, so the listening result is inconclusive. The test did not measure whether Spotify masked the tones. Stock WPods and the selected audio endpoints were restored.

## Verification

- For saved sound settings, select an app in **Sound → Spatial Audio → Audio routing** and turn on **Remember sound settings**. Choose a Spatial Audio mode and adjust **Settings → Advanced settings → Windows audio → PC Equalizer**. Switch to another app while audio is playing and confirm the old app returns to its previous Windows output. Switch back and verify the saved curve and route, including after a call and on a second AirPods pair. After restart, use **Apply saved settings** in Audio routing to reapply the current source’s setup.
- Run `python tools/tests/run-regressions.py` for head pose and rendering, case signals, role restoration, UI behavior and shared-feature regressions.
- Run the Windows spatial mix test with `--virtual-loopback` for a short, quiet test solely on the existing AudioRelay virtual endpoint. It checks that Windows delivers an independent loopback signal and verifies all default output roles after the test.
- An isolated probe set both per-app playback roles on its own executable, exited without restoring them, then relaunched. The replacement process found the saved journal and restored both roles. The Windows playback defaults stayed in place.
- Run the spatial render test with `--soak-minutes 60` to continuously vary speaker spacing, head pose and signal presence. It checks allocation, peak limits and timing per audio buffer.
- The November 22 run processed 98,851 40 ms buffers over 75 minutes without rendering-thread allocation or limiter violations. The longest measured render was 14.70 ms. The run exercised the renderer in isolation from Bluetooth.
- Parity 0.17.2 passed 332 browser-fixture navigation and routing cycles over 45 minutes from 320 to 1,024 px. The DOM count held at 2,152 after the pages loaded. A separate model fixture checked nine profiles across three widths.
- Live call acceptance requires an incoming call to the test Windows app. Play audio in Fixed or Head Tracked, accept and end the call, then verify the actual mic in use and that the previous media returns. Repeat with a manual output change during the call and a second call a moment after the first.
