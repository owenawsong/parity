import { createSamplePlayer } from '../components/samplePlayer';
import { createSegmented } from '../components/segmented';
import { createSwitch } from '../components/common';
import { setAttr, setClass, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { t } from '../i18n';
import { Icon, Spinner } from '../icons';
import { capsOf, current, effectiveMode, live, store } from '../state';
import type { MicCheck, MicMode, MicSide } from '../protocol';
import { enhancementName } from './enhancement';
import { createProcessingModels } from './micModes';
import type { Ctx, Page } from './page';

let micCheckRequest = 0;
let micWatchSequence = 0;

// Use the device's dBFS scale for both live and recorded peaks. Empty intervals
// stay blank. A reported reading at the floor gets a small baseline tick.
const levelFraction = (db: number) => Math.max(0, Math.min(1, (db + 60) / 60));
const peakHeight = (db: number) => Math.max(2, 56 * levelFraction(db)) + 'px';
const clock = (ms: number, tenths = false) => {
  const seconds = Math.floor(ms / 1000);
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}` +
    (tenths ? '.' + Math.floor(ms % 1000 / 100) : '');
};

export const createMicSetup = (ctx: Ctx): Page => {
  let pageActive = false;
  let input!: HTMLSpanElement;
  let calls!: HTMLSpanElement;
  let output!: HTMLSpanElement;
  let callsOutput!: HTMLSpanElement;
  let micUse!: HTMLElement;
  let micUseList!: HTMLDListElement;
  let sourceChoice!: HTMLSelectElement;
  let sourceSelector!: HTMLLabelElement;
  let airpodsChoice!: HTMLOptionElement;
  let callsChoice!: HTMLOptionElement;
  let renderedUses = '';
  let musicRow!: HTMLDivElement;
  let musicLabel!: HTMLLabelElement;
  let sharing!: HTMLSpanElement;
  let pauseForTest = false;
  const pauseMusic = createSwitch('micPauseLabel', enabled => { pauseForTest = enabled; });
  pauseMusic.input.id = 'micPauseSwitch';
  pauseMusic.input.setAttribute('aria-describedby', 'micPauseHint');
  let callMicName!: HTMLElement, callSpeakerName!: HTMLElement, mediaName!: HTMLElement;
  let mediaRow!: HTMLDivElement;
  let signalGroup!: HTMLDivElement;
  let scope!: HTMLDivElement;
  let signalLabel!: HTMLSpanElement;
  let switchInput!: HTMLButtonElement;
  let otherMic!: HTMLDetailsElement, micPicker!: HTMLSelectElement, applyMic!: HTMLButtonElement;
  let undoMic!: HTMLButtonElement, callChoices = '';
  const changeCallMic = (type: 'useAirPodsForCalls' | 'chooseCallsInput' | 'undoCallsInput', endpoint?: string | null) => {
    const setup = store.micSetup;
    if (!setup || !endpoint || setup.settingDefault || !store.micWatchRequest) return;
    post({ type, id: endpoint, name: setup.callsId, request: store.micWatchRequest });
  };
  let testCalls!: HTMLButtonElement;
  let testingCalls!: HTMLSpanElement;
  let sourceHint!: HTMLParagraphElement;
  let stereoHelp!: HTMLDetailsElement;
  let channelRow!: HTMLDivElement;
  let channelButton!: HTMLButtonElement;
  let channelHint!: HTMLParagraphElement;
  let channelRevision = 0;
  let channelState: 'idle' | 'playing' | 'done' | 'failed' = 'idle';
  let latencyTip!: HTMLDivElement;
  let routeHint!: HTMLParagraphElement;
  let sourceRole: 'airpods' | 'calls' = 'airpods';
  let targetName!: HTMLElement;
  let sourceName!: HTMLElement;
  let elapsed!: HTMLSpanElement, sampleLength!: HTMLSpanElement, positionLabel!: HTMLSpanElement;
  let capturePlot!: HTMLDivElement, historyStart!: HTMLSpanElement, historyEnd!: HTMLSpanElement;
  let meterScale!: HTMLDivElement;
  let peakText!: HTMLSpanElement;
  let privacy!: HTMLButtonElement;
  let playbackOutput!: HTMLParagraphElement;
  let sampleOutputRow!: HTMLLabelElement;
  let sampleOutput!: HTMLSelectElement;
  let sampleEndpoint = '';
  let sampleOutputKey = '';
  const testRole = (): 'airpods' | 'calls' => {
    const setup = store.micSetup;
    return setup?.callsId && setup.callsId !== setup.targetId && (!setup.targetId || sourceRole === 'calls') ? 'calls' : 'airpods';
  };
  const sourceId = () => {
    const setup = store.micSetup;
    return testRole() === 'airpods' ? setup?.targetId : setup?.callsId;
  };
  let fixInput!: HTMLButtonElement;
  let listenSection!: HTMLDetailsElement;
  let optionsSection!: HTMLElement;
  let volumeValue!: HTMLSpanElement;
  let peakMark!: HTMLElement, peakLabel!: HTMLButtonElement;
  let peakScope = '', peakDb = -60;
  const clearPeak = () => {
    peakDb = -60;
    setHidden(peakMark, true);
    setHidden(peakLabel, true);
  };
  let value!: HTMLSpanElement;
  let checkCard!: HTMLElement;
  let checkWave!: HTMLDivElement;
  let playedWave!: HTMLDivElement;
  let checkStatus!: HTMLParagraphElement;
  let record!: HTMLButtonElement;
  let models!: HTMLDetailsElement;
  const processingModels = createProcessingModels(ctx);
  let play!: HTMLButtonElement;
  let playLabel!: HTMLSpanElement;
  let stop!: HTMLButtonElement;
  let monitorSource!: HTMLSelectElement;
  let monitorLevel!: HTMLInputElement;
  let monitorButton!: HTMLButtonElement;
  let monitorStatus!: HTMLParagraphElement;
  let monitorIndicator!: HTMLSpanElement;
  let listenMeterGroup!: HTMLDivElement;
  let listenMeter!: HTMLDivElement;
  let listenMeterValue!: HTMLSpanElement;
  const listenSegments = Array.from({ length: 24 }, () => document.createElement('i'));
  let volumeTimer: number | undefined;
  const cancelVolume = () => { window.clearTimeout(volumeTimer); volumeTimer = undefined; };
  const sendVolume = () => {
    cancelVolume();
    const source = store.micSetup?.monitoring;
    if (source) post({ type: 'setListenVolume', id: source, value: monitorLevel.valueAsNumber });
  };
  let sourcesKey: string | null = null;
  let seek!: HTMLInputElement;
  let playhead!: HTMLSpanElement;
  let samplePlot!: HTMLDivElement;
  let sampleSummary!: HTMLSpanElement;
  let samplePeak!: HTMLSpanElement;
  let sampleSource!: HTMLParagraphElement;
  let recordedInput: { request: number; name: string; airPods: boolean } | null = null;
  let captureAnnouncement!: HTMLSpanElement;
  let playbackError = false;
  let outputChanged = false;
  let defaultOutput: string | null = null;
  let nativeRequest = 0;
  let nativeRevision = 0;
  let nativePosition = 0;
  let nativePlaying = false;
  let nativeSeeking = false;
  let nativeFrame = 0;
  let nativeReportAt = 0;
  let nativeReportPosition = 0;
  let pendingReplay = 0;
  let preparing = false;
  let preparingLabel!: HTMLSpanElement;
  const clearPreparation = (): void => {
    clearTimeout(pendingReplay);
    pendingReplay = 0;
    preparing = false;
    setHidden(preparingLabel, true);
  };
  let drawnEnvelope: number[] | undefined;
  // Group the existing ~125 ms Windows reports by capture time. No timer,
  // media stream or additional access to the microphone is required.
  const bucketMs = 250;
  const history = Array.from({ length: 32 }, () => document.createElement('i'));
  let lastBucket = -1;
  let bucketPeak = -Infinity;
  const clearHistory = () => {
    lastBucket = -1;
    bucketPeak = -Infinity;
    for (const bar of history) bar.style.removeProperty('height');
  };
  const showHistory = (ms: number, db: number | null) => {
    const bucket = Math.max(0, Math.ceil(ms / bucketMs) - 1);
    if (bucket < lastBucket) clearHistory();
    if (bucket !== lastBucket) {
      const advance = Math.min(history.length, Math.max(0, bucket - history.length + 1) -
        Math.max(0, lastBucket - history.length + 1));
      for (const bar of history.splice(0, advance)) {
        bar.style.removeProperty('height');
        history.push(bar);
        capturePlot.append(bar);
      }
      bucketPeak = -Infinity;
      lastBucket = bucket;
      const start = Math.max(0, bucket - history.length + 1) * bucketMs;
      setText(historyStart, clock(start, true));
      setText(historyEnd, clock(start + history.length * bucketMs, true));
    }
    if (ms > 0 && db != null && db > bucketPeak) {
      bucketPeak = db;
      history[Math.min(bucket, history.length - 1)].style.height = peakHeight(db);
    }
  };
  const setEnvelope = (envelope?: number[]) => {
    if (drawnEnvelope === envelope) return;
    drawnEnvelope = envelope;
    const bars = (envelope ?? []).map(db => {
      const bar = document.createElement('i');
      bar.style.height = peakHeight(db);
      return bar;
    });
    checkWave.replaceChildren(...bars);
    playedWave.replaceChildren(...bars.map(bar => bar.cloneNode()));
  };
  let inputFill!: HTMLSpanElement;
  const paintPlayback = (fraction: number, seconds: number, playing: boolean) => {
    const step = String(Math.round(fraction * 1000));
    if (!nativeSeeking && seek.value !== step) seek.value = step;
    const tenths = Math.floor(seconds * 10);
    setAttr(seek, 'aria-valuetext', t('mic.sampleTime', { seconds: (tenths / 10).toFixed(1) }));
    setText(positionLabel, clock(tenths * 100, true));
    playhead.style.transform = `translate3d(${fraction * 100}%, 0, 0)`;
    playedWave.style.clipPath = `inset(0 ${100 - fraction * 100}% 0 0)`;
    setText(playLabel, t(preparing ? 'home.cancel' : playing ? 'mic.pauseSample' : 'mic.playSample'));
    setClass(play, 'is-playing', playing && !preparing);
    setClass(play, 'is-preparing', preparing);
    setHidden(stop, preparing || !playing);
    setDisabled(channelButton, playing || !!store.micSetup?.monitoring || !!store.micSetup?.settingDefault);
  };
  const player = createSamplePlayer(paintPlayback, () => {
    playbackError = true;
    render();
  });
  const hasSample = (check: MicCheck | null) => !!(check?.sample || check?.wave);
  const paintNative = (duration = store.micCheck?.durationMs ?? 0): void => {
    paintPlayback(duration ? nativePosition / duration : 0, nativePosition / 1000, nativePlaying);
  };
  const stopNativeClock = (): void => {
    clearPreparation();
    cancelAnimationFrame(nativeFrame);
    nativeFrame = nativeReportAt = 0;
  };
  const tickNative = (now: number): void => {
    nativeFrame = 0;
    if (!pageActive || !nativePlaying || nativeSeeking || !nativeReportAt) return;
    const duration = store.micCheck?.durationMs ?? 0;
    const elapsed = Math.max(0, Math.min(250, now - nativeReportAt));
    const position = Math.min(duration, Math.max(nativePosition, nativeReportPosition + elapsed));
    if (position !== nativePosition) {
      nativePosition = position;
      paintNative(duration);
    }
    if (position < duration && elapsed < 250) nativeFrame = requestAnimationFrame(tickNative);
  };
  const setNativePlayback = (playing: boolean, position: number): void => {
    if (!nativeRequest) return;
    stopNativeClock();
    nativePlaying = playing;
    nativePosition = Math.round(position);
    nativeSeeking = false;
    post({ type: 'setMicSamplePlayback', request: nativeRequest, value: ++nativeRevision,
      name: playing ? 'play' : 'pause', positionMs: nativePosition, id: playing && sampleEndpoint ? sampleEndpoint : undefined });
    // Fast starts go straight to playback. A slower Bluetooth handoff remains
    // cancellable without pretending the playhead is already moving.
    if (playing) pendingReplay = window.setTimeout(() => {
      if (!pageActive || !nativePlaying || nativeReportAt) return;
      preparing = true;
      setHidden(preparingLabel, false);
      paintNative();
    }, 180);
    paintNative();
  };
  const pauseReplay = (): void => {
    if (nativePlaying) setNativePlayback(false, nativePosition);
    if (player.playing) player.pause();
  };
  const scrub = () => {
    const fraction = seek.valueAsNumber / 1000;
    if (!nativeRequest) { player.seek(fraction); return; }
    nativeSeeking = true;
    nativePosition = (store.micCheck?.durationMs ?? 0) * fraction;
    paintNative();
  };
  const commitScrub = () => {
    if (nativeRequest && nativeSeeking) setNativePlayback(nativePlaying, nativePosition);
  };
  const stepSample = (event: KeyboardEvent) => {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    // One tenth of a second, or a full second with Shift. Even a very
    // short clip still has at least ten distinct keyboard positions.
    const duration = store.micCheck?.durationMs || 1000;
    const ms = event.shiftKey ? 1000 : 100;
    const step = Math.max(1, Math.min(100, Math.round(1000 * ms / duration)));
    seek.valueAsNumber += event.key === 'ArrowRight' ? step : -step;
    scrub();
    commitScrub();
  };
  const selectSource = (role: 'airpods' | 'calls'): void => {
    pauseReplay();
    sourceRole = role;
    post({ type: 'setMicMeterSource', request: store.micWatchRequest, name: role });
    // An error belongs to the previous input. Keep any actual sample until it is replaced.
    if (!hasSample(store.micCheck)) store.micCheck = null;
    render();
  };
  const renderNativePlayback = (): void => {
    const progress = store.micSamplePlayback;
    if (!pageActive || !progress || progress.request !== nativeRequest || progress.revision !== nativeRevision) return;
    if (channelRevision === nativeRevision && channelRevision !== 0) {
      if (!progress.playing && channelState === 'playing') {
        channelState = progress.failed ? 'failed' : 'done';
        render();
      }
      return;
    }
    nativePlaying = progress.playing;
    if (pendingReplay) {
      clearPreparation();
      paintNative();
    }
    if (!nativeSeeking) {
      if (progress.playing) {
        if (!nativeReportAt) nativePosition = progress.positionMs;
        nativeReportPosition = progress.positionMs;
        nativeReportAt = performance.now();
        if (!nativeFrame) nativeFrame = requestAnimationFrame(tickNative);
      } else {
        stopNativeClock();
        nativePosition = progress.positionMs;
        paintNative();
      }
    }
    if (progress.failed) {
      playbackError = true;
      render();
    }
  };

  let settingsMode!: HTMLDivElement;
  let settingsSide!: HTMLLabelElement;
  let modeBusy!: HTMLElement;
  let enhancement!: HTMLButtonElement;
  let enhancementValue!: HTMLElement;
  const modes = ['standard', 'voiceIsolation', 'wideSpectrum'] as const;
  const modeChoice = createSegmented<MicMode>({
    name: 'micMode', legend: 'mic.mode',
    items: modes.map(value => ({ value, label: `mic.${value}` as const })),
    onChange: value => {
      const device = current();
      if (!device) return;
      device.host.micMode = value;
      post({ type: 'setHostSetting', id: device.id, name: 'micMode', value });
      ctx.update('mic');
    },
  });
  let sideChoice!: HTMLSelectElement;
  const renderSettings = () => {
    const device = current();
    const state = device && live(device);
    setText(enhancementValue, enhancementName(store.micConfig.enhancement));
    const stereoMic = !!device && device.stereoMicSupported !== false;
    const hasMicSide = !!device && capsOf(device).has('micSide');
    setHidden(optionsSection, !stereoMic && !hasMicSide);
    setHidden(settingsMode, !stereoMic || store.micEnabled.size < 2);
    setHidden(enhancement, !stereoMic);
    setHidden(models, !stereoMic);
    if (stereoMic && models.open) processingModels.render();
    setHidden(settingsSide, !hasMicSide);
    if (!device) return;
    for (const mode of modes) modeChoice.showItem(mode, store.micEnabled.has(mode));
    modeChoice.lock(!state);
    modeChoice.set(effectiveMode(device.host.micMode));
    const loading = !!state && store.micLoading.mode !== null;
    setClass(modeBusy, 'is-busy', loading);
    setAttr(modeChoice.el, 'aria-busy', loading ? 'true' : null);
    sideChoice.disabled = !state?.ready;
    const side = (state ? state.micSide : device.saved.micSide) ?? 'automatic';
    if (sideChoice.value !== side) sideChoice.value = side;
  };

  const el = (
    <div class="wp-page wp-preferences wp-preferences--stack wp-mic-setup wp-audio-workspace">
      <section class="wp-mic-check" ref={checkCard} l:aria-label="mic.check">
        <div class="wp-mic-panel wp-mic-audition">
          <div class="wp-mic-test-head">
            <div class="wp-mic-source__name">
              <h2 id="micCheckTitle" class="wp-sr" l:text="mic.sourceLabel" />
              <span id="micSelectedInput" ref={sourceName} />
              <span class="wp-mic-sharing" ref={sharing} hidden />
            </div>
            <label class="wp-mic-source-picker" ref={sourceSelector} hidden>
              <span class="wp-sr" l:text="mic.testSource" />
              <select ref={sourceChoice} aria-describedby="micSelectedInput micTestHint"
                onchange={() => selectSource(sourceChoice.value === 'calls' ? 'calls' : 'airpods')}>
                <button type="button" class="wp-mic-change" aria-hidden="true" l:text="mic.chooseInput" />
                <option value="airpods" ref={airpodsChoice} l:text="mic.testAirPods" />
                <option value="calls" ref={callsChoice} l:text="mic.testDefault" />
              </select>
            </label>
          </div>
          <p class="wp-mic-test-hint" id="micTestHint" ref={sourceHint} l:text="mic.sourceHint" hidden />
          <div class="wp-mic-scope" ref={scope}>
            <div class="wp-mic-check__meter" role="meter" aria-labelledby="micSignalTitle"
              aria-valuemin="-60" aria-valuemax="0" ref={signalGroup}>
              <div class="wp-signal__label"><span id="micSignalTitle" ref={signalLabel} /><span ref={value} /></div>
              <div ref={meterScale} class="wp-mic-scale">
                <div class="wp-mic-level-track"><span aria-hidden="true" ref={inputFill} />
                  <i class="wp-input-peak" aria-hidden="true" hidden ref={peakMark} /></div>
                <div class="wp-input-ruler" aria-hidden="true">
                  <span>−60</span><span>−48</span><span>−36</span><span>−24</span><span>−12</span><span>0</span>
                </div>
              </div>
              <div class="wp-mic-history" aria-hidden="true">
                <div class="wp-mic-bars" ref={capturePlot} />
                <div class="wp-scope-time"><span ref={historyStart} /><span ref={historyEnd} /></div>
              </div>
            </div>
            <div class="wp-mic-sample" ref={samplePlot} hidden>
              <div class="wp-signal__label">
                <span class="wp-mic-sample-summary" ref={sampleSummary} />
                <span ref={positionLabel} aria-hidden="true" />
              </div>
              <div class="wp-sample-plot is-playable">
                <div class="wp-mic-bars" aria-hidden="true" ref={checkWave} />
                <div class="wp-mic-bars wp-mic-played" aria-hidden="true" ref={playedWave} />
                <span class="wp-sample-playhead" ref={playhead} hidden aria-hidden="true" />
                <input class="wp-sample-seek" type="range" min="0" max="1000" step="1" value="0" hidden
                  l:aria-label="mic.seekSample" ref={seek} oninput={scrub} onkeydown={stepSample} onchange={commitScrub} />
              </div>
              <div class="wp-scope-time" aria-hidden="true"><span>0:00.0</span><span ref={sampleLength} /></div>
            </div>
          </div>
          <p class="wp-mic-recorded-with" ref={sampleSource} hidden />
          <div class="wp-mic-transport">
            <div class="wp-mic-transport__status">
              <button type="button" class="wp-input-peak-reset wp-focusable" hidden ref={peakLabel}
                onclick={clearPeak}><span ref={peakText} /><Icon name="cycle" /></button>
              <span class="wp-mic-recording-time" ref={elapsed} aria-hidden="true" hidden />
              <span class="wp-mic-sample-peak" ref={samplePeak} hidden />
              <span role="status" ref={preparingLabel} l:text="mic.preparingSample" hidden />
              <span class="wp-sr" role="status" ref={captureAnnouncement} />
            </div>
            <div class="wp-mic-check__actions">
              <button class="wp-mic-link wp-focusable wp-mic-stop" ref={stop} type="button" l:aria-label="mic.stopSample" hidden onclick={() => {
                if (nativeRequest) setNativePlayback(false, 0);
                else { player.pause(); player.seek(0); }
                play.focus();
              }} />
              <button type="button" class="wp-btn wp-btn--primary wp-mic-replay" ref={play} onclick={() => {
                playbackError = false;
                outputChanged = false;
                render();
                if (nativeRequest) {
                  const duration = store.micCheck?.durationMs ?? 0;
                  setNativePlayback(!nativePlaying, !nativePlaying && nativePosition >= duration ? 0 : nativePosition);
                } else void player.toggle();
              }} hidden><Icon name="play" /><Icon name="pause" /><span ref={playLabel} /></button>
              <button type="button" class="wp-btn wp-btn--primary" ref={record} aria-describedby="micSelectedInput micSamplePrivacy" onclick={() => {
                const check = store.micCheck;
                if (check?.status === 'finishing') return;
                if (check?.status === 'recording') {
                  store.micCheck = { ...check, status: 'finishing' };
                  render();
                  post({ type: 'finishMicCheck', request: check.request });
                  return;
                }
                const id = sourceId();
                if (!id) return;
                pauseReplay();
                player.setSample(undefined);
                playbackError = false;
                outputChanged = false;
                const request = ++micCheckRequest;
                clearHistory();
                // A fresh test can start before the next Windows meter update.
                // Don't seed its display with the previous recording's tail.
                if (store.micSetup) {
                  store.micSetup.capturedMs = 0;
                  store.micSetup.captureDb = null;
                }
                recordedInput = { request, name: sourceName.textContent ?? '', airPods: testRole() === 'airpods' };
                store.micCheck = { status: 'recording', request, endpoint: id };
                render();
                post({ type: 'recordMicCheck', id, name: testRole(), request,
                  trackId: pauseForTest && !musicRow.hidden && store.nowPlaying?.playing ? store.nowPlaying.trackId : undefined });
              }} />
            </div>
          </div>
          <div class="wp-mic-music" ref={musicRow} hidden>
            <div>
              <label id="micPauseLabel" ref={musicLabel} l:text="mic.pauseMusic" />
              <span id="micPauseHint" class="wp-sr" l:text="mic.pauseHint" />
            </div>
            {pauseMusic.el}
          </div>
          <label class="wp-mic-sample-output" ref={sampleOutputRow} hidden>
            <span l:text="mic.sampleOutput" />
            <select ref={sampleOutput} onchange={() => {
              pauseReplay();
              sampleEndpoint = sampleOutput.value;
              playbackError = false;
              outputChanged = false;
              render();
            }} />
          </label>
          <p class="wp-row__desc" ref={playbackOutput} hidden />
          <div class="wp-mic-sample-footer">
            <p class="wp-mic-check__status" role="status" ref={checkStatus} />
            <button class="wp-mic-link wp-focusable" ref={fixInput} type="button" l:text="mic.openSound"
              onclick={() => post({ type: 'openSoundSettings' })} hidden />
            <button class="wp-mic-link wp-focusable" ref={privacy} type="button" l:text="mic.privacy"
              onclick={() => post({ type: 'openMicrophonePrivacy' })} hidden />
          </div>
        </div>
        <p class="wp-mic-privacy" id="micSamplePrivacy" l:text="mic.samplePrivacy" />
        <details class="wp-tool-details wp-mic-stereo" ref={stereoHelp} hidden ontoggle={() => {
          if (!stereoHelp.open && channelState === 'playing') channelButton.click();
        }}>
          <summary><Icon name="sound" /><span l:text="mic.stereoHelp" /><Icon name="chevron-down" /></summary>
          <div class="wp-tool-details__body">
            <div ref={channelRow} hidden>
              <p class="wp-row__desc" role="status" ref={channelHint} id="micChannelHint" />
              <button class="wp-btn wp-btn--subtle wp-mic-channels" ref={channelButton} type="button"
                aria-describedby="micChannelHint" onclick={() => {
                  if (!pageActive || !nativeRequest) return;
                  const stopCheck = channelState === 'playing';
                  channelState = stopCheck ? 'idle' : 'playing';
                  channelRevision = ++nativeRevision;
                  post({ type: 'setMicSamplePlayback', request: nativeRequest, value: channelRevision,
                    name: stopCheck ? 'pause' : 'channels', positionMs: 0 });
                  render();
                }} />
            </div>
            <p class="wp-row__desc" l:text="mic.stereoSteps" />
            <button class="wp-mic-link wp-focusable" type="button" l:text="mic.openSound"
              onclick={() => post({ type: 'openSoundSettings' })} />
            <div ref={latencyTip} hidden>
              <p class="wp-row__desc" l:text="mic.stereoWorkaround" />
              <button class="wp-mic-link wp-focusable" type="button" l:text="mic.reviewLatency"
                onclick={() => ctx.go('advanced', 'latencyMic')} />
            </div>
          </div>
        </details>
      </section>
      <section class="wp-group wp-mic-call-routes" aria-labelledby="micRoutesHeading">
        <h2 class="wp-group__title" id="micRoutesHeading" l:text="mic.windowsCalls" />
        <div class="wp-mic-tools">
          <div class="wp-mic-route-summary">
            <dl>
              <div>
                <dt l:text="mic.testDefault" />
                <dd class="wp-mic-call-input">
                  <bdi id="micCallName" ref={callMicName} />
                  <button class="wp-mic-link wp-focusable" type="button" ref={testCalls} l:text="mic.selectCalls"
                    aria-describedby="micCallName micTestHint" hidden onclick={() => {
                      selectSource('calls');
                      checkCard.scrollIntoView({ block: 'nearest' });
                      (record.disabled ? sourceChoice : record).focus({ preventScroll: true });
                    }} />
                  <span ref={testingCalls} hidden l:text="mic.callTestSelected" />
                </dd>
              </div>
              <div><dt l:text="mic.defaultCallOutput" /><dd ref={callSpeakerName} /></div>
              <div ref={mediaRow} hidden><dt l:text="mic.mediaOutput" /><dd ref={mediaName} /></div>
            </dl>
            <p class="wp-row__desc" role="status" ref={routeHint} hidden />
            <div class="wp-mic-call-actions">
              <button class="wp-mic-link wp-focusable wp-mic-switch" ref={switchInput} type="button" hidden onclick={() => {
                const setup = store.micSetup;
                if (setup?.targetId && setup.routeError !== 'failed')
                  changeCallMic('useAirPodsForCalls', setup.targetId);
                else post({ type: 'openSoundSettings' });
              }} />
              <button class="wp-mic-link wp-focusable" ref={undoMic} type="button" hidden
                onclick={() => changeCallMic('undoCallsInput', store.micSetup?.undoInput)} />
            </div>
            <details class="wp-call-choice" ref={otherMic} hidden>
              <summary><span l:text="mic.otherInput" /><Icon name="chevron-down" /></summary>
              <p id="callMicHelp" l:text="mic.otherInputHint" />
              <div>
                <select class="wp-choice" ref={micPicker} l:aria-label="mic.otherInput" aria-describedby="callMicHelp" />
                <button class="wp-btn wp-btn--secondary" type="button" ref={applyMic} l:text="mic.useInput"
                  onclick={() => changeCallMic('chooseCallsInput', micPicker.value)} />
              </div>
            </details>
          </div>
          <details class="wp-tool-details">
            <summary><Icon name="windows" /><span l:text="mic.deviceAndAppDetails" /><Icon name="chevron-down" /></summary>
            <div class="wp-tool-details__body">
              <div class="wp-row wp-row--stack wp-mic-routes">
                <dl>
                  <div><dt l:text="mic.airPodsSource" /><dd ref={targetName} /></div>
                  <div><dt l:text="mic.defaultInput" /><dd ref={input} /></div>
                  <div><dt l:text="mic.callsInput" /><dd ref={calls} /></div>
                  <div><dt l:text="mic.mediaOutput" /><dd ref={output} /></div>
                  <div><dt l:text="mic.callsOutput" /><dd ref={callsOutput} /></div>
                </dl>
                <section class="wp-mic-use" ref={micUse} hidden>
                  <h3 l:text="mic.activeWindowsInputs" />
                  <dl ref={micUseList} />
                </section>
              </div>
            </div>
          </details>
        </div>
      </section>
      <section class="wp-group wp-mic-options" ref={optionsSection} aria-labelledby="micOptionsHeading">
        <h2 class="wp-group__title" id="micOptionsHeading" l:text="mic.inputOptions" />
        <div class="wp-list">
          <div class="wp-input-setting" ref={settingsMode}>
            <div class="wp-row__head"><h3 l:text="mic.mode" /><span class="wp-busy" ref={modeBusy}><Spinner class="wp-spinner--sm" /></span></div>
            {modeChoice.el}
          </div>
          <label class="wp-row wp-mic-side" ref={settingsSide}>
            <span class="wp-row__title" l:text="mic.side" />
            <select ref={sideChoice} onchange={() => {
              const side = sideChoice.value as MicSide;
              if (store.state) store.state.micSide = side;
              post({ type: 'setMicSide', side });
            }}>
              <option value="automatic" l:text="mic.automatic" />
              <option value="left" l:text="mic.left" />
              <option value="right" l:text="mic.right" />
            </select>
          </label>
          <button class="wp-row wp-row--nav" type="button" ref={enhancement} onclick={() => ctx.go('enhancement')}>
            <span class="wp-row__lead"><Icon name="sound" /></span>
            <span class="wp-row__text"><span class="wp-row__title" l:text="mic.enhancement" /></span>
            <span class="wp-row__end"><span ref={enhancementValue} /><Icon name="chevron-right" /></span>
          </button>
        </div>
      </section>
      <section class="wp-group wp-mic-tools-group" aria-labelledby="micToolsHeading">
        <h2 id="micToolsHeading" class="wp-group__title" l:text="mic.tools" />
        <div class="wp-mic-tools wp-mic-listen wp-hairline-group">
          <details class="wp-tool-details" ref={models} ontoggle={() => {
            if (pageActive && models.open) processingModels.render();
          }}>
            <summary><Icon name="adjustments" /><span l:text="mic.modelsTitle" /><Icon name="chevron-down" /></summary>
            {processingModels.el}
          </details>
          <details class="wp-tool-details wp-monitor-tools" ref={listenSection}>
            <summary><Icon name="ear" /><span l:text="mic.listen" /><span class="wp-mic-current" ref={monitorIndicator} l:text="mic.monitorActive" hidden /><Icon name="chevron-down" /></summary>
            <div class="wp-list wp-listen-card">
              <p class="wp-row__desc" ref={monitorStatus} />
              <label class="wp-listen-card__field">
                <span l:text="mic.listenSource" />
                <select class="wp-listen-card__source" l:aria-label="mic.listenSource" ref={monitorSource}
                  onchange={() => render()} />
              </label>
              <div class="wp-mic-check__meter" hidden ref={listenMeterGroup}>
                <div class="wp-signal__label"><span id="listenSignalTitle" l:text="mic.listenSignal" /><span ref={listenMeterValue} /></div>
                <div class="wp-signal__track" role="meter" aria-labelledby="listenSignalTitle"
                  aria-valuemin="-60" aria-valuemax="0" ref={listenMeter} />
              </div>
              <div class="wp-listen-card__field">
                <div class="wp-listen-card__level"><span l:text="mic.listenVolume" /><span aria-hidden="true" ref={volumeValue} /></div>
                <div class="wp-slider">
                  <input type="range" min="0" max="50" value="25" class="wp-slider__input"
                    l:aria-label="mic.listenVolume" ref={monitorLevel} oninput={() => {
                      paintVolume();
                      if (store.micSetup?.monitoring && volumeTimer === undefined)
                        volumeTimer = window.setTimeout(sendVolume, 50);
                    }} onchange={sendVolume} />
                </div>
              </div>
              <button type="button" class="wp-btn wp-btn--secondary" ref={monitorButton} onclick={() => {
                cancelVolume();
                if (store.micSetup?.monitoring) post({ type: 'stopListenMonitor' });
                else if (monitorSource.value) {
                  pauseReplay();
                  post({ type: 'startListenMonitor', id: monitorSource.value, value: monitorLevel.valueAsNumber });
                }
              }} />
            </div>
          </details>
        </div>
      </section>
    </div>
  ) as HTMLDivElement;
  for (const endpoint of [callMicName, callSpeakerName, mediaName, targetName, input, calls, output, callsOutput]) endpoint.dir = 'auto';
  capturePlot.append(...history);
  listenMeter.append(...listenSegments);

  const paintVolume = () => {
    const level = monitorLevel.valueAsNumber;
    const label = level + '%';
    monitorLevel.style.setProperty('--v', `${level * 2}%`);
    setText(volumeValue, label);
    setAttr(monitorLevel, 'aria-valuetext', label);
  };
  paintVolume();

  const paintMeter = (db: number | null, reading: HTMLElement, track: HTMLElement, segments: HTMLElement[] | null, empty: string) => {
    const level = db ?? -60;
    const label = db === null ? empty : `${level} dBFS`;
    setText(reading, label);
    setAttr(track, 'aria-valuenow', String(level));
    setAttr(track, 'aria-valuetext', label);
    const fraction = levelFraction(level);
    if (segments) {
      const lit = Math.ceil(fraction * segments.length);
      segments.forEach((segment, i) => setClass(segment, 'is-lit', i < lit));
    } else {
      const transform = 'scaleX(' + fraction + ')';
      if (inputFill.style.transform !== transform) inputFill.style.transform = transform;
      setAttr(track, 'data-peak', level >= -3 ? 'high' : level >= -12 ? 'rising' : null);
    }
  };

  const renderLevels = (): void => {
    if (!pageActive || !store.windowVisible) return;
    const setup = store.micSetup;
    const id = sourceId();
    const state = store.micCheck?.status;
    const capturing = state === 'recording' || state === 'finishing';
    const muted = testRole() === 'airpods' ? setup?.targetMuted : setup?.callsMuted;
    const inputLevel = !id || muted ? null :
      id === setup?.targetId && id !== setup.callsId ? setup.targetDb : setup?.callsDb;
    const level = capturing ? (setup?.capturedMs ? setup.captureDb : null) : inputLevel;
    // Keep only a high-water mark from existing Windows level events. No audio
    // capture, sampling timer or additional device access is needed for this.
    const source = id ?? '';
    if (peakScope !== source || signalGroup.hidden || capturing || level == null) {
      peakScope = source;
      clearPeak();
    }
    if (!signalGroup.hidden && !capturing && source && level != null && level > peakDb) {
      peakDb = Math.min(0, level);
      peakMark.style.insetInlineStart = `clamp(0px, ${(peakDb+60)*100/60}%, calc(100% - 2px))`;
      setHidden(peakMark, false);
      setText(peakText, t('mic.peakReading', {level: Math.round(peakDb)}));
      setAttr(peakLabel, 'title', t('mic.resetPeak'));
      setAttr(peakLabel, 'aria-label', peakLabel.textContent + '. ' + t('mic.resetPeak'));
      setHidden(peakLabel, false);
    }
    if (!signalGroup.hidden) paintMeter(level ?? null, value, signalGroup, null,
      capturing ? '—' : t(!setup ? 'common.checking' : !id ? 'mic.noSignal' : muted ? 'quick.muted' : 'mic.idle'));
    if (capturing) {
      const ms = Math.max(0, Math.min(120000, setup?.capturedMs ?? 0));
      const warmingUp = ms === 0 && state === 'recording';
      showHistory(ms, level ?? null);
      setText(elapsed, warmingUp ? t('mic.sampleStarting') : clock(ms, true) + ' / 2:00');
      setText(captureAnnouncement, t(warmingUp ? 'mic.sampleStarting' : state === 'recording' ? 'mic.check.recording' : 'mic.check.finishing'));
    } else {
      setText(captureAnnouncement, '');
    }
    if (!listenMeterGroup.hidden) paintMeter(setup?.listenDb ?? null, listenMeterValue, listenMeter, listenSegments, t('mic.noSignal'));
  };

  musicLabel.htmlFor = pauseMusic.input.id;
  const renderMusic = () => {
    if (!pageActive) return;
    const state = store.micCheck?.status;
    const busy = state === 'recording' || state === 'finishing';
    const pair = current();
    const media = store.nowPlaying;
    if (!busy) setHidden(musicRow, testRole() !== 'airpods' || !store.micSetup?.targetId ||
      !pair || pair.id !== store.attached || pair.stereoMicSupported === false ||
      !media?.playing || !media.canPlayPause || !media.trackId);
    pauseMusic.input.disabled = busy;
  };
  const render = (): void => {
    if (!pageActive) return;
    if (!store.windowVisible) {
      player.setSample(undefined);
      stopNativeClock();
      nativeRequest = 0;
      nativePlaying = nativeSeeking = false;
      setEnvelope();
      clearHistory();
      recordedInput = null;
      return;
    }
    if (!store.micWatchRequest) {
      store.micWatchRequest = ++micWatchSequence;
      post({ type: 'watchMicSetup', value: true, request: store.micWatchRequest, name: sourceRole });
    }
    const setup = store.micSetup;
    const fallback = t(setup ? 'mic.noDevice' : 'common.checking');
    const different = !!setup?.targetId && setup.targetId !== setup.callsId;
    const twoSources = different && !!setup?.callsId;
    const role = testRole();
    if (sourceChoice.value !== role) sourceChoice.value = role;
    setHidden(sourceSelector, !twoSources);
    setHidden(sourceHint, !twoSources);
    setHidden(testCalls, !twoSources || role === 'calls');
    setHidden(testingCalls, !twoSources || role !== 'calls');
    const others = (setup?.sources ?? []).filter(source => source.id !== setup?.callsId && source.id !== setup?.targetId);
    const choiceKey = JSON.stringify([setup?.targetId, setup?.callsId, others]);
    if (choiceKey !== callChoices) {
      const prev = micPicker.value;
      callChoices = choiceKey;
      micPicker.replaceChildren(...others.map(device => new Option(device.name, device.id)));
      if (others.some(device => device.id === prev)) micPicker.value = prev;
      else otherMic.open = false;
    }
    const undoEndpoint = setup?.undoInput;
    const undoName = undoEndpoint && (undoEndpoint === setup?.targetId ? t('mic.airPodsSource') :
      others.find(d => d.id === undoEndpoint)?.name);
    setHidden(undoMic, !undoName);
    setText(undoMic, undoName ? t('mic.undoInput', { name: undoName }) : '');
    setHidden(otherMic, !setup?.targetId || !others.length);
    setText(switchInput, t(setup?.settingDefault ? 'mic.switching' : setup?.routeError === 'failed' ? 'mic.openSound' : 'mic.useForCalls'));
    setHidden(switchInput, !setup?.settingDefault && setup?.routeError !== 'failed' && (!different || undoEndpoint === setup?.targetId));
    setHidden(switchInput.parentElement!, !!switchInput.hidden && !!undoMic.hidden);
    const routeIssue = setup?.routeError === 'changed' ? t('mic.defaultChanged') :
      setup?.routeError === 'call' ? t('mic.waitForCall') : setup?.routeError ? t('mic.switchFailed') :
      setup?.fault ? t('mic.routeFault', { code: setup.fault }) : setup?.callsMuted ? t('mic.callInputMuted') : '';
    setText(routeHint, routeIssue);
    setHidden(routeHint, !routeIssue);
    const id = sourceId() ?? null;
    setAttr(checkCard, 'aria-busy', setup ? null : 'true');
    const testingAirPods = role === 'airpods';
    const paired = !!id && id === setup?.targetId;
    const muted = !!id && (testingAirPods ? setup?.targetMuted : setup?.callsMuted);
    const recordingPair = store.attached === null ? null : store.byId.get(store.attached);
    const usingPairMic = !!setup?.callsId && setup.callsId === setup.targetId;
    const outputOnPair = store.playbackOutput?.id === recordingPair?.id && store.playbackOutput?.defaultOutput?.onPair === true;
    const outputName = outputOnPair && setup?.output && store.playbackOutput?.defaultOutput?.name === setup.output
      ? recordingPair?.name || setup.output : setup?.output;
    setText(callMicName, (usingPairMic ? recordingPair?.name : null) || setup?.callsInput || fallback);
    setText(callSpeakerName, (setup?.callsOutput === setup?.output ? outputName : setup?.callsOutput) ?? fallback);
    setHidden(mediaRow, !setup?.output || setup.output === setup.callsOutput);
    setText(mediaName, outputName ?? '');
    const inputName = !setup ? recordingPair?.name ?? fallback :
      testingAirPods ? id ? recordingPair?.name || t('mic.airPodsSource') : t('mic.noAirPodsInput') :
      setup.callsInput ? t('mic.testingCallInput', { name: setup.callsInput }) : fallback;
    setText(targetName, setup?.target ?? (setup ? t('mic.noAirPodsInput') : fallback));
    setText(input, setup?.input ?? fallback);
    setText(calls, setup?.callsInput ?? fallback);
    setText(output, setup?.output ?? fallback);
    setText(callsOutput, setup?.callsOutput ?? fallback);
    // Retain exact Windows endpoint names when a friendlier device name
    // appears in the summary, but don't list the same route twice.
    setHidden(calls.parentElement!, calls.textContent === callMicName.textContent);
    setHidden(output.parentElement!, !mediaRow.hidden && output.textContent === mediaName.textContent);
    setHidden(callsOutput.parentElement!, callsOutput.textContent === callSpeakerName.textContent);
    const activeInputs = setup?.activeInputs ?? [];
    renderMusic();
    const matches = (use: typeof activeInputs[number]) => testingAirPods ? use.onAirPods : use.onCallsDefault;
    const users = activeInputs.filter(matches).map(use => use.app);
    setHidden(sharing, !users.length);
    if (users.length) {
      setText(sharing, t('mic.inputLive') + ' · ' + users.join(', '));
      setAttr(sharing, 'title', sharing.textContent);
    }
    const usesKey = role + id + JSON.stringify(activeInputs);
    if (usesKey !== renderedUses) {
      renderedUses = usesKey;
      micUseList.replaceChildren(...activeInputs.map(use => {
        const row = document.createElement('div');
        const app = document.createElement('dt');
        const endpoint = document.createElement('dd');
        app.dir = endpoint.dir = 'auto';
        app.textContent = use.app;
        endpoint.textContent = use.input;
        if (id && typeof matches(use) === 'boolean') {
          const badge = document.createElement('span');
          badge.className = 'wp-mic-match';
          badge.textContent = t(matches(use) ? 'mic.inputMatch' : 'mic.inputOther');
          endpoint.append(badge);
        }
        row.append(app, endpoint);
        return row;
      }));
      setHidden(micUse, activeInputs.length === 0);
    }
    const check = store.micCheck;
    const state = check?.status ?? 'idle';
    const recording = state === 'recording';
    const finishing = state === 'finishing';
    const captureActive = recording || finishing;
    const captureInputName = recordedInput?.request === check?.request ? recordedInput?.name : undefined;
    setText(sourceName, captureActive && captureInputName ? captureInputName : inputName);
    if (!check?.sample || nativeRequest !== check.request || !store.windowVisible) {
      channelState = 'idle';
      channelRevision = 0;
    }
    const checkingChannels = channelState === 'playing';
    const busy = captureActive || !!setup?.monitoring || !!setup?.settingDefault || checkingChannels;
    const routingBusy = busy || !setup || nativePlaying || player.playing;
    setDisabled(switchInput, routingBusy);
    setDisabled(undoMic, routingBusy);
    micPicker.disabled = routingBusy;
    setDisabled(applyMic, routingBusy || !micPicker.value);
    setDisabled(testCalls, busy);
    sourceChoice.disabled = busy;
    airpodsChoice.disabled = !setup?.targetId;
    callsChoice.disabled = !setup?.callsId;
    setText(signalLabel, t(setup && !id ? testingAirPods ? 'mic.noAirPodsInput' : 'mic.noCallInput' : 'mic.testLevel'));
    setText(sampleLength, clock(check?.durationMs ?? 0, true));
    setHidden(elapsed, !captureActive);
    setHidden(meterScale, captureActive);
    const playable = hasSample(check);
    const showStereoHelp = !!captureInputName && recordedInput?.airPods && (playable || state === 'tooShort' || state === 'noFrames');
    setHidden(stereoHelp, !showStereoHelp);
    if (!showStereoHelp) stereoHelp.open = false;
    setHidden(latencyTip, !recordingPair || recordingPair.stereoMicSupported === false || recordingPair.host.lowLatencyMic ||
      current()?.id !== recordingPair.id);
    if (!playable) {
      outputChanged = false;
      playbackError = false;
    }
    // Windows can switch the multimedia default while a sample is playing.
    // Pause before the output label changes and require a fresh Play gesture.
    if (playable && (nativePlaying || player.playing)) {
      if (!sampleEndpoint && defaultOutput !== (setup?.output ?? null)) {
        pauseReplay();
        outputChanged = true;
      } else if (setup?.monitoring) pauseReplay();
    }
    defaultOutput = setup?.output ?? null;
    setHidden(stop, preparing || !playable || !(nativePlaying || player.playing));
    setAttr(stop, 'title', t('mic.stopSample'));
    const duration = check?.durationMs ?? 0;
    setText(sampleSummary, playable ? t('mic.sampleSummary', { time: clock(duration, duration < 1000) }) : '');
    setHidden(samplePeak, !playable || check?.peakDb == null);
    if (check?.peakDb != null) setText(samplePeak, t('mic.peakReading', { level: check.peakDb }));
    setHidden(signalGroup, playable || !!setup && !id && !captureActive);
    setHidden(scope, signalGroup.hidden && !playable);
    const previousInput = playable && check?.endpoint !== id && captureInputName;
    setHidden(sampleSource, !previousInput);
    if (previousInput) setText(sampleSource, t('mic.sampleRecordedWith', { name: previousInput }));
    player.setSample(playable ? check?.wave : undefined, check?.durationMs);
    const request = playable && check?.sample ? check.request : 0;
    if (nativeRequest !== request) {
      stopNativeClock();
      nativeRequest = request;
      nativePosition = 0;
      nativePlaying = nativeSeeking = false;
      if (nativeRequest) paintNative(check?.durationMs);
    }
    setHidden(channelRow, !nativeRequest || !showStereoHelp);
    setText(channelButton, t(checkingChannels ? 'mic.channelStop' : 'mic.channelStart'));
    setText(channelHint, t(channelState === 'failed' ? 'mic.channelFailed' : channelState === 'done' ?
      'mic.channelDone' : checkingChannels ? 'mic.channelPlaying' : 'mic.channelHint'));
    setDisabled(channelButton, !checkingChannels && (busy || nativePlaying || player.playing));
    setDisabled(seek, checkingChannels);
    sampleOutput.disabled = checkingChannels;
    const sampleOutputs = setup?.sampleOutputs ?? [];
    const missingOutput = !!sampleEndpoint && !sampleOutputs.some(device => device.id === sampleEndpoint);
    const showOutputPicker = !!nativeRequest && (sampleOutputs.length > 0 || missingOutput);
    setHidden(sampleOutputRow, !showOutputPicker);
    if (showOutputPicker) {
      const defaultName = setup?.output ? t('mic.playbackDefault', { name: setup.output }) : t('mic.sampleOutputDefault');
      const outputKey = JSON.stringify([defaultName, sampleOutputs, missingOutput ? sampleEndpoint : '']);
      if (outputKey !== sampleOutputKey) {
        sampleOutputKey = outputKey;
        sampleOutput.replaceChildren(new Option(defaultName, ''), ...sampleOutputs.map(device => new Option(device.name, device.id)));
        if (missingOutput) {
          const unavailable = new Option(t('mic.sampleOutputUnavailable'), sampleEndpoint);
          unavailable.disabled = true;
          sampleOutput.add(unavailable);
        }
      }
      sampleOutput.value = sampleEndpoint;
      if (missingOutput && nativePlaying) setNativePlayback(false, nativePosition);
    }
    setHidden(seek, !playable);
    setHidden(playhead, !playable);
    setHidden(samplePlot, !playable);
    setClass(record, 'wp-btn--primary', !playable && !captureActive);
    setClass(record, 'wp-btn--secondary', captureActive);
    setClass(record, 'wp-btn--subtle', playable);
    setAttr(checkCard, 'data-check', state);
    setAttr(checkCard, 'data-capturing', captureActive ? 'true' : null);
    const statusText = playbackError ? 'mic.checkPlayFailed' :
      outputChanged ? 'mic.sampleRouteChanged' :
      state === 'idle' && muted ? 'mic.check.muted' : `mic.check.${state}` as const;
    const showMissingOutput = !!nativeRequest && missingOutput;
    const showMissingInput = !!setup && !id && !captureActive && (state === 'idle' || state === 'ready');
    setText(checkStatus, showMissingOutput ? t('mic.chooseSampleOutput') :
      showMissingInput ? t(store.desktopOnly ? 'mic.noTestInput' :
        recordingPair && live(recordingPair)?.ready ? 'mic.testUnavailable' : 'mic.noPairInput') :
      paired && setup?.fault && state === 'idle' ? t('mic.testUnavailable') :
      setup?.monitoring && state === 'idle' ? t('mic.check.busy') : t(statusText, { peak: check?.peakDb ?? 0 }));
    setHidden(checkStatus, !setup || captureActive || (!showMissingOutput && !showMissingInput && !playbackError && !outputChanged &&
      (state === 'ready' && playable || state === 'idle' && !muted && !(paired && setup?.fault) && !setup?.monitoring)));
    setText(record, t(recording ? 'mic.finishSample' : finishing ? 'mic.finishingSample' : playable ? 'mic.recordAgain' : 'mic.recordSample'));
    setAttr(record, 'aria-disabled', finishing ? 'true' : null);
    setDisabled(record, !captureActive && (!id || busy || !!muted));
    setHidden(fixInput, !playbackError && !showMissingInput && !(id && muted) &&
      !['muted', 'failed', 'noFrames', 'routeSilent', 'silent'].includes(state));
    setHidden(privacy, state !== 'denied');
    setHidden(playbackOutput, showOutputPicker || !playable || !setup?.output || outputOnPair || setup.output === recordingPair?.name);
    if (playable && setup?.output) setText(playbackOutput, t('mic.playbackDefault', { name: setup.output }));
    setHidden(play, !playable);
    setDisabled(play, checkingChannels || !!setup?.monitoring || (!!nativeRequest && missingOutput));
    setEnvelope(playable ? check?.envelope : undefined);
    if (!captureActive && lastBucket >= 0) clearHistory();

    const sources = setup?.sources ?? [];
    const stereoMic = !!recordingPair && recordingPair.stereoMicSupported !== false;
    const key = JSON.stringify([stereoMic, sources]);
    if (key !== sourcesKey) {
      sourcesKey = key;
      const previous = monitorSource.value;
      monitorSource.replaceChildren();
      for (const source of sources) {
        monitorSource.add(new Option(source.name, source.id));
      }
      if (stereoMic) monitorSource.add(new Option(t('mic.listenEarbuds'), 'parity:earbud-microphone'));
      if ((stereoMic && previous === 'parity:earbud-microphone') || sources.some(source => source.id === previous)) monitorSource.value = previous;
    }
    const listening = !!setup?.monitoring;
    const starting = setup?.listenStatus === 'starting';
    setHidden(monitorIndicator, !listening || starting);
    setHidden(listenMeterGroup, !listening || starting);
    if (!listening) cancelVolume();
    if (setup?.monitoring) monitorSource.value = setup.monitoring;
    setAttr(monitorButton, 'aria-pressed', String(listening));
    setText(monitorButton, t(listening ? 'mic.listenStop' : 'mic.listenStart'));
    setDisabled(monitorButton, !listening && (!setup?.canMonitor || !monitorSource.value || captureActive || checkingChannels));
    monitorSource.disabled = listening;
    setDisabled(monitorLevel, !setup?.canMonitor);
    const description = !setup?.canMonitor ? 'mic.listenUnavailable' : starting ? 'mic.listenStarting' :
      setup.listenStatus === 'earbuds' ? 'mic.listenDirect' : setup.listenStatus === 'mixer' ? 'mic.listenActive' :
      setup.listenStatus === 'waiting' ? 'mic.listenWaiting' : setup.listenStatus === 'unavailable' ? 'mic.listenFailed' :
      monitorSource.value === 'parity:earbud-microphone' ? 'mic.listenEarbudDesc' : 'mic.listenDesc';
    setText(monitorStatus, t(description));
    renderLevels();
  };

  return {
    el, anchors: { check: checkCard, options: optionsSection, models, listen: listenSection },
    sections: { micSetup: render, micSignal: renderLevels, micSample: renderNativePlayback, mic: renderSettings, nowPlaying: renderMusic },
    returnFocus: from => from === 'enhancement' ? enhancement : null,
    enter: () => {
      pageActive = true;
      sourceRole = 'airpods';
      recordedInput = null;
      outputChanged = false;
      defaultOutput = null;
      setEnvelope();
      sampleEndpoint = '';
      store.micSetup = null;
      store.micCheck = null;
      store.micSamplePlayback = null;
      playbackError = false;
    },
    leave: () => {
      pageActive = false;
      otherMic.open = false;
      callChoices = '';
      channelState = 'idle';
      channelRevision = 0;
      peakScope = '';
      clearPeak();
      store.micWatchRequest = 0;
      store.micSetup = null;
      cancelVolume();
      player.setSample(undefined);
      store.micCheck = null;
      store.micSamplePlayback = null;
      nativeRequest = 0;
      nativePlaying = nativeSeeking = false;
      setEnvelope();
      clearHistory();
      recordedInput = null;
      stopNativeClock();
      post({ type: 'watchMicSetup', value: false, request: 0 });
    },
  };
};
