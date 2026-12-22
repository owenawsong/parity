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
      import { apply, dirty, store } from './src/state';
      import { createMicSetup } from './src/pages/micSetup';
      import { setLabels } from './src/i18n';
      import locale from '../src/WPods/locales/en-US.json';
      import './src/styles/index.css';
      const report = document.querySelector('h1');
      const assert = (value, message) => { if (!value) throw new Error(message); };
      const setup = { type: 'micSetup', watchRequest: 8, targetId: 'pair', callsId: 'default',
        sources: [{ id: 'default', name: 'Windows mic' }], targetDb: -24, capturedMs: 0 };
      const signal = { type: 'micSignal', watchRequest: 8, callsDb: -12, targetDb: null, capturedMs: 250 };
      try {
        store.windowVisible = true;
        store.micWatchRequest = 8;
        apply(signal);
        assert(!dirty.size, 'Levels ran before the device snapshot');
        apply(setup);
        assert(dirty.has('micSetup'), 'The first snapshot failed to render');
        dirty.clear();
        apply({ ...signal, watchRequest: 7 });
        assert(!dirty.size && store.micSetup.targetDb === -24, 'A stale watcher changed the level');
        apply(signal);
        assert(dirty.size === 1 && dirty.has('micSignal'), 'Meter traffic invalidated the whole microphone page');
        assert(store.micSetup.targetDb === null && store.micSetup.capturedMs === 250, 'Silence or timing was lost');
        assert(store.micSetup.sources === setup.sources, 'Meter traffic rebuilt the microphone sources');
        dirty.clear();
        apply({ ...setup });
        apply(signal);
        assert(dirty.size === 1 && dirty.has('micSetup'), 'Same-frame updates should use the complete render');
        dirty.clear();
        store.windowVisible = false;
        apply({ ...signal, callsDb: -4 });
        assert(!dirty.size && store.micSetup.callsDb === -12, 'A hidden meter received a new reading');
        store.state = {};
        apply({ type: 'heartRate', heartRate: 'reading', heartRateBpm: 70 });
        assert(!dirty.size, 'Raw heart-rate telemetry invalidated unrelated settings');
        setLabels(locale.labels, 'en-US', false, () => {});
        const page = createMicSetup({ go() {}, update() {} });
        document.body.append(page.el);
        page.el.style.width = '280px';
        page.enter();
        store.windowVisible = true;
        page.sections.micSetup();
        const section = page.el.querySelector('.wp-mic-call-routes');
        const summary = section.querySelector('.wp-mic-route-summary');
        const details = section.querySelector('details.wp-tool-details');
        const selectMic = summary.querySelector('.wp-mic-switch');
        const testCalls = summary.querySelector('.wp-mic-call-input button');
        const source = page.el.querySelector('.wp-mic-source-picker select');
        const card = page.el.querySelector('.wp-mic-audition');
        const record = card.querySelector('.wp-mic-check__actions button:last-child');
        const play = card.querySelector('.wp-mic-replay');
        const stop = card.querySelector('.wp-mic-stop');
        const recovery = page.el.querySelector('.wp-mic-stereo');
        const read = node => node.textContent.replaceAll('\u00ad', '');
        assert(!details.open && selectMic.hidden && read(summary).includes('Checking'), 'Loading showed a change or expanded diagnostics');
        const routes = { ...setup, watchRequest: store.micWatchRequest, input: 'Studio input', callsInput: 'Webcam microphone',
          target: 'Headset (A2DP, AirPods)', output: 'USB DAC', callsOutput: 'Conference speaker', activeInputs: [{ app: 'Meeting', input: 'USB headset' }] };
        const show = patch => { apply({ ...routes, ...patch }); page.sections.micSetup(); };
        show({});
        assert([...summary.querySelectorAll('dd')].map(node => read(node.querySelector('bdi') ?? node)).join('|') === 'Webcam microphone|Conference speaker|USB DAC',
          'The primary view confused media, communications or capture endpoints');
        assert(!selectMic.hidden && !selectMic.disabled && !read(summary).includes('USB headset'), 'App diagnostics leaked into default route');
        const beforeSelect = window.commands.length;
        assert(!testCalls.hidden && !testCalls.disabled && recovery.hidden, 'Missing test shortcut or premature recovery hint');
        testCalls.click();
        assert(window.commands.length === beforeSelect + 1 && window.sent.type === 'setMicMeterSource' &&
          window.sent.request === store.micWatchRequest && window.sent.name === 'calls' &&
          source.value === 'calls' && document.activeElement === record,
          'Testing the call mic must only change the visible meter and focus Record');
        record.click();
        assert(window.sent.type === 'recordMicCheck' && window.sent.name === 'calls' && window.sent.id === 'default',
          'The test did not open the actual communications default');
        const request = window.sent.request;
        record.click();
        assert(window.sent.type === 'finishMicCheck' && window.sent.request === request, 'Stop did not finish the correct sample');
        const finish = window.sent;
        apply({ type: 'micCheck', request, status: 'recording' });
        record.click();
        assert(window.sent === finish && store.micCheck.status === 'finishing', 'A late capture report re-enabled Stop');
        const ready = (request, endpoint) => {
          apply({ type: 'micCheck', request, endpoint, status: 'ready', durationMs: 2000, sample: true });
          page.sections.micSetup();
        };
        ready(request, 'default');
        assert(window.sent === finish && recovery.hidden && !play.hidden, 'A PC sample started playback or showed AirPods advice');
        source.value = 'airpods';
        source.dispatchEvent(new Event('change'));
        assert(!testCalls.hidden && read(card).includes('Recorded with Windows call input'), 'Switching input lost sample provenance');
        record.click();
        assert(testCalls.disabled && selectMic.disabled && window.sent.id === 'pair', 'Changing routes during capture was allowed');
        const airPods = window.sent.request;
        record.click();
        ready(airPods, 'pair');
        assert(!recovery.hidden && window.sent.type === 'finishMicCheck', 'Stopping should offer recovery without playing audio');
        recovery.querySelector('summary').click();
        assert(recovery.open && window.sent.type === 'finishMicCheck', 'Opening recovery changed playback');
        const channels = recovery.querySelector('.wp-mic-channels');
        channels.click();
        const test = window.sent;
        assert(test.name === 'channels' && test.request === airPods && !test.id && play.disabled && record.disabled &&
          read(channels) === 'Stop check', 'Stereo check was not isolated from sample recording and replay');
        channels.click();
        assert(window.sent.name === 'pause' && window.sent.value > test.value && !play.disabled && !record.disabled,
          'Stop check did not release the microphone tools');
        const complete = (revision, failed) => {
          apply({ type: 'micSamplePlayback', request: airPods, revision, playing: false, positionMs: 0, failed });
          page.sections.micSample();
        };
        channels.click();
        complete(test.value, false);
        assert(read(channels) === 'Stop check', 'An old callback stopped a newer stereo check');
        complete(window.sent.value, true);
        assert(read(recovery).includes('couldn’t play') && !play.disabled, 'Unavailable stereo output was treated as success');
        channels.click();
        complete(window.sent.value, false);
        assert(read(recovery).includes('Did you hear both tones?') && !play.disabled, 'Playback was treated as proof both earbuds work');
        play.click();
        assert(channels.disabled, 'Stereo check could overlap sample replay');
        const playing = window.sent;
        assert(!stop.hidden && playing.type === 'setMicSamplePlayback' && playing.name === 'play', 'Replay lacks a stop action');
        stop.click();
        const stopped = window.sent;
        assert(stopped.name === 'pause' && stopped.positionMs === 0 && stopped.value > playing.value && document.activeElement === play,
          'Stopping replay did not rewind or return focus');
        apply({ type: 'micSamplePlayback', request: airPods, revision: playing.value, playing: true, positionMs: 600 });
        page.sections.micSample();
        assert(stop.hidden && read(play) === 'Play sample', 'A stale playback update resurrected the stopped sample');
        play.click();
        show({ output: 'Built-in speakers' });
        assert(window.sent.name === 'pause' && !play.disabled && read(card).includes('output changed'),
          'Changing the default speakers did not pause the sample');
        const paused = window.sent;
        show({});
        assert(window.sent === paused, 'Restoring a route resumed private playback without permission');
        play.click();
        testCalls.click();
        assert(window.commands.at(-2)?.type === 'setMicSamplePlayback' && window.commands.at(-2)?.name === 'pause' &&
          window.sent.type === 'setMicMeterSource' && window.sent.name === 'calls' && stop.hidden,
          'Changing the test input must pause private audio before switching the meter');
        source.value = 'airpods';
        source.dispatchEvent(new Event('change'));
        show({ canMonitor: true });
        play.click();
        page.el.querySelector('.wp-listen-card button').click();
        assert(stop.hidden && window.sent.type === 'startListenMonitor', 'Monitoring overlapped replay');
        selectMic.click();
        assert(window.sent.type === 'useAirPodsForCalls' && window.sent.id === 'pair', 'Wrong target for changing the call mic');
        details.querySelector('summary').click();
        assert(details.open && [...details.querySelectorAll('dd')].map(read).join('|') ===
          'Headset (A2DP, AirPods)|Studio input|Webcam microphone|USB DAC|Conference speaker|USB headset', 'Disclosure lost exact endpoints');
        assert(read(details).includes('Meeting'), 'Missing app diagnostic');
        show({ callsInput: 'Microphone-' + 'X'.repeat(105), callsOutput: 'Speaker-' + 'Y'.repeat(105) });
        assert(section.scrollWidth <= section.clientWidth && summary.scrollWidth <= summary.clientWidth, 'Long names overflow at 280px');
        assert(details.open, 'Route refresh closed diagnostics');
        show({ settingDefault: true });
        assert(selectMic.disabled, 'Repeated endpoint change allowed while switching');
        show({ routeError: 'failed' });
        selectMic.click();
        assert(window.sent.type === 'openSoundSettings' && read(summary).includes('couldn’t switch'), 'Failed switch lost its Windows settings fallback');
        show({ callsId: 'pair', callsInput: routes.target, callsOutput: 'USB DAC', activeInputs: [] });
        assert(selectMic.hidden && testCalls.hidden && summary.querySelector('dl > div:last-child').hidden && details.querySelector('.wp-mic-use').hidden,
          'Matching defaults or an idle app list left redundant content');
        const picker = summary.querySelector('.wp-call-choice');
        assert(!picker.hidden && !picker.open, 'External call input is missing or cluttering the summary');
        picker.querySelector('summary').click();
        picker.querySelector('button').click();
        assert(window.sent.type === 'chooseCallsInput' && window.sent.id === 'default' && window.sent.name === 'pair' &&
          window.sent.request === store.micWatchRequest, 'A call input request lost its expected route');
        show({ undoInput: 'pair' });
        const undo = summary.querySelector('.wp-mic-call-actions > button:last-child');
        assert(!undo.hidden && selectMic.hidden, 'Undo missing or duplicated by an equivalent action');
        undo.click();
        assert(window.sent.type === 'undoCallsInput' && window.sent.name === 'default' && window.sent.id === 'pair',
          'Undo could affect a different call default');
        show({ callsId: 'webcam', sources: [{ id: 'mic', name: 'External-' + 'W'.repeat(100) }] });
        assert(undo.hidden, 'A superseding choice did not invalidate undo');
        picker.open = true;
        assert(section.scrollWidth <= section.clientWidth, 'External mic selector escaped the panel');
        show({ target: null, targetId: null, callsInput: null, callsId: null, callsOutput: null, output: null });
        assert(selectMic.hidden && testCalls.hidden && read(summary.querySelector('dd bdi')) === 'No default device', 'Missing devices exposed a stale route');
        details.querySelector('summary').click();
        show({});
        report.textContent = 'Microphone signals, call routes and narrow layout passed';
      } catch (error) {
        report.textContent = 'Failed: ' + error.message;
      }
    `,
  },
  bundle: true,
  write: false,
  outdir: 'out',
  plugins: [jsxDomPlugin({ i18nModule: join(ui, 'src/i18n.ts') })],
});

const dir = await mkdtemp(join(tmpdir(), 'parity-mic-signals-'));
const html = join(dir, 'index.html');
await writeFile(html, '<!doctype html><meta charset="utf-8"><title>Microphone setup regression</title><link rel="stylesheet" href="app.css"><h1>Running</h1><script>window.commands = []; window.pairsidePreviewHost = {postMessage: message => { window.commands.push(message); window.sent = message; }};</script><script src="test.js"></script>');
await writeFile(join(dir, 'test.js'), result.outputFiles.find(file => file.path.endsWith('.js')).text);
await writeFile(join(dir, 'app.css'), result.outputFiles.find(file => file.path.endsWith('.css')).text);
console.log(html);
