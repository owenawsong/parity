# Interactive Parity preview

This page embeds the frontend from the **0.33.1 Windows release candidate**. It connects to the English browser fixture in `ui/preview/host.js` instead of Windows. All battery, media, microphone, motion and device values are examples. The frame is sandboxed without access to the parent origin. It can't open a file picker, start Bluetooth, play tracks or record a microphone. Closing or resetting the preview discards the demo state.

The browser version stays on 0.33.1 while Windows 0.33.2 undergoes separate testing. For a matching checkout, use the [source archive for the live preview](https://owenawsong.github.io/parity/source/Parity-0.33.1-demo-source.zip). Rebuilding from newer Windows sources requires repinning the candidate first.

## Reproduce the page

Use PowerShell from the project root with Node 24, Python 3.13 or later, Playwright, Edge, FFmpeg with the libvpx VP9 decoder and libx264, and an extracted public-build package. Keep the source version and extracted web directory in sync. The Windows packaging instructions are in [development](../../docs/development.md). The separately licensed device artwork comes from the release. A source-only build omits required assets.

```powershell
npm --prefix ui ci
python -m pip install playwright pillow
$web = '.build/public/web'
$out = '.build/tour'
$release = '.build/release'
$proof = '.build/tour-checks'
python tools/launch/encode_fallback.py $web .build/tour-h264
node tools/launch/build.mjs $web $out .build/tour-h264
python tools/launch/check_models.py $out
python tools/launch/check_gallery.py $out $proof
python tools/launch/verify.py $out $proof "$release/Parity-0.33.1-Setup-x64.exe.sha256"
```

The offline `index.html` embeds the app. Keep its sibling `web` and `motion` folders together. The `motion` packs supply the selected clip or frame sequence to a local file sandbox. Deploy only the contents of `web`. Serve that directory over HTTP to test the hosted page. The desktop demo runs in `preview.html` with an opaque origin and no access to the network through fetch. Direct links to a model or setup defer loading the desktop until a visitor scrolls to it or selects a feature.

The user-initiated release check requests only a specific public GitHub release. It enables the direct release link only if the prerelease status, date, tag and exact names, sizes and GitHub digests of the installer, checksum and source archive match. Update `site.js`, `verify.py`, `package_site.py` and the source link in `build.mjs` together when a version or file changes. The check never downloads or opens an executable.

## Find your pair

The gallery supports 11 models and 24 model and finish choices. The two Max generations share five colors, so 19 sets of footage cover every selection. Search by a model name or the A-number printed on a device. Pause and drag, or use the arrow keys to inspect the turn. The selected finish and listening mode carry over when you open the demo. AirPods without noise control offer shortcuts to batteries, Quick controls and the microphone instead.

Only the selected product loads its opening and six-second turn. The gallery tries transparent VP9, then silent H.264 and finally a 30 fps WebP sequence drawn from the same footage. A browser missing video frame callbacks also uses these frames for the demo's reconnect animation. The build checks both desktop connection factories before adding this browser adapter. There are no changes to the installed Windows player. The gallery pauses offscreen. Reduced motion starts on an open still and still allows manual rotation. Shared preview links include just the section, selected model and optional finish. Searches and USB IDs stay on the page.

To check the mobile handoff in other browser engines and exercise the fallback without a video decoder, run these additional tests.

```powershell
python -m playwright install firefox webkit
python tools/launch/check_gallery.py $out $proof --engine webkit --mode links
python tools/launch/check_gallery.py $out $proof --engine firefox --mode links
python tools/launch/check_gallery.py $out $proof --engine webkit --mode startup
python tools/launch/check_gallery.py $out $proof --engine firefox --mode startup
python tools/launch/check_models.py $out --engine webkit --motion-only
python tools/launch/check_models.py $out --frames --motion-only
```

The startup tests interrupt a document or script download, keep the server unavailable through both attempts, and hold an otherwise valid script past the slow-load prompt. They check that the model, finish, listening mode and page position survive recovery. A slow response can finish on its own. A failed request gets one automatic retry while the demo is visible.

The test uses an ephemeral loopback server, closes it on completion and intercepts GitHub requests with fixture data. It checks the main views, tray, EQ, mic switching, model artwork, adapter lookup, reduced motion and release handling. It cannot certify Bluetooth, audible playback or live GitHub availability.

## Reproduce the media

Use FFmpeg with the libvpx VP9 decoder for transparency. The film renderer uses the existing Pro 3 turn and original screen captures. No audio from a media player is included. The optional original accompaniment uses NumPy, SciPy, pyloudnorm and SoundFile.

```powershell
$base = '.build/tour-media'
$media = "$base/Media"
New-Item -ItemType Directory -Path "$base/motion" -Force | Out-Null
ffmpeg -v error -y -c:v libvpx-vp9 -i "$web/local-pro3-loop.webm" -vf "fps=30,format=rgba" -frames:v 180 -start_number 0 "$base/motion/case%03d.png"
python tools/launch/capture.py $out "$base/shots" --sequences
python tools/launch/press.py "$base/shots" $out $media
python tools/launch/film.py $base "$media/Films"
python tools/launch/score.py "$base/bed.wav"
```

The gallery renderer also writes `web/social.png`. To publish the web version, finish it with the command below. This includes the corresponding preview source, notices and license in the site. The official release source archive, installer and checks must be from the same build.

```powershell
python tools/launch/package_site.py $release $out
python tools/launch/verify.py $out $proof "$release/Parity-0.33.1-Setup-x64.exe.sha256"
```

The second browser pass exercises Credits in a new tab and a full navigation away and back, including a return at the bottom of the page. The local readiness time in the report is a single load on the test computer, with no tracking or reporting to an external service.

Host the contents of `web` at the project URL. Set the GitHub link preview manually from `GitHub social preview.png`. If you change domains, update the social image URL, player links and README before sharing. Keep demo code and media terms with any distributed copy. See [the third-party notices](../../THIRD-PARTY-NOTICES.txt).
