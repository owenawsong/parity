# Custom Transparency, Conversation Boost, and playback level

## What the earbuds control

Custom Transparency changes how the AirPods reproduce their surroundings. Conversation Boost focuses that processing on someone speaking in front of the wearer. Apple's separate Conversation Awareness feature reacts when the wearer speaks. The Windows microphone monitor in Parity routes a selected PC input to the earbuds and serves a different purpose. [Apple's Headphone Accommodations guide](https://support.apple.com/en-us/102663)

LibrePods' Android implementation reads and writes a settings record containing per-ear amplification, tone, ambient noise reduction and Conversation Boost. The record uses the Bluetooth Classic Attribute Protocol (ATT). Parity's experimental reader opens a dedicated channel on an already encrypted AirPods connection. It checks the characteristic UUID at `0x0018` against the one observed on a Pro 3 before requesting its value. It recognizes 100- and 104-byte layouts. [LibrePods settings implementation](https://github.com/librepods-org/librepods/blob/89356c08cea3db0b6b54792d9329d09a87cc85fa/android/app/src/main/java/me/kavishdevar/librepods/data/Transparency.kt) · [podsd transport implementation](https://github.com/madeitdisfar/podsd/blob/d5e17679b4ecbef01b6034b8153f28aa9aa86516/src/bluetooth/att.rs)

With the read-capable Parity Bluetooth service running, the following command requests the stored settings for one connected pair. Use its address from the inventory below. Device reads are explicit and the profile stays in memory.

```powershell
python tools/inspect-transparency-profile.py --device <paired-address>
```

On success the reader prints the enabled flag, amplification, tone, ambient reduction, per-ear Conversation Boost, and own voice when present. An ATT error means no profile was obtained. A read does not change the listening mode or any hearing setting.

Run the read-only Windows inventory from the checkout with:

```powershell
python tools/inspect-transparency-services.py
```

The inventory prints each matching Bluetooth address. Use the address for the intended pair to request fresh SDP records. The tool verifies the Classic pairing and connection before and after discovery.

```powershell
python tools/inspect-transparency-services.py --live <paired-address>
```

On the test Pro 3 pairing, both Windows service caches contained Classic ATT handle ranges 0x004F–0x0052 and 0x0057–0x0057. LibrePods' known profile handle is 0x0018. These are cached advertisements and can omit private services. An overlapping handle on some other device would also need independent identification. The release condition for Windows editing is a recognized live profile, one deliberate change acknowledged and read back from the same pair, and restoration of the original setting with the other fields preserved.

### Connected Pro 3 check

Windows confirmed the paired AirPods were connected over Bluetooth Classic. The device container had 14 related devices and 21 interfaces, with zero Windows GATT service interfaces and zero paired LE endpoints in that container. Trying the paired Bluetooth address directly also returned no LE device.

A Winsock SDP lookup on that pair, requesting fresh records with `LUP_FLUSHCACHE`, returned eight service records. The two Classic ATT ranges were 0x004F–0x0052 and 0x0057–0x0057, the same ranges as in the cache. Neither included 0x0018. [Microsoft's Bluetooth service discovery documentation](https://learn.microsoft.com/en-us/windows/win32/bluetooth/bluetooth-and-wsalookupservicebegin-for-service-discovery)

The Windows Winsock catalog on this host also lists Microsoft's L2CAP stream provider (address family 32, protocol 256). Socket creation succeeded. A direct connection to the paired Pro 3 at ATT PSM 0x001F returned local Winsock error 10050 (WSAENETDOWN) before any ATT request reached the earbuds. During the same check, fresh service discovery succeeded and identified service 1801 at 0x0057 and service 4715650b-5e9d-4ac2-b898-a4fc0aa5df78 at 0x004F–0x0052.

On December 1, 2026, a temporary build opened PSM `0x001F` on the same Pro 3's encrypted Classic link using the existing Windows USB Bluetooth adapter. The earbuds returned ATT error `0x0E` (Unlikely Error) for the profile read. This confirms the read reached the earbuds. The code gives no specific cause. The original WPods service resumed on the same adapter after the test.

A second run kept an ordinary AirPods control session open. The earbuds answered its handshake in 536 ms. After a further 15 seconds, the standard Generic Attribute service at `0x0057` returned its expected value. Discovery then identified the following attributes on this pair:

| Item | Device response |
| --- | --- |
| Service enclosing the expected profile | `7798082b-b7b7-45a6-9933-563492efe04e`, handles `0x0012–0x002B` |
| Characteristic at `0x0017` | Value handle `0x0018`, UUID `d5621cc1-f7ab-45db-9403-9eaf744d5390` |
| Advertised properties | `0x16` (read, write without response, notify) |
| Direct read on that same bearer | ATT error `0x0E` naming request `0x0A` and handle `0x0018`, after 52 ms |

A separate Find Information request confirmed the characteristic UUID. A developer captured the same UUID and handle on a Pro 3 running firmware 8B41 and reported that iOS system reads succeeded. The developer's own CoreBluetooth app could see other services but could not discover this one. Neither observation establishes why the Windows read received `0x0E`. [AirPods Pro 3 developer report](https://developer.apple.com/forums/thread/845352) · [Bluetooth ATT error definitions](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/Core-61/out/en/host/attribute-protocol--att-.html)

No live profile notification has been observed in these tests. A separate diagnostic for temporarily subscribing to notifications passed protocol replays, including restoration after a lost acknowledgment. The Windows administrator prompt closed before that diagnostic ran on the physical pair. The subscription state and the user's hearing settings are still unknown.

The referenced clients identify Transparency by attribute handle. To obtain its service and characteristic UUIDs from an authorized PacketLogger capture, include connection setup and GATT discovery, then run:

```powershell
python tools/inspect-seal-trace.py capture.pklg --features transparency
```

The offline decoder pairs ATT Find Information, Read By Group Type and Read By Type requests with their responses on the same Classic bearer. It checks both UUID widths and the complete list of handles in a Find Information response. A value type that conflicts with the known Pro 3 UUID at `0x0018` suppresses subsequent profile decoding on that bearer until the expected UUID appears again. A different type at `0x0019` suppresses subscription reporting there. A trace without discovery can still be decoded from the documented handles, with less certainty. [Bluetooth ATT discovery rules, §3.4.3](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/Core-61/out/en/host/attribute-protocol--att-.html) · [GATT Client Characteristic Configuration, §3.3.3.3](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/Core-61/out/en/host/generic-attribute-profile--gatt-.html)

### Which evidence is still missing?

The key distinction is between discovering a setting and obtaining its value. A UUID of `0x2902` at `0x0019` identifies the subscription descriptor. Its presence cannot establish whether notifications are enabled. An acknowledged subscription also leaves the contents of `0x0018` unknown until the earbuds send a complete value. [LibrePods](https://github.com/librepods-org/librepods/blob/main/android/app/src/main/java/me/kavishdevar/librepods/data/Transparency.kt) places Conversation Boost inside that record. [Apple's instructions](https://support.apple.com/en-us/102663) likewise place it under Customize Transparency.

The next useful evidence is a saved Pro 3 trace showing a complete read or notification and a subsequent change to Conversation Boost on the same bearer. Compare the unmodified profile first, then look for changes to the per-ear flags and any unrelated fields. A trace of [OpenAirCare's Hearing Health feature](https://github.com/7nihilate/OpenAirCare) concerns the separate Hearing Aid profile below. Neither those results nor a rejection code from the Windows reader establishes that Windows can edit Custom Transparency.

If you already have complete Custom Transparency values from the same pair, put each value in a local plain-text file containing hexadecimal bytes, without ATT headers. The comparison reports changed controls and byte offsets without printing EQ band values. Add `--restored` to check that the final value exactly matches the baseline. The command exits with status 1 if restoration differs.

```powershell
python tools/inspect-transparency-profile.py --compare baseline.hex changed.hex --restored restored.hex
```

Keep the values local. Confirm their provenance in the capture before comparing them. A match establishes equality of the supplied bytes.

### Hearing Aid settings in a saved capture

AirPods can expose two records with similar per-ear controls. Custom Transparency uses ATT handle `0x0018` and starts with an enabled flag. The Hearing Aid record at `0x002A` starts with a four-byte header. Its contents alone do not establish whether Hearing Aid is active. [LibrePods handle map](https://github.com/librepods-org/librepods/blob/89356c08cea3db0b6b54792d9329d09a87cc85fa/android/app/src/main/java/me/kavishdevar/librepods/bluetooth/ATTManager.kt) · [podsd ATT definitions](https://github.com/madeitdisfar/podsd/blob/441da3e4b90be680bbf17f9b096b03bbdd0c16bb/src/bluetooth/att.rs)

To inspect the second record in an authorized local capture, run

```powershell
python tools/inspect-seal-trace.py capture.pklg --features hearing
```

The decoder requires Classic ATT and AirPods control traffic on the same connection. It recognizes 104-byte records with the headers described by [OpenAirCare](https://github.com/7nihilate/OpenAirCare/blob/0955580042201a78f899bcd56dfd6243be7d9384/crates/airpods-proto/src/hearing.rs) and reads the per-ear fields and own voice using the [LibrePods layout](https://github.com/librepods-org/librepods/blob/89356c08cea3db0b6b54792d9329d09a87cc85fa/android/app/src/main/java/me/kavishdevar/librepods/data/HearingAid.kt). The output can flag a change to the audiogram without printing the band values. Keep captures and decoded settings private. The existing `--features both` option still covers only seal testing and Custom Transparency.

[OpenAirCare reports](https://github.com/7nihilate/OpenAirCare/blob/0955580042201a78f899bcd56dfd6243be7d9384/README.md#troubleshooting) that a Pro 3 can acknowledge a write and discard its contents. Compare the following device read on the same bearer. The decoder distinguishes an exact match, a header-only difference and a changed payload. A matching read confirms the observed bytes at that time. It cannot establish an acoustic effect or persistence after reconnection.

This analysis runs entirely on saved data. The live Windows probe remains limited to the UUID-verified Custom Transparency characteristic. The Windows tests above establish neither the Hearing Aid characteristic UUID nor a successful profile read from this pair.

## What Windows can measure

The tool below watches one explicitly selected stereo playback endpoint using WASAPI loopback. It reports separate left and right one-second-window digital RMS values with A-weighting. It also reports Windows' endpoint gain and mute state separately. Audio stays in memory. The tool exits if the selected endpoint is invalidated. [Microsoft's loopback documentation](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording)

```powershell
$sdk = '.build/dotnet/dotnet.exe'
& $sdk run --project tools/headphone-level -c Release -- --self-test
& $sdk run --project tools/headphone-level -c Release -- --list
& $sdk run --project tools/headphone-level -c Release -- --endpoint '<render endpoint ID from the list>' --seconds 10
```

A 1 kHz digital sine with 0.01 peak amplitude has an expected RMS level of −43.01 dB relative to full-scale amplitude. The Windows virtual-endpoint test returned −43.0 on both channels. Frequency-response checks at 100 Hz, 1 kHz and 4 kHz passed at 44.1, 48 and 96 kHz. These tests establish the digital measurement only.

Apple shows headphone playback levels and exposure history. To convert Parity's digital measurements to an acoustic estimate, a reference must cover the exact earbud model, Windows output path, volume settings, and processing mode. A next experiment would measure a Pro 3 on an ear simulator at several normal playback levels and reserve a different signal and volume for validation. Confirm where endpoint attenuation is applied in the measurement path before adding it to any estimate. Changing the Windows volume could otherwise count the same attenuation twice. [Apple's headphone level meter](https://support.apple.com/guide/iphone/iph0596a9152/ios), [WHO and ITU safe-listening measurement framework](https://www.itu.int/dms_pub/itu-t/opb/joint/T-JOINT-WHO-2019-1-PDF-E.pdf)

### Bluetooth playback-level telemetry on the tested Pro 3

No supported Windows endpoint in the connected-pair inventory supplied an earbud-reported acoustic playback level. The checked LibrePods and podsd implementations exposed no identified headphone sound-pressure readout. Private device telemetry remains unknown.

Three standard LE Audio services have distinct meanings. Hearing Access identifies hearing aids and controls presets. Audio Input Control reports gain and mute for a particular input. Volume Control represents output volume on a scale of 0 to 255. None of these values represents sound pressure at the ear. An Apple Health headphone exposure sample records equivalent continuous A-weighted sound pressure over its sampling interval. A Windows loopback sample measures the digital playback signal. Neither establishes a live SPL-reporting characteristic on this Bluetooth pairing. [Bluetooth SIG Hearing Access](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/HAS_v1.0.1/out/en/index-en.html), [Audio Input Control](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/AICS_v1.0.1/out/en/index-en.html), [Volume Control](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/77401-VCS-html5/out/en/index-en.html), [Apple HealthKit headphone exposure](https://developer.apple.com/documentation/healthkit/hkquantitytypeidentifier/headphoneaudioexposure)

### Endpoint attenuation experiment and acoustic validation

On an idle, non-default AudioRelay virtual render endpoint, a stereo 48 kHz, 1 kHz sine at 0.01 peak amplitude played through shared-mode WASAPI. The relay process was closed. For each gain below, the meter captured three consecutive windows. Only the virtual endpoint gain changed, and the original gain was read back after restoration.

| Virtual endpoint gain | Left digital RMS | Right digital RMS |
| --- | --- | --- |
| 0 dB | −43.0 dBFS(A) | −43.0 dBFS(A) |
| −12 dB | −43.0 dBFS(A) | −43.0 dBFS(A) |
| 0 dB, restored | −43.0 dBFS(A) | −43.0 dBFS(A) |

On this virtual endpoint, the loopback signal excluded the endpoint gain change. Bluetooth absolute volume, firmware processing and the output transducer remain outside this experiment. Apple's HealthKit API provides equivalent continuous A-weighted sound pressure level samples on supported Apple platforms. Apple's Pro 3 technical specifications describe its adaptive processing but give no transfer function linking Windows render levels and gains to sound pressure. [Apple HealthKit exposure quantity](https://developer.apple.com/documentation/healthkit/hkquantitytypeidentifier/headphoneaudioexposure), [AirPods Pro 3 specifications](https://www.apple.com/airpods-pro/specs/)

A bench measurement on the Windows route can establish a calibration for a specified pair and operating range:

1. Use a calibrated occluded-ear simulator appropriate for insert earphones. Record the simulator, microphone, calibrator, tip and insertion method. Check the microphone calibration before and after the session. Use a quiet fixture and measure the background in each operating mode.
2. Record the AirPods model, firmware, Windows endpoint, Bluetooth playback profile, sample rate, left and right channel balance, endpoint gain and processing settings. Seat each earbud in the fixture. Keep automatic processing settings and nearby sound conditions reproducible.
3. With the earbuds in the fixture, play a fixed 1 kHz tone at conservative levels. At a fixed Windows gain, change the signal amplitude by a known amount. Then hold the signal amplitude fixed and change the Windows gain. Log each ear’s loopback RMS and simultaneous microphone LAeq over the same steady interval. Repeat across at least three intended gains. Use the measured paired changes to identify where gain enters the calculation.
4. Repeat with a documented broadband signal and independent reseatings. Keep a separate signal, gain and reseating out of the calibration fit. Compare the estimate against the simulator separately for each ear on these held-out trials. Report the maximum absolute discrepancy, reseating spread, calibration drift, spectrum and tested gain range.
5. Identify the acoustic reference plane. An ear-simulator measurement gives sound pressure at the simulator microphone. For a safe-listening exposure estimate, apply and document the appropriate reference-field correction and validate it on broadband material. Leave any unmeasured mode, playback profile or volume range uncalibrated. [ITU-T H.870 safe listening guidelines](https://www.itu.int/rec/T-REC-H.870/en)

### Pro 3 playback probe and calibrated prototype

A read-only probe of the active Pro 3 endpoint captured both channels of existing playback. In the observed windows it measured roughly −28 to −23 dBFS(A), with Windows reporting about −10.9 dB of master gain. There was no simultaneous acoustic reference, so these observations establish signal and gain coverage on the physical Bluetooth route.

The most recent Windows control session also reported settings `0x37 = 0x00` and `0x38 = 0x52`. CAPod's Pro 3 captures identify these as the limit switch and configured level. `0x52` represents a configured 82 dBA limit, which is independent of the changing playback level. A separate eight-second probe included a transition from idle to playback and logged one distinct control packet, `0x000E`, which public protocol notes identify as an audio-source response. The session log deduplicates identical control traffic. These checks cover the observed Windows session and leave private Apple-host telemetry unresolved. [CAPod's captured setting analysis](https://git.tysstech.com/TySS-Dev/capod/commit/26b04854c470fa7c7dc1754f38c7c754c8a935db) · [AACP opcode research](https://github.com/arctumn/ntpods/blob/main/docs/opcodes.md)

The probe accepts paired Windows and acoustic measurements from a calibrated bench. Record A-weighted equivalent levels on both ears for the same steady playback windows. The uncalibrated probe prints timestamps, stereo signal, sample rate and master and per-channel gain. Use steady windows with continuous playback, unchanged gains and mute off. Record the model, firmware, output route, fixture and processing state in `setup`. Use `ear-simulator` for levels measured at the fixture and `diffuse-field-corrected` only for measurements with the documented correction applied.

```powershell
$sdk = '.build/dotnet/dotnet.exe'
& $sdk run --project tools/headphone-level -c Release -- --validate-calibration measurements.json
& $sdk run --project tools/headphone-level -c Release -- --endpoint '<same render endpoint ID>' --seconds 10 --calibration measurements.json
```

Example structure with **synthetic measurements**, for checking the input format only.

```json
{
  "endpointId": "example",
  "sampleRate": 48000,
  "referencePlane": "ear-simulator",
  "setup": "Synthetic example",
  "trials": [
    {"id":"fit-1","signal":"tone","holdout":false,"gain":{"masterDb":-10,"leftDb":-10,"rightDb":-13},"leftDbFs":-40,"rightDbFs":-44,"leftDba":53,"rightDba":45},
    {"id":"fit-2","signal":"tone","holdout":false,"gain":{"masterDb":-10,"leftDb":-10,"rightDb":-13},"leftDbFs":-10,"rightDbFs":-14,"leftDba":83,"rightDba":75},
    {"id":"test-1","signal":"program simulation","holdout":true,"gain":{"masterDb":-10,"leftDb":-10,"rightDb":-13},"leftDbFs":-35,"rightDbFs":-39,"leftDba":59,"rightDba":49},
    {"id":"test-2","signal":"speech","holdout":true,"gain":{"masterDb":-10,"leftDb":-10,"rightDb":-13},"leftDbFs":-15,"rightDbFs":-19,"leftDba":77,"rightDba":71}
  ]
}
```

Each gain state gets a separate offset per ear. The bench comparison therefore accounts for attenuation already in the loopback signal. A state must have at least two fitting trials and two held-out trials using signals excluded from the fit. Validation must span at least 6 dB within the fit range on each side. The tool reports the worst held-out error and rejects a constant-offset model if any fit or validation trial differs by more than 3 dB. That threshold is a research gate for the supplied trials. A live estimate requires the same endpoint, sample rate, master and per-channel gains, and a signal level inside the held-out range. The bench operator is responsible for matching the firmware, fit and processing state. To evaluate broader release use, repeat the tests across content, reseatings, processing modes, physical units and playback routes. [ITU-T H.870 measurement method](https://www.itu.int/rec/T-REC-H.870/en)
