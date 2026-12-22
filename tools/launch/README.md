# Interactive Parity preview

This page embeds the frontend from the **0.33.1 Windows release candidate**. It connects to the English browser fixture in `ui/preview/host.js` instead of Windows. All battery, media, microphone, motion and device values are examples. The frame is sandboxed without access to the parent origin. It can't open a file picker, start Bluetooth, play tracks or record a microphone. Closing or resetting the preview discards the demo state.

## Reproduce the page

Use PowerShell from the project root with Node 24, Python 3.13 or later, Playwright, Edge and an extracted public release. Keep the source version and extracted web directory in sync. The Windows packaging instructions are in [development](../../docs/development.md). The separately licensed device artwork comes from the release. A source-only build omits required assets.

```powershell
npm --prefix ui ci
python -m pip install playwright
$web = '.build/public/web'
$out = '.build/tour'
$release = '.build/release'
$proof = '.build/tour-checks'
node tools/launch/build.mjs $web $out
python tools/launch/verify.py $out $proof "$release/Parity-0.33.1-Setup-x64.exe.sha256"
```

The standalone `index.html` embeds the app and media. Its credits and source links use the sibling `web` directory. The web version in `web/index.html` loads the interface and only the assets it needs. Serve the latter over HTTP. The user-initiated release check requests only a specific public GitHub release. It enables the direct release link only if the prerelease status, date, tag and exact names, sizes and GitHub digests of the installer, checksum and source archive match. Update `site.js`, `verify.py`, `package_site.py` and the source link in `build.mjs` together when a version or file changes. The check never downloads or opens an executable.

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
