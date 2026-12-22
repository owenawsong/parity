# Capture an AirPods session with an iPad and Windows

Use this when you want to help verify what your AirPods send during Apple’s Acoustic Seal Test or a Custom Transparency adjustment. Keep the full diagnostic archive on your own devices. Pairside’s reader processes the Bluetooth trace locally and saves a filtered text report.

1. On the iPad, open Apple’s [Profiles and Logs](https://developer.apple.com/feedback-assistant/profiles-and-logs/?name=Bluetooth). Under **Bluetooth for iOS/iPadOS**, open the instructions and install Apple’s logging profile. Apple may ask you to sign in. Follow its instructions for your iPad and restart if prompted.
2. With logging active, connect your AirPods to the iPad. If they were already connected, disconnect and reconnect them in Settings so the trace includes channel setup.
3. Perform the action you want to capture.
   - **Acoustic seal.** Wear both earbuds. In Settings, select your AirPods Pro 3 and tap **Test Acoustic Seal**. Start the test when ready to hear its sound. Write down the approximate time and the result Apple displayed for each ear. Older AirPods Pro models call this **Ear Tip Fit Test**. [Apple’s fit-test guide](https://support.apple.com/en-ca/guide/airpods/dev5c4d302d7/web)
   - **Custom Transparency.** If you use Headphone Accommodations, open **Settings → Accessibility → Audio & Visual → Headphone Accommodations**. Under **Transparency**, open **Customize Transparency**. Note the original value of one setting, adjust it slightly, then restore it. Write down which control changed and when. [Apple’s customization guide](https://support.apple.com/en-us/102663)
4. Immediately trigger a **sysdiagnose** using the button combination in Apple’s logging instructions for your iPad. Give it several minutes. Open **Settings → Privacy & Security → Analytics & Improvements → Analytics Data**. Select the newest `sysdiagnose_…tar.gz` matching the time, then use **Share → Save to Files**. Transfer it to your PC using an external drive or your existing private file share. After collection, remove the Bluetooth logging profile in **Settings → General → VPN & Device Management**.
5. On Windows, double-click **Inspect iPad capture.cmd** in Pairside’s tools folder, choose the archive, and save the filtered report. The tool also accepts an individual PacketLogger `.pklg` file. If you want to share findings, send only the resulting text report and the observations from step 3.

A zero-match result can mean the archive omitted Bluetooth packet logs, missed the connection setup, or used a different exchange. The reader reports candidate seal messages and distinguishes Custom Transparency requests from device responses. The ear-by-ear result still comes from the iPad screen.

## Inspect recorded Pro 2 measurements

From the repository root, list the seal attempts in an existing recording. Each row gives the trace number, negotiated channel (`bearer`), arm number, and times in seconds since the first PacketLogger record in that trace. Channel and arm numbers restart in each trace. A complete exchange contains the documented arm, acknowledgement and 188-byte result on one channel.

```powershell
python tools/inspect-seal-trace.py recording.pklg --seal-passes
```

Use the capture notes or the stimulus player's timestamped routing log to confirm the model, which ear received the sound in each pass, and that both passes belonged to one test. Arm numbers alone cannot identify the stimulated ear. The example below selects trace 1, channel 1, with the left stimulus on arm 1 and the right stimulus on arm 2. Substitute the numbers from your recording. Both commands also accept a sysdiagnose archive.

```powershell
python tools/inspect-seal-trace.py recording.pklg --model pro2 --seal-run 1:1:1:2
```

For a qualifying pair the JSON reports confidence, coherence, and three raw seal inputs for the stimulated ear in each pass. It includes each result frame's SHA-256, timing, arm number and the decoder source. The source stores the right ear first and left ear second. Its controller rejects a stimulated block whose coherence falls below 0.1. The upstream developer reports confidence values of 22 and 30 from a Pro 2 hardware run. The code describes its scalar seal formula as provisional. Use the iPad screen as the reference for fit verdicts. [Upstream hardware report](https://github.com/raab-ing/librepods-windows/commit/ce288b8833fd957ba22ce3f41ecf1218216ff155) · [Packet fields](https://github.com/raab-ing/librepods-windows/blob/83d57ea750cd20824b1c6d4dd67f23af24ef04cd/windows/shared/airpods_packets.h) · [Stimulated-ear selection](https://github.com/raab-ing/librepods-windows/blob/83d57ea750cd20824b1c6d4dd67f23af24ef04cd/windows/shared/fittest.h)

The prototype returns `no_result` for Pro 3 or unknown models, incomplete or ambiguous pairs, unrecognized frames, and unusable measurements. It accepts only adjacent arms and the upstream 15-second response window. With uncertain stimulus labels, use the attempt listing. Exit code 0 means the recording was inspected and its JSON status describes the outcome. Exit code 2 indicates invalid arguments or unreadable input.

The automated fixtures use invented packets and stimulus labels. The upstream tree reviewed above contains no downloadable fit-test capture paired with Apple’s per-ear verdicts. Validation against real captures remains open.
