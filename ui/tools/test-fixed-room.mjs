import { build } from 'esbuild';
import { mkdtemp, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const result = await build({
  stdin: {
    resolveDir: fileURLToPath(new URL('../', import.meta.url)),
    contents: `
      import { SpatialStage } from './src/components/spatialStage';
      import bytes from './src/assets/fixed-room.bin';
      const title = document.querySelector('h1');
      // Use the real browser graph without opening any audio device.
      window.AudioContext = class extends OfflineAudioContext {
        constructor() { super(2, 16384, 48000); }
      };
      async function check() {
        const samples = new Float32Array(bytes.buffer, bytes.byteOffset, bytes.length / 4);
        if (samples.length !== 9 * 2 * 2048 * 2) throw Error('unexpected kernel size');
        for (const [index, immersion] of ['subtle', 'natural', 'spacious'].entries())
        for (const [spacing, angle] of [20, 30, 55].entries()) {
          const slot = index * 3 + spacing;
          const stage = new SpatialStage(angle, 'matched', immersion);
          const ctx = stage.context;
          const pulse = ctx.createBufferSource();
          pulse.buffer = ctx.createBuffer(2, 4096, 48000);
          pulse.buffer.getChannelData(0)[0] = 1;
          pulse.buffer.getChannelData(1)[2048] = 1;
          await stage.frontPair(pulse.connect(ctx.createChannelSplitter(2)));
          stage.spatialMix.connect(ctx.destination);
          pulse.start();
          const audio = await ctx.startRendering();
          for (let ear = 0; ear < 2; ear++) {
            const rendered = audio.getChannelData(ear);
            let error = 0, power = 0;
            for (let i = 0; i < 4096; i++) {
              const expected = samples[slot * 8192 + i*2 + ear];
              error += (rendered[i] - expected) ** 2;
              power += expected ** 2;
            }
            if (!(power > .01 && error / power < 1e-7))
              throw Error('wrong ear, normalization or delay at ' + angle + ' degrees (' + error / power + ')');
          }
        }
        // Reconfigure an already connected graph without restarting the source.
        const stage = new SpatialStage(20, 'matched', 'subtle');
        const ctx = stage.context;
        const pulse = ctx.createBufferSource();
        pulse.buffer = ctx.createBuffer(2, 16384, 48000);
        pulse.buffer.getChannelData(0)[0] = 1;
        pulse.buffer.getChannelData(0)[12288] = 1;
        await stage.frontPair(pulse.connect(ctx.createChannelSplitter(2)));
        stage.spatialMix.connect(ctx.destination);
        pulse.start();
        stage.configure(30, 'soft', 'natural');
        stage.configure(55, 'boost', 'spacious');
        const audio = await ctx.startRendering();
        for (let ear = 0; ear < 2; ear++) {
          const output = audio.getChannelData(ear);
          for (let i = 0; i < 2048; i++) {
            if (Math.abs(output[i] - samples[2*i+ear]) > .0001 ||
                Math.abs(output[12288+i] - samples[8*8192+2*i+ear]) > .0001)
              throw Error('live room change did not settle on the final choice');
          }
        }
      }
      check().then(() => title.textContent = 'Fixed file audition passed live changes and all nine room and spacing combinations in both ears',
        e => title.textContent = 'Fixed audition failed: ' + e.message);
    `,
  },
  loader: { '.bin': 'binary', '.ogg': 'binary' },
  bundle: true, write: false, format: 'iife',
});
const path = join(await mkdtemp(join(tmpdir(), 'parity-fixed-')), 'test.html');
await writeFile(path, '<!doctype html><h1>Testing</h1><script>' + result.outputFiles[0].text + '</script>');
console.log(path);
