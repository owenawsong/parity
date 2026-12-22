import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { build } from 'esbuild';
import { jsxDomPlugin } from '../tools/jsx-dom.mjs';
import { appArtwork, modelArtwork, popupAssets } from '../tools/popup-assets.mjs';

const src = new URL('../src/', import.meta.url);
const sourceOnly = process.argv.includes('--source-only');
const buildDir = fileURLToPath(new URL('../../.build/', import.meta.url));
const inlineAsset = async (file, kind) =>
  `data:${kind === 'video' ? 'video/webm' : 'image/webp'};base64,${await readFile(file, 'base64')}`;
const [art, popups] = sourceOnly ? [null, null] : await Promise.all([
  appArtwork(buildDir, inlineAsset),
  popupAssets(buildDir, inlineAsset),
]).catch(error => {
  if (error.code !== 'ENOENT') throw error;
  throw new Error(`Missing catalog artwork at ${error.path}. Prepare the local artwork using docs/local-artwork.md or pass --source-only.`, { cause: error });
});
const artwork = {
  PRO3_HOME_ART: JSON.stringify(art?.hardware ?? {}),
  AIRPODS_MODEL_ART: JSON.stringify(modelArtwork(art)),
  AIRPODS_LOCAL_ART: JSON.stringify(art?.localHardware ?? null),
  AIRPODS_LOCAL_POPUPS: JSON.stringify(popups),
};
const file = (relative) => fileURLToPath(new URL(relative, src));
const scriptLiteral = (value) => JSON.stringify(value).replaceAll('<', '\\u003c');
const bundle = async (entry, define) => {
  const result = await build({
    entryPoints: [file(entry)],
    bundle: true,
    minify: true,
    format: 'iife',
    target: 'chrome120',
    define,
    loader: { '.webp': 'dataurl', '.ogg': 'binary', '.bin': 'binary' },
    write: false,
    plugins: [jsxDomPlugin({ i18nModule: file('i18n.ts') })],
  });
  return result.outputFiles[0].text;
};
const [app, popup, css, host, popupHost, html, previewCss, controls, popupHtml, locale] = await Promise.all([
  bundle('main.tsx', {
    ...artwork,
    OWNER_PREVIEW: JSON.stringify(process.argv.includes('--owner-preview')),
    AIRPODS_CONNECT_MOTION: JSON.stringify(art?.connections ?? null),
    AIRPODS_WAITING_MOTION: JSON.stringify(art?.waiting ?? null),
  }),
  bundle('popup/popup.tsx', artwork),
  bundle('styles/index.css', {}),
  readFile(new URL('./host.js', import.meta.url), 'utf8'),
  readFile(new URL('./popup-host.js', import.meta.url), 'utf8'),
  readFile(new URL('./preview.html', import.meta.url), 'utf8'),
  readFile(new URL('./preview.css', import.meta.url), 'utf8'),
  readFile(new URL('./preview-controls.js', import.meta.url), 'utf8'),
  readFile(new URL('./popup-preview.html', import.meta.url), 'utf8'),
  readFile(new URL('../../src/WPods/locales/en-US.json', import.meta.url), 'utf8')
    .then(JSON.parse),
]);

const frame = (bridge, script) => `<!doctype html><html lang="en-US" data-theme="dark">
<meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Parity</title><style>${css}</style><body>
<script>const previewLocales = ${scriptLiteral({ 'en-US': locale })};\n${bridge}</script>
<script>${script.replaceAll(/<\/script/gi, '<\\/script')}</script></body></html>`;
const out = new URL('../../dist/', import.meta.url);
await mkdir(out, { recursive: true });
const output = new URL('Pairside.html', out);
await writeFile(output, (process.argv.includes('--full')
  ? html.replace('<html lang="en" data-theme="dark">', '<html lang="en" data-theme="dark" data-preview-view="full">')
  : html)
  .replace('/* PREVIEW_STYLES */', () => previewCss)
  .replace('/* PREVIEW_CONTROLS */', () => controls)
  .replace('/* FRAME_DOCUMENT */', () => scriptLiteral(frame(host, app))));
console.log(fileURLToPath(output));
const popupOutput = new URL('Latchwave Popup.html', out);
await writeFile(popupOutput, popupHtml
  .replace('/* FRAME_DOCUMENT */', () => scriptLiteral(frame(popupHost, popup))));
console.log(fileURLToPath(popupOutput));
