# Offline multichannel playback lab

Run the tests from the repository root. No audio endpoint, USB device, service or Bluetooth adapter is opened.

```powershell
dotnet run --project tools/tests/spatial-usb-output -c Release
```

The lab builds a render-only USB Audio Class 1 configuration, decodes complete USB/IP isochronous OUT submissions and renders the separate speaker lanes to two headphone channels. It shares the service's USB/IP wire codec, the desktop's measured KEMAR responses and the desktop's `SpatialStereo.SpeakerPair` convolution code.

| Layout | Channel mask | Channel order | PCM bytes per ms |
| --- | --- | --- | ---: |
| 5.1 rear | `0x003f` | FL, FR, FC, LFE, BL, BR | 576 |
| 5.1 side | `0x060f` | FL, FR, FC, LFE, SL, SR | 576 |
| 7.1 surround | `0x063f` | FL, FR, FC, LFE, BL, BR, SL, SR | 768 |

Each mask represents a distinct lab configuration with a separate USB serial. The input terminal, PCM descriptor and packet size are generated together. Every millisecond carries 48 frames of signed little-endian 16-bit PCM. Empty and short packets contribute their complete frames. The decoder validates the whole transfer, skips alignment padding, and rejects overlapping spans, partial frames, oversized packets and truncated transfers. See the [USB Audio Class 1 specification](https://www.usb.org/sites/default/files/audio10.pdf), [USB/IP protocol](https://docs.kernel.org/usb/usbip_protocol.html) and [Windows channel masks](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/channel-mask).

The lab places front speakers at ±30° and dialogue at 0°. The 5.1 rear and side variants use ±130° and ±100° respectively. The 7.1 layout uses ±145° behind and ±90° to the sides. Each direction is filtered independently, then both ears receive a common low-passed LFE feed and linked peak protection. The renderer interpolates heading changes across 128 frames. Tests rotate each speaker to the front and compare it with a center impulse, check front versus rear separation on a quarter turn, and verify that splitting packets leaves the output unchanged. Allocation checks cover the render loop only.

## Audition a local multichannel WAV

Use a 48 kHz, 16-bit PCM WAV with a WAVEFORMATEXTENSIBLE header and one of the supported masks. The optional final argument is a fixed listening direction in degrees, positive to the right. The output path must be new.

```powershell
dotnet run --project tools/tests/spatial-usb-output -c Release -- --render surround.wav facing-forward.wav
dotnet run --project tools/tests/spatial-usb-output -c Release -- --render surround.wav facing-right.wav 90
```

The converter writes a stereo WAV of the same duration. Listen in Stereo to avoid processing the output twice. Compare a scene with dialogue in the center and ambience behind. Facing right should put dialogue on the left and rear sound on the right. This developer tool uses dry directional sources with conservative gain. It does not apply the live renderer's room reflections or adaptive loudness matching.

## Next Windows experiment

Use a disposable Windows VM with the existing usbip-win2 virtual host controller. A separate lab host would need to serve the descriptors and standard enumeration requests, implement streaming alternate settings 0 and 1, and schedule USB/IP OUT completions at the virtual USB frame clock with cancellation. Reuse the service's loopback import restrictions. Keep the lab serial and bus ID separate from the AirPods microphone. The bundled Windows USB audio driver supports multichannel Type I PCM. [Microsoft USB audio class driver](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys-)

Take a VM snapshot. Record the three default render endpoint IDs and identify the new render endpoint by its lab device instance. Query its WASAPI mix format, channel mask and shared-mode format support. Direct a test client to that endpoint by ID. Feed one isolated marker at a time to each channel and record the service-side PCM lanes before headphone processing. Require six or eight matching speaker positions in the Windows format and a one-to-one match in the captured channel matrix. Check frame continuity, stream stop and restart, detach, and the default endpoint IDs afterward. Attaching a new endpoint can itself affect Windows default selection, which is why this step belongs in the isolated VM. [Windows device formats](https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-formats)

The offline result covers descriptor structure, byte order, channel separation and binaural rendering with synthetic poses. Windows enumeration, speaker mapping through the mixer, USB scheduling and sustained queue behavior remain unmeasured. A subsequent AirPods playback trial would need a bounded bridge between the virtual USB clock and the Bluetooth output clock, followed by integration of the renderer with the stereo headphone endpoint. Parity’s previous six-tone test on AudioRelay measured an upstream stereo mix. [Windows audio validation](../../../docs/windows-audio-validation.md)
