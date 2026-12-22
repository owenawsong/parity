// Run with node ui/tools/test-output-route.mjs, then open the printed HTML file.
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
      import { createAudioMotion } from './src/pages/audioMotion';
      import { setLabels } from './src/i18n';
      import { apply, dirty, store } from './src/state';
      import locale from '../src/WPods/locales/en-US.json';

      const labels = locale.labels;
      setLabels(labels, 'en-US', false, () => {});
      const page = createAudioMotion({ go() {}, update() {} });
      document.body.append(page.el);
      const card = page.el.querySelector('.wp-sound-output');
      const name = card.querySelector('strong');
      const report = document.querySelector('h1');
      const select = (id) => {
        store.byId.set(id, { id, conn:'connected', capSet:new Set() });
        store.selected = id;
      };
      const receive = (id, defaultOutput, action = 'idle') => {
        apply({ type: 'outputRoute', id, defaultOutput, action, otherOutput:
          defaultOutput?.onPair === false ? defaultOutput.name : null });
      };
      const assert = (result, message) => {
        if (!result) throw new Error(message);
      };
      const check = (expectedName = '') => {
        page.sections.outputRoute();
        assert(name.textContent === expectedName, 'Expected output name: ' + expectedName);
        assert(card.closest('section').hidden === !expectedName, 'Wrong route hint visibility');
      };
      try {
        store.attached = 'airpods-a';
        select('airpods-a');
        check();
        receive('airpods-a', null);
        check();
        receive('airpods-a', { name: null });
        check();
        receive('airpods-a', { name: 'AirPods', onPair: true });
        check();
        dirty.clear();
        receive('airpods-a', { name: 'AirPods', onPair: true, silence: 'muted' });
        assert(dirty.has('outputRoute'), 'Muting did not invalidate the output card');
        check('Playback is muted');
        card.querySelector('button').click();
        assert(window.sent.type === 'openSoundSettings', 'Mute hint must leave the Windows volume under user control');
        receive('airpods-a', { name: 'AirPods', onPair: true, silence: 'zeroVolume' });
        check('Volume is at 0%');
        receive('airpods-a', { name: 'AirPods', onPair: true });
        check();
        receive('airpods-a', {name: null, onPair: false, silence: 'muted'});
        check('Unnamed audio device');
        card.querySelector('button').click();
        assert(window.sent.type === 'usePairOutput' && window.sent.id === 'airpods-a', 'An unnamed output cannot be recovered');
        select('airpods-b');
        check();
        receive('airpods-a', { name: 'Speakers', onPair: false });
        check();
        select('airpods-a');
        check('Speakers');
        dirty.clear();
        receive('airpods-a', { name: 'Speakers', onPair: false });
        assert(!dirty.has('outputRoute'), 'Identical notifications repaint the output');
        receive('airpods-a', { name: 'Speakers', onPair: false }, 'settings');
        assert(dirty.has('outputRoute'), 'Overview action changes repaint the output');
        apply({ type: 'spotifyOutput', source: 'spotify', id: 'airpods-a', name: 'USB headset' });
        check('Speakers');
        card.querySelector('button').click();
        assert(window.sent?.type === 'openSoundSettings', 'The settings link did not ask Windows to open Sound settings');
        apply({ type: 'visibility', visible: false });
        receive('airpods-a', { name: 'AirPods', onPair: true });
        check();
        apply({ type: 'visibility', visible: true });
        receive('airpods-a', { name: 'Speakers', onPair: false });
        check('Speakers');
        store.byId.get('airpods-a').conn = 'notConnected';
        check();
        store.byId.get('airpods-a').conn = 'connected';
        store.state = {ready:true};
        page.enter();
        const room = page.el.querySelector('.wp-room__body');
        const picker = room.querySelector('select');
        assert(picker.value === 'windowsMix', 'Default spatial source changed');
        picker.value = 'mediaPlayer';
        picker.dispatchEvent(new Event('change'));
        assert(window.sent.type === 'setSpatialPlayer' && window.sent.name === 'mediaPlayer', 'Wrong source switch');
        apply({type:'spotifySpatial', source:'mediaPlayer', id:'airpods-a', mode:'stereo', status:'noPlayer'});
        apply({type:'spotifyOutput', source:'spotify', id:'airpods-a', name:'Previous output'});
        store.nowPlaying = {title:'Unrelated song', app:'Spotify', spatialSource:'spotify', playing:true};
        page.sections.spotifySpatial();
        assert(room.querySelector('.wp-room__feedback p').textContent.includes('Windows Media Player'), 'Wrong missing player guidance');
        assert(!room.textContent.includes('Unrelated song') && !room.textContent.includes('Previous output'), 'Stale player metadata');
        store.nowPlaying = {title:'Local recording', app:'Media Player', spatialSource:'mediaPlayer', playing:true};
        apply({type:'spotifyOutput', source:'mediaPlayer', id:'airpods-a', name:'USB output'});
        page.sections.spotifySpatial();
        assert(room.textContent.includes('Local recording') && room.textContent.includes('USB output'), 'Missing selected player metadata');

        const label = room.querySelector('.wp-room__feedback p');
        const mixer = [...room.querySelectorAll('.wp-room__feedback button')].find(b => b.textContent === 'Open volume mixer');
        const activeApp = (key, app, path) => ({key, app, output:path === 'other' ? 'Speakers' : 'AirPods', path});
        const music = activeApp('appleMusic', 'Apple Music', 'direct');
        const browser = activeApp('app-test', 'Browser', 'spatial');
        const showMix = (paths, status = 'playing', routed = true) => {
          apply({type:'spotifySpatial', source:'windowsMix', id:'airpods-a', mode:'fixed', status, routed, paths, inputChannels:2, inputSampleRate:48000});
          page.sections.spotifySpatial();
        };
        store.nowPlaying = {title:'Music', app:'Apple Music', spatialSource:'appleMusic', playing:true};
        showMix([browser, music]);
        const inputFormat = room.querySelector('.wp-room__format');
        assert(!inputFormat.hidden && inputFormat.textContent.includes('Stereo · 48 kHz'), 'Missing negotiated spatial input format');
        assert(!mixer.hidden && label.textContent.includes('Apple Music'), 'Missed the playing app bypassing a working mix');
        mixer.click();
        assert(window.sent.type === 'openVolumeMixer', 'A bypass must lead to per-app outputs');
        assert(!room.querySelector('.wp-room__paths li button'), 'Whole-PC guidance should keep the whole-PC source');
        showMix([music, {...music, path:'spatial'}]);
        assert(mixer.hidden && !label.textContent.includes('Apple Music'), 'Split app streams are ambiguous');
        showMix([{...music, path:'spatial'}]);
        assert(mixer.hidden && room.querySelector('.wp-room__paths > button').hidden, 'The mixer action survived route recovery');
        showMix([music], 'waiting', false);
        assert(inputFormat.hidden, 'Disconnected route retained its format');
        assert(mixer.hidden, 'A stopped bridge trusted its old routes');
        store.nowPlaying = null;
        showMix([music, {...browser, path:'other'}], 'waiting');
        assert(!mixer.hidden && !label.textContent.includes('Apple Music'), 'Multiple bypassed apps were attributed to one player');
        showMix([]);
        assert(mixer.hidden, 'Guidance remained without active app sessions');

        store.stateCaps.add('sleepDetection');
        const spatial = status => {
          apply({ type:'spotifySpatial', source:'mediaPlayer', id:'airpods-a', mode:'tracked', status });
          page.sections.spotifySpatial();
        };
        const pose = () => apply({ type:'spotifyPose', id:'airpods-a', yaw:20, pitch:0 });
        spatial('playing');
        pose();
        assert(store.spotifyPose?.yaw === 20, 'An active tracked stream did not accept its pose');
        spatial('recoveringMotion');
        pose();
        assert(store.spotifyPose === null, 'Recovering motion must clear the old pose and ignore late reports');
        assert(room.querySelector('[data-mode]').dataset.mode === 'fixed', 'Fallback diagram should be Fixed');
        assert(room.querySelector('input[value="tracked"]').checked, 'Head tracked selection should survive recovery');
        spatial('noMotion');
        const retry = [...room.querySelectorAll('button')].find(button => button.textContent === 'Retry head tracking');
        assert(!retry.hidden, 'An exhausted motion retry should show a manual action');
        retry.click();
        assert(window.sent.type === 'spotifySpatialMode' && window.sent.name === 'tracked', 'Retry should keep the selected mode');
        spatial('playing');
        pose();
        assert(retry.hidden && store.spotifyPose?.yaw === 20, 'Recovered tracking did not accept pose or clear its action');

        const initialEq = { enabled: false, low: 55, mid: 62, high: 38 };
        store.state.onboardEq = initialEq;
        const equalizer = page.el.querySelector('#sound-equalizer');
        const custom = equalizer.querySelector('input[value="custom"]');
        const recommended = equalizer.querySelector('input[value="recommended"]');
        const bass = equalizer.querySelector('#eq-low');
        const status = equalizer.querySelector('[role="status"]');
        const renderEq = () => page.sections.equalizer();
        const settleEq = (request, status) => {
          apply({type:'onboardEqResult', id:'airpods-a', request, status});
          renderEq();
        };
        renderEq();
        assert(!equalizer.querySelector('.wp-eq-card__bands').hidden && bass.disabled && bass.valueAsNumber === 50,
          'Recommended should keep a neutral read-only graph');
        custom.click();
        const enable = window.sent;
        assert(enable.type === 'setOnboardEq' && enable.value.low === 55 && enable.value.enabled, 'Enabling EQ lost its bands');
        settleEq(enable.request, 'sent');
        assert(custom.checked && !bass.disabled && bass.valueAsNumber === 55, 'An absent echo reset or locked the equalizer');
        assert(status.textContent === 'Sent to your AirPods', 'A completed write is neither a failure nor a device confirmation');
        store.state.onboardEq = enable.value;
        renderEq();
        assert(status.textContent === 'Saved on your AirPods', 'A later matching report did not confirm the edit');
        recommended.click();
        const disable = window.sent;
        settleEq(enable.request, 'sent');
        assert(status.textContent === 'Saving…', 'An older command cleared the current save');
        settleEq(disable.request, 'failed');
        assert(status.textContent === 'Couldn’t send the latest change.', 'A failed write did not expose retry');
        equalizer.querySelector('.wp-eq-card__footer > button:last-child:not([hidden])').click();
        assert(window.sent.request > disable.request && !window.sent.value.enabled, 'Retry lost the requested setting');

        // Exercise the real range handlers without wall-clock timer jitter.
        const set = window.setTimeout, clear = window.clearTimeout;
        const timers = new Map();
        let now = 0, serial = 0;
        window.setTimeout = (fn, ms) => {
          timers.set(++serial, { fn, due: now + ms });
          return serial;
        };
        window.clearTimeout = id => timers.delete(id);
        const advance = ms => {
          now += ms;
          for (const [id, { fn, due }] of timers) {
            if (due > now) continue;
            timers.delete(id);
            fn();
          }
        };
        const pointer = type => bass.dispatchEvent(new PointerEvent(type, { pointerId: 9, isPrimary: true }));
        const move = value => {
          bass.valueAsNumber = value;
          bass.dispatchEvent(new Event('input'));
          renderEq();
        };
        const connect = (connectionId, low) => {
          store.state = {ready: true, connectionId, onboardEq: { ...initialEq, enabled: true, low }};
          renderEq();
        };
        connect(101, 43);
        window.curves.length = 0;
        pointer('pointerdown');
        for (let i = 44; i <= 80; i++) {
          move(i);
          advance(25);
        }
        pointer('pointerup');
        bass.dispatchEvent(new Event('change'));
        advance(250);
        assert(window.curves.length === 1 && window.sent.type === 'setOnboardEq' && window.sent.value.low === 80,
          'A sustained drag sent intermediate packets or lost its final value');
        const saved = window.sent;
        pointer('pointerdown');
        move(27);
        settleEq(saved.request, 'sent');
        pointer('pointercancel');
        renderEq();
        advance(250);
        assert(window.curves.length === 1 && bass.valueAsNumber === 80 && status.textContent === 'Sent to your AirPods',
          'Cancel without preview wrote a curve or lost the previous save');
        pointer('pointerdown');
        move(65);
        advance(180);
        assert(window.sent.type === 'previewOnboardEq' && window.sent.value.low === 65, 'A pause did not preview the curve');
        pointer('pointercancel');
        renderEq();
        advance(250);
        assert(window.curves.length === 3 && window.sent.type === 'setOnboardEq' && window.sent.value.low === 80,
          'An interrupted preview was left on the device');
        pointer('pointerdown');
        move(87);
        connect(102, 38);
        move(94);
        pointer('pointerup');
        bass.dispatchEvent(new Event('change'));
        advance(500);
        assert(window.curves.length === 3 && bass.valueAsNumber === 38, 'An old drag changed the new connection');
        move(39);
        bass.dispatchEvent(new Event('change'));
        advance(250);
        assert(window.curves.length === 4 && window.sent.connectionId === 102 && window.sent.value.low === 39,
          'The first edit after reconnect did not reach the new connection');
        window.setTimeout = set;
        window.clearTimeout = clear;
        report.textContent = 'Sound output and equalizer regressions passed';
      } catch (err) {
        report.textContent = 'FAILED: ' + err.message;
        throw err;
      }
    `,
  },
  bundle: true,
  format: 'iife',
  write: false,
  loader: { '.ogg': 'binary', '.bin': 'binary' },
  plugins: [jsxDomPlugin({ i18nModule: join(ui, 'src/i18n.ts') })],
});
const directory = await mkdtemp(join(tmpdir(), 'parity-output-route-'));
const output = join(directory, 'index.html');
await writeFile(output, `<!doctype html><meta charset="utf-8"><title>Sound output regression</title>
<h1>Sound output regression pending</h1>
<script>window.curves = []; window.pairsidePreviewHost = {postMessage: message => {
  window.sent = message;
  if (message.type === 'previewOnboardEq' || message.type === 'setOnboardEq') window.curves.push(message);
}};</script>
<script>${result.outputFiles[0].text.replaceAll(/<\/script/gi, '<\\/script')}</script>`);
console.log(output);
