import { spawnSync } from 'node:child_process';
import { copyFile, mkdir, mkdtemp, rm, stat, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { appArtwork, popupAssets } from '../ui/tools/popup-assets.mjs';

if (process.argv.length !== 3 || path.extname(process.argv[2]).toLowerCase() !== '.zip') {
  throw new Error('Usage: node tools/export-parity-artwork.mjs <new-output.zip>');
}
const target = path.resolve(process.argv[2]);
if (await stat(target).catch(error => {
  if (error.code !== 'ENOENT') throw error;
  return null;
})) throw new Error('Choose a new ZIP path.');

const build = fileURLToPath(new URL('../.build/', import.meta.url));
const sources = new Map();
const register = (file, _kind, filename = path.basename(file)) => {
  if (sources.has(filename) && sources.get(filename) !== file) throw new Error(`Duplicate artwork filename: ${filename}`);
  sources.set(filename, file);
  return filename;
};
const [art, popups] = await Promise.all([appArtwork(build, register), popupAssets(build, register)]);
const manifest = {
  version: 1,
  hardware: art.localHardware,
  waiting: art.waiting,
  connections: art.connections,
  popups,
};
const selected = new Set();
function collect(value) {
  if (typeof value === 'string' && sources.has(value)) selected.add(value);
  else if (value && typeof value === 'object') for (const child of Object.values(value)) collect(child);
}
collect(manifest);

const folder = await mkdtemp(path.join(os.tmpdir(), 'parity-artwork-'));
try {
  await mkdir(path.dirname(target), { recursive: true });
  for (const filename of selected) await copyFile(sources.get(filename), path.join(folder, filename));
  await writeFile(path.join(folder, 'manifest.json'), JSON.stringify(manifest));
  const result = spawnSync('tar.exe', ['-a', '-cf', target, '-C', folder, 'manifest.json', ...selected], { stdio: 'inherit' });
  if (result.error || result.status !== 0) throw result.error ?? new Error('Could not write the artwork ZIP.');
  console.log(`Exported ${Object.keys(manifest.hardware).length} artwork variants and ${selected.size} media files to ${target}`);
} finally {
  await rm(folder, { recursive: true });
}
