// Run with node ui/tools/test-media-timeline.mjs, then open the printed HTML.
import { build } from 'esbuild';
import { mkdtemp, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { jsxDomPlugin } from './jsx-dom.mjs';

const ui = fileURLToPath(new URL('../', import.meta.url));
const result = await build({
  stdin: {
    resolveDir: ui,
    contents: `
      import { createMediaTimeline } from './src/components/mediaTimeline';
      import { setLabels } from './src/i18n';
      import { store } from './src/state';
      import locale from '../src/WPods/locales/en-US.json';

      let clock = 10_000;
      Date.now = () => clock;
      let nextId = 0;
      const timers = new Map();
      window.setTimeout = (callback, delay) => { timers.set(++nextId, { callback, at: clock + delay }); return nextId; };
      window.clearTimeout = (id) => timers.delete(id);
      const tick = (elapsed = 250) => {
        clock += elapsed;
        for (const [id, { callback, at }] of [...timers]) {
          if (at > clock) continue;
          timers.delete(id);
          callback();
        }
      };
      let intersection;
      let observing = false;
      window.IntersectionObserver = class {
        constructor(callback) {
          intersection = isIntersecting => { if (observing) callback([{ isIntersecting }]); };
        }
        observe() { observing = true; }
        disconnect() { observing = false; }
        takeRecords() { return []; }
      };
      let hidden = false;
      Object.defineProperty(document, 'hidden', { get: () => hidden });
      const report = document.querySelector('h1');
      const assert = (result, message) => { if (!result) throw new Error(message); };
      const labels = locale.labels;
      setLabels(labels, 'en-US', false, () => {});
      const media = { id: 'test', trackId: 'song', playing: false };
      const reading = { positionMs: 5000, durationMs: 20000, minSeekMs: 0,
        maxSeekMs: 20000, canSeek: true, rate: 1, observedAtMs: clock };
      store.nowPlaying = media;
      store.mediaTimeline = reading;
      const meter = createMediaTimeline();
      document.body.append(meter.el);
      const slider = meter.el.querySelector('input');
      const rangeValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');
      let sliderWrites = 0;
      Object.defineProperty(slider, 'value', {
        get() { return rangeValue.get.call(this); },
        set(value) { sliderWrites++; rangeValue.set.call(this, value); },
      });
      const elapsed = meter.el.querySelector('.wp-media-time__label');
      const observer = new MutationObserver(() => {});
      observer.observe(meter.el, { attributes: true, childList: true, subtree: true });

      try {
        assert(!observing, 'An inactive timeline should not watch for intersections.');
        meter.render();
        intersection(true);
        observer.takeRecords();
        const repeats = 20;
        for (let i = 0; i < repeats; i++) {
          store.mediaTimeline = { ...reading };
          meter.render();
        }
        const paused = observer.takeRecords().length;
        assert(timers.size === 0 && slider.value === '5000' && elapsed.textContent === '0:05',
          'Paused timeline should remain at 0:05 with no timer.');

        media.playing = true;
        meter.render();
        observer.takeRecords();
        for (let i = 0; i < 4; i++) tick();
        const playing = observer.takeRecords().length;
        assert(timers.size === 1 && slider.value === '6000' && elapsed.textContent === '0:06',
          'Progress should reach 0:06 after four quarter-second ticks.');
        slider.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }));
        assert(window.sent?.type === 'seekMedia' && window.sent.positionMs === 11000,
          'Arrow Right should seek from 0:06 to 0:11.');
        assert(elapsed.textContent === '0:11', 'The pending seek should display 0:11.');
        const scheduledAfterSeek = nextId;
        for (let i = 0; i < 7; i++) tick();
        assert(nextId === scheduledAfterSeek && elapsed.textContent === '0:11',
          'A pending seek should wait for confirmation without quarter-second repaints.');
        tick(50);
        assert(elapsed.textContent === '0:07' && timers.size === 1,
          'An unconfirmed seek should restore extrapolated playback at the confirmation deadline.');

        store.mediaTimeline = { ...reading, positionMs: 11000, observedAtMs: clock, minSeekMs: 1000, maxSeekMs: 17000 };
        meter.render();
        assert(slider.min === '1000' && slider.max === '17000', 'Updated seek bounds should apply.');
        setLabels({ ...labels, 'media.timeOf': '{elapsed} / {duration}' }, 'en-US', false, () => {});
        meter.render();
        assert(slider.getAttribute('aria-valuetext') === '0:11 / 0:20', 'Updated translation should apply.');
        intersection(false);
        assert(timers.size === 0, 'Offscreen playback should have no timer.');
        intersection(true);
        hidden = true;
        document.dispatchEvent(new Event('visibilitychange'));
        assert(timers.size === 0, 'Hidden playback should have no timer.');
        observer.takeRecords();
        const writesBeforeHidden = sliderWrites;
        for (let i = 0; i < repeats; i++) {
          store.mediaTimeline = { ...reading, positionMs: 13000 + i, observedAtMs: clock };
          meter.render();
        }
        const hiddenMutations = observer.takeRecords().length;
        assert(hiddenMutations === 0 && sliderWrites === writesBeforeHidden && elapsed.textContent === '0:11',
          'Snapshots in a hidden document should leave the timeline DOM untouched.');
        hidden = false;
        document.dispatchEvent(new Event('visibilitychange'));
        assert(timers.size === 1 && elapsed.textContent === '0:13',
          'Visible playback should display the latest snapshot and resume scheduling progress.');
        store.windowVisible = false;
        store.mediaTimeline = { ...reading, positionMs: 14000, observedAtMs: clock };
        meter.render();
        assert(timers.size === 0 && elapsed.textContent === '0:13',
          'The host visibility flag should suspend a timeline even before the window class changes.');
        store.windowVisible = true;
        meter.render();
        assert(timers.size === 1 && elapsed.textContent === '0:14', 'Showing the host window should refresh the timeline.');
        document.body.classList.add('is-hidden');
        meter.render();
        assert(timers.size === 0, 'The Windows host hiding the window should cancel progress.');
        document.body.classList.remove('is-hidden');
        document.documentElement.dataset.presentation = 'tray';
        store.mediaTimeline = { ...reading, positionMs: 15000, observedAtMs: clock };
        meter.render();
        assert(timers.size === 0 && elapsed.textContent === '0:14', 'The tray panel should leave the timeline suspended.');
        document.documentElement.dataset.presentation = 'full';
        meter.render();
        assert(timers.size === 1 && elapsed.textContent === '0:15', 'Restoring the main window should resume progress.');
        meter.leave();
        assert(timers.size === 0 && !observing, 'Leaving the page should cancel progress and intersection monitoring.');
        meter.render();
        assert(observing && timers.size === 0, 'Re-entering should wait for a fresh intersection before scheduling.');
        intersection(true);
        assert(timers.size === 1, 'Progress should restart when the timeline intersects again.');

        media.playing = false;
        store.mediaTimeline = { ...reading, positionMs: 15000, maxSeekMs: 12000 };
        meter.render();
        const writesBeforeClamp = sliderWrites;
        for (let i = 0; i < repeats; i++) meter.render();
        assert(sliderWrites === writesBeforeClamp && slider.value === '12000' && elapsed.textContent === '0:15',
          'A paused position outside the seek window should keep the slider clamped without repeated value writes.');

        report.textContent = 'Playback timeline: ' + paused + ' DOM mutations across ' + repeats +
          ' unchanged paused snapshots; ' + playing + ' across four playing ticks; ' +
          hiddenMutations + ' across ' + repeats + ' hidden snapshots.';
        if (window.checkMutations) {
          assert(paused === 0 && playing <= 6, 'Redundant playback timeline mutations returned.');
        }
        report.textContent += ' Behavior checks passed.';
      } catch (error) {
        report.textContent += ' FAILED: ' + error.message;
        throw error;
      }
    `,
  },
  bundle: true,
  format: 'iife',
  write: false,
  plugins: [jsxDomPlugin({ i18nModule: join(ui, 'src/i18n.ts') })],
});
const directory = await mkdtemp(join(tmpdir(), 'parity-media-timeline-'));
const output = join(directory, 'index.html');
await writeFile(output, `<!doctype html><meta charset="utf-8"><title>Playback timeline test</title>
<h1>Playback timeline test pending</h1>
<script>window.checkMutations = ${!process.argv.includes('--measure-only')};
window.pairsidePreviewHost = {postMessage: message => { window.sent = message; }};</script>
<script>${result.outputFiles[0].text.replaceAll(/<\/script/gi, '<\\/script')}</script>`);
console.log(output);
