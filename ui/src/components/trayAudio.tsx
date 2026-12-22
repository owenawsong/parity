import { setAttr, setHidden, setText } from '../dom';
import { post } from '../host';
import { t, type LabelKey } from '../i18n';
import { Icon, Spinner } from '../icons';
import type { Ctx } from '../pages/page';
import type { SpatialSource, SpotifyMode } from '../protocol';
import { spatialBit, volumeBit } from '../quickControls';
import { capsOf, current, live, store } from '../state';
import { createSegmented } from './segmented';

const target = () => {
  if (!store.windowVisible || document.documentElement.dataset.presentation !== 'tray') return null;
  const device = current();
  const state = device && live(device);
  if (!device || device.id !== store.attached || !state?.ready || !state.connectionId) return null;
  return { device, id: device.id, connectionId: state.connectionId, key: device.id + '/' + state.connectionId };
};

const output = () => {
  const route = store.playbackOutput;
  const pair = target();
  const value = route?.defaultOutput;
  if (!pair || !(store.quickControls & volumeBit) || route?.id !== pair.id ||
      route.action === 'switching' || !value?.onPair || !value.volumeToken ||
      typeof value.muted !== 'boolean' || value.volume == null || !Number.isFinite(value.volume)) return null;
  return { id: pair.id, connectionId: pair.connectionId, request: value.volumeToken,
    key: pair.key + '/' + value.volumeToken, value: value.volume, muted: value.muted };
};

export function createTrayVolume(focusDevice: () => void, suspended: () => boolean) {
  let mute!: HTMLButtonElement, slider!: HTMLInputElement, percent!: HTMLSpanElement;
  const audible = Icon({ name: 'speaker' }), silent = Icon({ name: 'speaker-muted' });
  const el = (
    <div class="wp-tray-volume" hidden>
      <button type="button" class="wp-iconbtn" ref={mute}>{audible}{silent}</button>
      <input type="range" min="0" max="100" step="1" ref={slider} l:aria-label="quick.volume" />
      <span ref={percent} aria-hidden="true" />
    </div>
  ) as HTMLDivElement;
  let shown: string | null = null;
  let pressed: string | null | undefined;
  let gesture: string | null = null;
  let desired: number | undefined;
  let flushTimer = 0, settleTimer = 0, lastWrite = -Infinity;
  let invalidated = false;
  const currentOutput = () => suspended() ? null : output();
  function cancel() {
    if (gesture || suspended() && (flushTimer || desired != null)) invalidated = true;
    clearTimeout(flushTimer);
    clearTimeout(settleTimer);
    flushTimer = settleTimer = 0;
    desired = undefined;
    if (pressed !== undefined) pressed = null;
    gesture = null;
  }
  function paint(value: number, muted: boolean) {
    if (slider.valueAsNumber !== value) slider.valueAsNumber = value;
    const fill = value + '%';
    const label = t('battery.pct', { pct: value });
    if (slider.style.getPropertyValue('--volume-fill') !== fill) slider.style.setProperty('--volume-fill', fill);
    setAttr(slider, 'aria-valuetext', muted ? t('quick.muted') + ', ' + label : label);
    setText(percent, label);
    setHidden(audible, muted);
    setHidden(silent, !muted);
    const action = t(muted ? 'quick.unmute' : 'quick.mute');
    setAttr(mute, 'aria-label', action);
    setAttr(mute, 'title', action);
    el.classList.toggle('is-muted', muted);
  }
  function render() {
    const route = currentOutput();
    if (shown !== (route?.key ?? null)) cancel();
    shown = route?.key ?? null;
    if (!route && el.contains(document.activeElement)) focusDevice();
    setHidden(el, !route);
    if (!route) return;
    if (!gesture && route.value === desired && !flushTimer) desired = undefined;
    paint(desired ?? route.value, route.muted);
  }
  function flush() {
    clearTimeout(flushTimer);
    flushTimer = 0;
    const route = currentOutput();
    if (!route || route.key !== shown || desired == null) { cancel(); render(); return; }
    const { id, connectionId, request } = route;
    lastWrite = performance.now();
    post({ type: 'setOutputVolume', id, connectionId, request, value: desired });
    clearTimeout(settleTimer);
    // Allow Bluetooth round trips, then yield to the actual Windows value
    // even if the route rejected or quantized this request.
    settleTimer = window.setTimeout(() => {
      settleTimer = 0;
      if (!gesture) { desired = undefined; render(); }
    }, 650);
  }
  slider.addEventListener('pointerdown', () => { gesture = shown; invalidated = !currentOutput(); });
  slider.addEventListener('keydown', () => { invalidated = false; });
  slider.addEventListener('input', () => {
    const route = currentOutput();
    if (invalidated || !route || route.key !== shown || (gesture && gesture !== shown)) { render(); return; }
    desired = slider.valueAsNumber;
    paint(desired, route.muted);
    const wait = 34 - (performance.now() - lastWrite);
    if (wait <= 0) flush();
    else if (!flushTimer) flushTimer = window.setTimeout(flush, wait);
  });
  const finish = () => {
    if (suspended()) { cancel(); render(); return; }
    gesture = null;
    if (flushTimer) flush();
    else if (!settleTimer) {
      // A long press can outlast the acknowledgement window. Windows may
      // have rounded the request while we were keeping the thumb steady.
      desired = undefined;
      render();
    }
  };
  slider.addEventListener('change', () => { if (!gesture) finish(); });
  slider.addEventListener('pointerup', finish);
  slider.addEventListener('pointercancel', () => { cancel(); render(); });
  slider.addEventListener('blur', event => {
    // A pointer activates the layout editor after focus has already moved to
    // its button. Do not flush a still-held volume gesture on that transition.
    const next = event.relatedTarget;
    if (next instanceof HTMLElement && next.matches('.wp-quickbar [aria-expanded]')) {
      cancel();
      render();
    } else finish();
  });
  mute.addEventListener('pointerdown', () => { pressed = shown; });
  mute.addEventListener('pointercancel', () => { pressed = undefined; });
  mute.addEventListener('keydown', () => { pressed = shown; });
  mute.addEventListener('click', () => {
    const route = currentOutput();
    const origin = pressed === undefined ? shown : pressed;
    pressed = undefined;
    if (!route || route.key !== shown || origin !== shown) return;
    const { id, connectionId, request } = route;
    post({ type: 'setOutputMute', id, connectionId, request, value: !route.muted });
  });
  return { el, render, cancel };
}

type SpatialSnapshot = NonNullable<typeof store.spotifySpatial>;
type TrayFeedback = {
  text: string;
  action?: 'spatial.center' | 'spotify.retryTracking' | 'home.cancel' | 'quick.check' | 'room.immersion';
  tone?: 'live' | 'busy' | 'attention';
};

function spatialFeedback(audio: SpatialSnapshot, source: string, tracking: boolean): TrayFeedback {
  const setup = (label: LabelKey): TrayFeedback => ({ text: t(label), action: 'quick.check', tone: 'attention' });
  switch (audio.status) {
    case 'starting': return { text: t('quick.starting'), action: 'home.cancel', tone: 'busy' };
    case 'calibrating': return { text: t('quick.centering'), tone: 'busy' };
    case 'recoveringMotion': return { text: t('quick.recovering'), tone: 'busy' };
    case 'noMotion': return { text: t('quick.fixedFallback'), action: tracking ? 'spotify.retryTracking' : 'quick.check', tone: 'attention' };
    case 'trackingMic': return setup('quick.micBusy');
    case 'trackingWear': return setup('quick.trackWear');
    case 'noPlayer': return { text: t('room.standbyOutput', { player: source }), action: 'quick.check', tone: 'attention' };
    case 'usePairDefault': case 'outputChanged': return setup('follow.otherOutput');
    case 'noOutput': return setup('room.noActiveOutput');
    case 'idle': case 'ended': return { text: '' };
    case 'waiting': case 'playing': {
      if (audio.routed === false && audio.mode !== 'stereo') return setup('quick.unavailable');
      const tracked = tracking && audio.mode === 'tracked';
      const playing = audio.status === 'playing';
      return {
        text: !playing ? t('quick.waiting') : t(tracked ? 'room.trackingActive' :
          audio.mode === 'stereo' ? 'room.stereoOutput' : 'room.fixedActive'),
        action: tracked ? 'spatial.center' : audio.mode === 'stereo' ? undefined : 'room.immersion',
        tone: playing ? 'live' : undefined,
      };
    }
    default: return setup('quick.unavailable');
  }
}

// The host supplies supported apps and saved sources even with the full routing
// panel closed. Reuse that snapshot without starting a second session scan.
const previewApps = [
  { key: 'spotify', name: 'Spotify' }, { key: 'mediaPlayer', name: 'Windows Media Player' },
  { key: 'vlc', name: 'VLC' }, { key: 'appleMusic', name: 'Apple Music' },
] as const;

export function createTraySpatial(ctx: Ctx, focusDevice: () => void, suspended: () => boolean) {
  let shown: string | null = null;
  let revision = 0;
  let detail!: HTMLButtonElement, status!: HTMLSpanElement, action!: HTMLButtonElement;
  let picker!: HTMLSelectElement, actionLabel!: HTMLSpanElement;
  let sourceStamp = '';
  let actionName: TrayFeedback['action'];
  const currentRoute = () => {
    const pair = target(), audio = store.spotifySpatial;
    return !suspended() && pair && audio && (store.quickControls & spatialBit) && !audio.resumeMode &&
      (!audio.id || audio.id === pair.id) ? { pair, audio, key: pair.key + '/' + audio.source } : null;
  };
  // A source, connection or contextual action can change between down and up.
  function guardPress(el: HTMLElement, contextual = false) {
    const key = () => shown && `${revision}/${shown}${contextual ? '/' + actionName : ''}`;
    let start: string | null | undefined;
    el.addEventListener('pointerdown', () => { start = key(); });
    el.addEventListener('pointercancel', () => { start = undefined; });
    el.addEventListener('keydown', event => { if (!event.repeat) start = key(); });
    return () => {
      const origin = start === undefined ? key() : start;
      start = undefined;
      const route = currentRoute();
      return route && shown === route.key && origin === key() ? route : null;
    };
  }
  const modes = createSegmented<SpotifyMode>({
    name: 'quickSpatial', legend: 'nav.spatialAudio',
    items: [
      { value: 'stereo', label: 'spatial.stereo' },
      { value: 'fixed', label: 'spatial.fixed' },
      { value: 'tracked', label: 'spatial.tracked' },
    ],
    onChange: name => {
      const route = modeTarget();
      if (!route || route.audio.status === 'starting' ||
          (name === 'tracked' && !capsOf(route.pair.device).has('sleepDetection'))) {
        render();
        return;
      }
      post({ type: 'spotifySpatialMode', id: route.pair.id, name });
    },
  });
  const modeTarget = guardPress(modes.el);
  const el = (
    <section class="wp-tray-spatial" hidden>
      <div class="wp-tray-spatial__head">
        <button type="button" class="wp-tray-link wp-focusable" ref={detail} l:aria-label="quick.spatialSetup"
          onclick={() => { if (currentRoute()) ctx.go('audioMotion', 'spatial'); }}>
          <span l:text="nav.spatialAudio" /><Icon name="chevron-right" />
        </button>
        <select ref={picker} l:aria-label="room.source" />
      </div>
      {modes.el}
      <div class="wp-tray-spatial__feedback">
        <Spinner />
        <span role="status" id="tray-spatial-status" ref={status} />
        <button type="button" class="wp-link wp-focusable" aria-describedby="tray-spatial-status" ref={action} hidden>
          <Icon name="locator" /><span ref={actionLabel} />
        </button>
      </div>
    </section>
  ) as HTMLElement;
  // A custom select face lets long app names truncate before the chevron.
  // Older WebViews keep their native select rendering.
  const face = document.createElement('button');
  face.type = 'button';
  face.append(document.createElement('selectedcontent'));
  const sourceTarget = guardPress(picker);
  picker.addEventListener('wheel', event => {
    if (document.activeElement === picker && !(CSS.supports('selector(:open)') && picker.matches(':open')))
      event.preventDefault();
  }, { passive: false });
  picker.addEventListener('change', () => {
    const route = sourceTarget();
    const name = picker.value as SpatialSource;
    if (!route || route.audio.status === 'starting' ||
        (name !== 'windowsMix' && !(route.audio.apps ?? previewApps).some(app => app.key === name))) {
      render();
      return;
    }
    if (name !== route.audio.source) post({ type: 'setSpatialPlayer', id: route.pair.id, name });
  });
  const actionTarget = guardPress(action, true);
  action.addEventListener('click', () => {
    const route = actionTarget();
    if (!route || action.hidden) return;
    const { pair, audio } = route;
    if (spatialFeedback(audio, '', capsOf(pair.device).has('sleepDetection')).action !== actionName) return;
    switch (actionName) {
      case 'spatial.center': post({ type: 'spotifySpatialCenter', id: pair.id }); break;
      case 'spotify.retryTracking': post({ type: 'spotifySpatialMode', id: pair.id, name: 'tracked' }); break;
      case 'home.cancel': post({ type: 'cancelPlaybackRecovery', id: pair.id }); break;
      case 'room.immersion': ctx.go('audioMotion', 'immersion'); break;
      case 'quick.check': ctx.go('audioMotion', 'spatial'); break;
    }
  });
  function render() {
    const route = currentRoute();
    if (shown !== (route?.key ?? null)) revision++;
    shown = route?.key ?? null;
    if (!route && el.contains(document.activeElement)) focusDevice();
    setHidden(el, !route);
    if (!route) return;
    const { pair, audio } = route;
    const tracking = capsOf(pair.device).has('sleepDetection');
    const starting = audio.status === 'starting';
    const mode = starting ? audio.startingMode ?? audio.mode : audio.mode;
    const focused = document.activeElement;
    const losingTracking = !tracking && focused instanceof HTMLInputElement &&
      modes.el.contains(focused) && focused.value === 'tracked';
    modes.showItem('tracked', tracking);
    modes.set(!tracking && mode === 'tracked' ? 'fixed' : mode);
    modes.pause(starting);
    const apps = audio.apps ?? previewApps;
    const saved = audio.profileId === pair.id ? audio.rememberedSources ?? [] : [];
    const windows = t('room.windowsMix');
    const stamp = JSON.stringify([apps, saved, windows, t('room.savedSource', { app: '' })]);
    if (stamp !== sourceStamp) {
      sourceStamp = stamp;
      const option = (key: SpatialSource, name: string) =>
        new Option(saved.includes(key) ? t('room.savedSource', { app: name }) : name, key);
      picker.replaceChildren(option('windowsMix', windows), ...apps.map(app => option(app.key, app.name)));
      if (CSS.supports('appearance', 'base-select')) picker.prepend(face);
    }
    if (picker.value !== audio.source) picker.value = audio.source;
    const source = apps.find(app => app.key === audio.source)?.name ?? windows;
    setAttr(picker, 'title', picker.selectedOptions[0]?.text ?? source);
    const feedback = spatialFeedback(audio, source, tracking);
    if (losingTracking || (starting && focused === picker) || (actionName !== feedback.action && focused === action)) {
      // Keep the keyboard in this group, away from a newly repurposed action.
      const selected = Array.from(modes.el.elements).find((item): item is HTMLInputElement =>
        item instanceof HTMLInputElement && item.checked);
      (selected ?? detail).focus({ preventScroll: true });
    }
    picker.disabled = starting;
    actionName = feedback.action;
    setAttr(el, 'data-tone', feedback.tone ?? null);
    setAttr(action, 'data-center', actionName === 'spatial.center' ? '' : null);
    setAttr(action, 'title', actionName === 'spatial.center' ? t('room.recenterHint') : null);
    setHidden(action, !actionName);
    if (actionName) setText(actionLabel, t(actionName));
    setText(status, feedback.text);
    setHidden(status.parentElement!, !feedback.text);
    setAttr(status, 'title', feedback.text);
  }
  return { el, render };
}
