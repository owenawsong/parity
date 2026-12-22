# Build Parity

The desktop build uses the x64 .NET SDK pinned in [global.json](../global.json), Node.js 24, and PowerShell 7. The packaged client uses the Parity Bluetooth service for hardware controls. The UI preview runs with simulated devices.

## Build Parity Setup

Prepare the [device catalog](local-artwork.md) before building Setup, the desktop ZIP or Owner Preview. Each requires the full offline catalog. You can work on the [simulated UI](#preview-the-ui) without it.

From the repository root on Windows:

```powershell
npm --prefix ui ci
./build.ps1 -NativeOnly
./tools/build-parity-setup.ps1 -OutputPath dist/Parity-Setup-x64.exe
```

The build uses the .NET Framework compiler included in Windows to assemble Setup. It embeds the manifest-verified desktop ZIP, a Parity build of the Bluetooth service, and the pinned usbip-win2 installer. Setup verifies the USB/IP installer’s hash and publisher before running it for the optional Bluetooth install. Microsoft runtimes are downloaded only when missing and checked for a valid Microsoft signature.

To verify the EXE without changing the live app or Bluetooth, use `--verify-package <empty-directory>` for the desktop payload and `--verify-bluetooth-package <empty-directory>` for the service payload. The staged `Uninstall-Parity.ps1` accepts `-StageDirectory <directory>` to test file removal. [Beta checklist](private-beta.md)

`./tools/tests/check-parity-setup.ps1 -Setup dist/Parity-Setup-x64.exe` runs these checks together and verifies the bundled USB/IP package.

Add `-CheckUi` to test the extracted UI with Edge and a simulated Bluetooth host. In addition to first launch, model artwork, listening modes and Nearby, it checks search destinations, connection recovery, the equalizer, Spatial Audio, the input mixer, gesture practice, Pulse and battery history. Use a physical Windows test for pairing, audio and sleep/wake.

### Preparing a test release

Build from a clean source snapshot. The reviewed release inputs in [parity-runtime.json](../native/parity-runtime.json) identify the 19 native libraries and models by SHA-256. A source build from a different toolchain can have different hashes. Review any runtime change separately before changing this manifest. Setup never looks for an installed WPods runtime.

Use the following commands with a local copy of the reviewed runtime and the matching upstream installer as an optional source receipt. The staging command verifies files without executing the installer. The upgrade directory is a disposable copy of an extracted previous desktop. The candidate ZIP is the `ParityDesktop.zip` generated under `.build/parity-setup-*` in this build.

```powershell
$runtime = ./tools/stage-parity-runtime.ps1 -Source $reviewedFiles -Receipt $sourceInstaller
$setup = 'dist/Parity-0.33.2-Setup-x64.exe'
./tools/build-parity-setup.ps1 -OutputPath $setup -RuntimeRoot $runtime -VerifyRuntime
./tools/tests/check-parity-setup.ps1 -Setup $setup -CheckUi -VerifyRuntime -PreviousDesktop $previous -CandidateZip $candidateZip
./tools/tests/check-setup-layout.ps1 -OutputDirectory .build/setup-layout
```

For a signed release, pass `-SigningThumbprint` with the chosen publisher certificate to the build command. Use the Windows SDK with SignTool and a code-signing certificate in the current user’s Personal store. The script verifies signed components and timestamps before packaging. Unsigned builds are for testing. Compare the final SHA-256 sidecar with the downloaded Setup. Confirm the tag, version and publisher on the downloaded file.

0.33.2 is a private candidate. Its bundled USB/IP driver signature was verified. Setup itself is unsigned. Physical adapter and listening tests are pending.

For 0.33.1 onward, the manual checker requires a published, non-draft GitHub release with three matching uploads. For tag `v0.33.2` the required names are

- `Parity-0.33.2-Setup-x64.exe`
- `Parity-0.33.2-Setup-x64.exe.sha256`
- `Parity-0.33.2-source.zip`

Each must have state `uploaded`, a plausible size and SHA-256 digest metadata. Upload the source archive explicitly. GitHub’s automatic source links do not count. Earlier tags such as `v0.33.0` require only the matching installer and checksum. Preview releases require **Include previews (beta)**.

Run `dotnet run --project tools/tests/parity-releases` for offline feed tests. The `a2dp-recovery` and `wear-playback` projects under `tools/tests` cover delayed microphone commands and playback on reinsertion. Use [the beta checklist](private-beta.md) to test actual devices.

For a layout review, run the following commands from the repository root after a desktop build. Use an output folder for each run. The first two commands save screenshots and check for clipping, overflow and accessibility issues across the main pages and the call, recovery and update flows. The third measures cold and repeated navigation, rapid switching, reversing a disclosure and updates while a panel is hidden.

```powershell
python tools/tests/check-window-layout.py dist/pairside-live/web --widths 320 375 520 760 900 1150 --output .build/layout --fail-on-issues
python tools/tests/check-window-layout.py dist/pairside-live/web --connections --widths 320 375 520 760 900 1150 --output .build/connection-layout --fail-on-issues
python tools/tests/check-ui-motion.py dist/pairside-live/web --runs 2 --output .build/motion
```

Both checks use muted Edge and simulated data. To compare motion between builds, pass their two web directories before `--runs`. Alternate build order across runs and keep other browser tests idle while measuring.

### Official device artwork

Setup always includes the catalog. The verification command checks hashes against the installer manifest, verifies model and color coverage and rejects obsolete fallback files. Add `-CheckUi` for interaction tests and a migration check of all 64 Quick controls layouts against the extracted assembly. That check requires PowerShell 7.6 or newer. Both commands use staging directories and leave live Bluetooth settings alone.

```powershell
./tools/build-parity-setup.ps1 -OutputPath dist/Parity-Candidate-x64.exe
./tools/tests/check-parity-setup.ps1 -Setup dist/Parity-Candidate-x64.exe
```

## Build the desktop package

From the repository root:

```powershell
npm --prefix ui ci
./build.ps1 -NativeOnly
./tools/build-pairside-live.ps1 -PackagePath dist/Parity-win-x64.zip
```

The native build uses the upstream Rust/C++ toolchain and downloads models for microphone processing. See [the native build scripts](../native) for compiler and dependency setup. The package builder reads `.build/native/bin` by default. Pass `-RuntimeRoot <directory>` to select an existing native payload for either build. The local development build without `-PackagePath` still supports the legacy development adapter.

The builder creates a fresh web bundle, a per-file manifest and the installer. The desktop ZIP contains the same catalog as Setup and prints a SHA-256 checksum. Per-user imports and the Owner Preview controls stay out of the package.

Extract the archive and run `./Install-Parity.ps1 -StageDirectory <empty-directory>` to verify a package in isolation. To install for the current user, run the installer without arguments. The Start menu entry is **Parity**. The install directory remains `%LOCALAPPDATA%\Programs\Pairside` for compatibility with previous builds.

## Preview the UI

```powershell
npm --prefix ui ci
npm --prefix ui run build
node ui/preview/build.mjs
```

Without the device catalog, use `node ui/build.mjs --source-only` and `node ui/preview/build.mjs --source-only` for development. A source-only preview can omit model-specific media. Never use it to assess release artwork.

Open `dist/Pairside.html` for the dashboard or `dist/Latchwave Popup.html` for the nearby prompt. For a separate Windows preview app, publish `src/Pairside/Pairside.csproj` to `dist/pairside-desktop` and run `./tools/install-pairside-desktop.ps1` without `-Live`.

Use `./tools/build-pairside-live.ps1 -OwnerPreview` for the local Owner Preview page. Choose a model, finish and connection state to inspect how the catalog looks at different window sizes. The build rejects `-OwnerPreview` together with `-PackagePath`.

After importing the rotation assets, generate the local Overview poses and motions from the same cached bundles with `python tools/import-airpods-overview.py --ffmpeg <ffmpeg.exe>`. The importer uses Pillow, NumPy, OpenCV, and FFmpeg 9 or newer with HEVC alpha support. Owner Preview's **Overview connection** view plays the opening, holds the turn, and lets you confirm the connection to see the reveal. The source cache stays in `.build`. The release includes the prepared WebPs and WebMs.

## Run the checks

With Python, Playwright, Microsoft Edge, the pinned .NET SDK, and the UI dependencies installed:

```powershell
python -m pip install playwright
python tools/tests/run-regressions.py
```

After building the desktop, check the welcome screen with `python tools/tests/check-first-run.py dist/pairside-live/web`. This uses simulated devices in muted Edge. Setup verification with `-CheckUi` also runs it against the extracted package.

For a live route comparison use `dotnet run --project tools/tests/call-routes -c Release -- --active-airpods-inputs`. This lists active app names on Windows inputs with AirPods or A2DP in the name. It reads session metadata without opening a capture. A renamed endpoint may be absent.

The suite covers model-dependent listening controls, connection behavior, spatial rendering, microphone routing, battery history, gesture input, and UI handling of media and localization. Live Bluetooth behavior still needs a test on the relevant AirPods and adapter. See [Windows audio validation](windows-audio-validation.md) for hands-on checks.

## Project layout

| Path | Role |
| --- | --- |
| [`ui/src`](../ui/src) | Desktop UI, nearby popup, and components |
| [`src/WPods`](../src/WPods) | Windows host, device state, Bluetooth protocol, and audio pipeline |
| [`src/Pairside`](../src/Pairside) | Separate desktop host for the simulated preview |
| [`tools/tests`](../tools/tests) | Regression tests |
| [`native`](../native) | Native build and microphone-processing dependencies |

## Artwork

[Local artwork and motion tools](local-artwork.md) describes the media import. First run uses the Pro 3 opening clip. The four guide images in `ui/src/assets/guide` preserve the original frames and alpha channel. They come from Pro 3 at 4.25 s and 4.75 s, Pro 2 at 0.75 s and Max 2 at 4.25 s in the corresponding `local-*-loop.webm` files. The open rear view shows the physical button.

## Local integrations

The [device status API](device-api.md) returns one read-only snapshot per connection. It is disabled by default and independent of Pulse.
