import { createSegmented } from './segmented';
import { createSwitchRow } from './switchRow';
import { setAttr, setChecked, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { labelsVersion, t, type LabelKey } from '../i18n';
import { Icon } from '../icons';
import { capsOf, current, live, store } from '../state';
import type { DeviceId, SpatialImmersion, SpatialLevel, SpotifyMode, SpatialSource } from '../protocol';

// Shared overhead view. Keep the listener centered at the rotation origin.
export const roomListener = () => (
  <g>
    <path class="wp-room-head" d="M-25 0q0-24 19-27l4-6q2-2 4 0l4 6q19 3 19 27c0 18-9 30-25 30S-25 18-25 0Z"/>
    <path class="wp-room-band" d="M-31-2c0-44 62-44 62 0"/>
    <path class="wp-room-ears" d="M-26-11h-4q-6 0-6 7v9q0 7 6 7h4Zm52 0h4q6 0 6 7v9q0 7-6 7h-4Z"/>
  </g>
);

// Only the front pair moves. The channel markings stay upright at every bearing.
const speaker = (side: 'left' | 'right') => (
  <g class={`wp-room-speaker wp-room-speaker--${side}`}>
    <circle class="wp-room-energy" cx="0" cy="0" r="21" />
    <g class="wp-room-driver">
      <path class="wp-room-wave" d="M-8 22q8 4 16 0M-12 28q12 6 24 0" />
    </g>
    <circle class="wp-room-handle" cx="0" cy="0" r="16" />
    <path class="wp-room-channel" d={side === 'left' ? 'M-3.5-7.5V7h8' :
      'M-4 7.5V-7H0.5a4 4 0 1 1 0 8H-4m4 0 4.5 6.5'} />
    <circle class="wp-room-hit" cx="0" cy="0" r="28" />
  </g>
);

const widths = { narrow: 20, standard: 30, wide: 55 } as const;
const angles = Object.values(widths);
type Angle = typeof angles[number];
type RoomOwner = {
  id?: DeviceId; connectionId: number; ready: boolean;
  source: SpatialSource; mode: SpotifyMode; profileId?: DeviceId;
};
const spacingName = (angle: Angle) => angle === 20 ? 'narrow' : angle === 55 ? 'wide' : 'standard';
const setAngle = (value: Angle) => post({ type: 'setSpeakerAngle', value });

export const createSpotifySpatial = (soundCheck: HTMLElement) => {
  let appListStamp = "";
  let picker!: HTMLSelectElement;
  let routing!: HTMLDetailsElement;
  let setup!: HTMLDetailsElement;
  let recall!: HTMLButtonElement;
  let output!: HTMLHeadingElement;
  let diagram!: HTMLDivElement;
  let dial!: HTMLDivElement;
  let angleLabel!: HTMLSpanElement;
  let dragHint!: HTMLParagraphElement;
  let stage!: SVGPathElement;
  let arc!: SVGPathElement;
  let spread!: HTMLOutputElement;
  let check!: HTMLButtonElement;
  let lastSpeakerAngle: Angle | undefined;
  let routes!: HTMLUListElement;
  let formatRow!: HTMLDivElement, inputFormat!: HTMLElement;
  let pathsHint!: HTMLParagraphElement;
  let pathsMixer!: HTMLButtonElement;
  let statusMixer!: HTMLButtonElement;
  let changeSource!: HTMLButtonElement;
  let streamStatus!: HTMLSpanElement;
  let sourceCaption!: HTMLSpanElement;
  let speakerCaption!: HTMLSpanElement;
  let previousPaths = '';
  let listener!: SVGGElement;
  let source!: HTMLParagraphElement;
  let headline!: HTMLElement;
  let status!: HTMLParagraphElement;
  let center!: HTMLButtonElement;
  let soundSettings!: HTMLButtonElement;
  let pairOutput!: HTMLButtonElement;
  let cancelResume!: HTMLButtonElement;
  let retryTracking!: HTMLButtonElement;
  let facing!: HTMLSpanElement;
  let lastAngle = 0;
  let lastPoseAt = 0;
  let poseInterval = 0;
  let active = false;
  let renderedOwner: RoomOwner | null = null;
  let diagramVisible = false;
  let observer: DeviceId | null = null;
  let watchingRoutes = false;
  let watchingDiagram = false;
  let displayedPose: typeof store.spotifyPose = null;
  // The host applies messages immediately, but the controls repaint on the next
  // frame. An input from the old frame must not modify the next app's settings.
  function stillCurrent(owner: RoomOwner | null): owner is RoomOwner {
    if (!owner || !active || !store.windowVisible || document.hidden) return false;
    const d = current(), state = d && live(d), room = store.spotifySpatial;
    return owner.id === d?.id && owner.ready === !!state?.ready &&
      owner.connectionId === (state?.connectionId ?? 0) && owner.profileId === room?.profileId &&
      owner.source === (room?.source ?? 'windowsMix') && owner.mode === (room?.mode ?? 'stereo');
  }
  function roomAvailable(owner: RoomOwner | null): owner is RoomOwner {
    if (!stillCurrent(owner) || !owner.ready || observer !== owner.id) return false;
    const room = store.spotifySpatial;
    if (room?.resumeMode || room?.status === 'starting' || (room?.profileId && room.profileId !== owner.id)) return false;
    return owner.mode === 'stereo'
      ? setup.open && (!room?.id || room.id === owner.id) && (room?.status ?? 'idle') === 'idle'
      : room?.id === owner.id && room?.routed !== false;
  }
  function canAdjust(owner: RoomOwner | null): owner is RoomOwner {
    return dial.tabIndex === 0 && roomAvailable(owner);
  }
  function observe(id: DeviceId | null) {
    const showRoutes = id !== null && routing.open;
    const showDiagram = id !== null && diagramVisible;
    if (observer === id && watchingRoutes === showRoutes && watchingDiagram === showDiagram) return;
    if (observer !== id) {
      observer = id;
      store.spotifyOutput = null;
      store.spotifyLevels = null;
      paintLevels();
      displayedPose = store.spotifyPose = null;
      lastAngle = 0;
      lastPoseAt = poseInterval = 0;
      listener.style.setProperty('--room-pose-duration', '0ms');
      listener.style.transform = 'rotate(0deg)';
    }
    watchingRoutes = showRoutes;
    watchingDiagram = showDiagram;
    post({ type: 'watchSpotifyRoom', id, value: showRoutes, diagramVisible: showDiagram });
  }

  const modes = createSegmented<SpotifyMode>({
    name: 'spotifyMode', legend: 'spotify.title',
    items: [
      { value: 'stereo', label: 'spatial.stereo' },
      { value: 'fixed', label: 'spatial.fixed' },
      { value: 'tracked', label: 'spatial.tracked' },
    ],
    onChange: name => {
      if (observer && stillCurrent(renderedOwner) && renderedOwner.ready && store.spotifySpatial?.status !== 'starting')
        post({ type: 'spotifySpatialMode', id: observer, name });
      else render();
    },
  });
  function selectSource(name: SpatialSource) {
    post({ type: 'setSpatialPlayer', name, id: current()?.id });
  }
  const remember = createSwitchRow({
    id: 'room-remember-sound', title: 'room.rememberSound', desc: 'room.rememberSoundHint',
    onChange: value => {
      const d = current(), source = store.spotifySpatial?.source;
      if (d && source && live(d)?.ready) post({ type: 'rememberAppSound', id: d.id, name: source, value });
    },
  });
  const follow = createSwitchRow({
    id: 'room-follow-playback', title: 'follow.title', desc: null,
    onChange: value => {
      const d = current();
      if (d && live(d)?.ready) post({ type: 'setPlaybackFollow', id: d.id, value });
    },
  });
  setAttr(follow.input, 'aria-describedby', follow.desc.id);
  const spacing = createSegmented<keyof typeof widths>({
    name: 'speakerSpacing', legend: 'room.spacing',
    items: [{ value: 'narrow', label: 'room.narrow' }, { value: 'standard', label: 'room.standard' }, { value: 'wide', label: 'room.wide' }],
    onChange: value => {
      if (stillCurrent(renderedOwner)) setAngle(widths[value]);
      else render();
    },
  });
  const immersionLabels = {
    subtle: 'room.immersionSubtle', natural: 'room.immersionNatural', spacious: 'room.immersionSpacious',
  } as const;
  const immersion = createSegmented<SpatialImmersion>({
    name: 'spatialImmersion', legend: 'room.immersion',
    items: (Object.keys(immersionLabels) as SpatialImmersion[]).map(value => ({ value, label: immersionLabels[value] })),
    onChange: name => {
      if (stillCurrent(renderedOwner)) post({ type: 'setSpatialImmersion', name });
      else render();
    },
  });
  setAttr(immersion.el, 'aria-describedby', 'room-immersion-hint');
  const level = createSegmented<SpatialLevel>({
    name: 'spatialLevel', legend: 'room.level',
    items: [
      { value: 'soft', label: 'room.levelSoft' },
      { value: 'matched', label: 'room.levelMatched' },
      { value: 'boost', label: 'room.levelBoost' },
    ],
    onChange: name => {
      if (stillCurrent(renderedOwner)) post({ type: 'setSpatialLevel', name });
      else render();
    },
  });
  modes.el.classList.add('wp-room-modes');
  const outputCaption = <span class="wp-room__output-caption" aria-hidden="true" />;
  const el = (
    <div class="wp-room__body" tabindex="-1">
      <p class="wp-sr"><span l:text="room.spotifyOutput" /> <span ref={output} /></p>
      <div class="wp-room__mode-select">{modes.el}</div>
      <div class="wp-room__field" ref={diagram}>
        <div class="wp-room__dial" ref={dial}>
          <svg viewBox="60 8 240 240" aria-hidden="true">
            <g class="wp-room-grid">
              <circle class="wp-room-floor" cx="180" cy="128" r="92" />
              <circle cx="180" cy="128" r="104" class="wp-room-ticks" />
              <path d="M180 22v14m0 184v14M74 128h14m184 0h14"/>
            </g>
            <path class="wp-room-stage" ref={stage} />
            <path class="wp-room-arc" ref={arc} />
            <g class="wp-room-listener" ref={listener}>
              <path class="wp-room-look" d="M180 128 162 76q18-8 36 0Z"/>
              <g transform="translate(180 128)">{roomListener()}</g>
            </g>
            {speaker('left')}{speaker('right')}
            <g class="wp-room-screen">
              <rect x="164" y="10" width="32" height="18" rx="2.5" />
              <path d="M180 28v7M173 35h14" />
            </g>
          </svg>
          <span ref={angleLabel} class="wp-room-angle" aria-hidden="true" />
        </div>
        <span class="wp-room-facing" ref={facing} hidden />
      </div>
      <div class="wp-room__console">
        <div class="wp-room__feedback">
          <div role="status" aria-atomic="true">
            <strong class="wp-room__headline" ref={headline} hidden />
            <p ref={status} />
          </div>
          <p class="wp-room__media" ref={source} hidden />
          <button type="button" class="wp-link wp-room__change" ref={changeSource} hidden l:text="room.changeSource"
            aria-controls="room-routing" onclick={() => {
              routing.open = true;
              picker.focus({ preventScroll: true });
              const reduced = store.reduceMotion || matchMedia('(prefers-reduced-motion: reduce)').matches;
              routing.scrollIntoView({ block: 'start', behavior: reduced ? 'instant' : 'smooth' });
            }} />
          <button type="button" class="wp-btn wp-btn--subtle" ref={statusMixer} hidden l:text="room.volumeMixer"
            onclick={() => post({ type: 'openVolumeMixer' })} />
          <button type="button" class="wp-btn wp-btn--subtle" ref={retryTracking} hidden l:text="spotify.retryTracking"
            onclick={() => { if (observer) post({ type: 'spotifySpatialMode', id: observer, name: 'tracked' }); }} />
          <button type="button" class="wp-btn wp-btn--subtle" ref={pairOutput} hidden
            onclick={() => { if (observer) post({ type: 'usePairOutput', id: observer }); }} />
          <button type="button" class="wp-btn wp-btn--subtle" ref={soundSettings} hidden l:text="mic.soundSettings"
            onclick={() => post({ type: 'openSoundSettings' })} />
          <div class="wp-room__actions">
            <button class="wp-btn wp-btn--secondary" type="button" ref={center} hidden
              onclick={() => {
                if (observer && canAdjust(renderedOwner) && renderedOwner.mode === 'tracked')
                  post({ type: 'spotifySpatialCenter', id: observer });
              }}><Icon name="locator" /><span l:text="spatial.center" /></button>
            <button ref={check} type="button" class="wp-btn wp-btn--secondary" hidden
              onclick={() => {
                if (observer && roomAvailable(renderedOwner) && renderedOwner.mode !== 'stereo')
                  post({ type: 'testSpatialSpeakers', id: observer });
              }}>
              <Icon name="play" /><span l:text="room.testSpeakers" />
            </button>
          </div>
          <button class="wp-btn wp-btn--subtle" type="button" ref={cancelResume} hidden l:text="room.cancelResume"
            onclick={() => {
              const id = current()?.id;
              if (id && store.spotifySpatial?.id === id) post({ type: 'cancelPlaybackRecovery', id });
            }} />
        </div>
      </div>
      <details class="wp-room__tools wp-tool-details" ref={setup} ontoggle={render}>
        <summary>
          <Icon name="speaker" /><span l:text="room.speakerSetup" />
          <span class="wp-room__setting" ref={speakerCaption} />
          <Icon name="chevron-down" />
        </summary>
        <div class="wp-room__spacing">
          <header><h3 l:text="room.spacing" /><output ref={spread} l:aria-label="room.spread" /></header>
          {spacing.el}
          <p ref={dragHint} />
          <div class="wp-room__level">
            <h3 l:text="room.immersion" />
            {immersion.el}
            <p id="room-immersion-hint" l:text="room.immersionHint" />
          </div>
          <div class="wp-room__level">
            <h3 l:text="room.level" />
            {level.el}
            <p l:text="room.levelHint" />
          </div>
        </div>
      </details>
      <details class="wp-room__tools wp-tool-details" id="room-routing" ref={routing} ontoggle={() => observe(observer)}>
        <summary>
          <Icon name="adjustments" /><span l:text="room.routing" />
          <span class="wp-room__setting" ref={sourceCaption} />
          <span class="wp-room__setting wp-room__stream-status" ref={streamStatus} hidden />
          <Icon name="chevron-down" />
        </summary>
        <label class="wp-room__source">
          <span l:text="room.source" />
          <select ref={picker} onchange={() => selectSource(picker.value as SpatialSource)}>
            <option value="windowsMix" l:text="room.windowsMix" />
            <option value="spotify">Spotify</option>
            <option value="mediaPlayer">Windows Media Player</option>
            <option value="vlc">VLC</option>
            <option value="appleMusic">Apple Music</option>
          </select>
        </label>
        <div class="wp-room__format" ref={formatRow} hidden>
          <span l:text="room.rendererInput" /><span ref={inputFormat} />
        </div>
        <div class="wp-room__remember">
          {remember.row}
          <button ref={recall} type="button" class="wp-link" l:text="room.recallSound" hidden onclick={() => {
            const d = current(), name = store.spotifySpatial?.source;
            if (d && name && live(d)?.ready) post({ type: 'recallAppSound', id: d.id, name });
          }} />
        </div>
        <div class="wp-room__remember">{follow.row}</div>
        <div class="wp-room__paths">
          <ul ref={routes} l:aria-label="room.activeStreams" />
          <p ref={pathsHint} hidden />
          <button type="button" class="wp-link" ref={pathsMixer} hidden l:text="room.volumeMixer"
            onclick={() => post({ type: 'openVolumeMixer' })} />
        </div>
      </details>
      {soundCheck}
    </div>
  ) as HTMLDivElement;

  // The renderer accepts exactly three symmetric layouts. Snap at their
  // on-screen midpoints, leaving a little play so a shaky hand doesn't
  // alternate between two saved preferences. The host echoes each step.
  let drag: { pointer: number; side: number; startX: number; scale: number;
    initial: Angle; value: Angle; owner: RoomOwner } | null = null;
  const offset = (angle: Angle) => 92 * Math.sin(angle * Math.PI / 180);
  function endDrag() {
    if (!drag) return;
    if (dial.hasPointerCapture(drag.pointer)) dial.releasePointerCapture(drag.pointer);
    drag = null;
    dial.removeAttribute('data-dragging');
  }
  dial.addEventListener('pointerdown', event => {
    const handle = event.target instanceof Element && event.target.closest('.wp-room-speaker');
    if (!handle || !lastSpeakerAngle || !event.isPrimary || event.button !== 0 ||
        drag || !canAdjust(renderedOwner)) return;
    dial.focus({ preventScroll: true });
    dial.setPointerCapture(event.pointerId);
    drag = {
      pointer: event.pointerId, side: handle.classList.contains('wp-room-speaker--left') ? -1 : 1,
      startX: event.clientX, scale: 240 / dial.getBoundingClientRect().width,
      initial: lastSpeakerAngle, value: lastSpeakerAngle,
      owner: renderedOwner,
    };
    dial.setAttribute('data-dragging', '');
  });
  dial.addEventListener('pointermove', event => {
    if (!drag || event.pointerId !== drag.pointer) return;
    if (!canAdjust(drag.owner)) { endDrag(); return; }
    const x = offset(drag.initial) + drag.side * (event.clientX - drag.startX) * drag.scale;
    const nearest = angles.reduce((a, b) => Math.abs(offset(a) - x) < Math.abs(offset(b) - x) ? a : b);
    if (nearest !== drag.value && Math.abs(offset(nearest) - x) + 4 < Math.abs(offset(drag.value) - x)) {
      drag.value = nearest;
      setAngle(nearest);
    }
  });
  dial.addEventListener('lostpointercapture', event => {
    if (drag?.pointer === event.pointerId) endDrag();
  });
  dial.addEventListener('keydown', event => {
    if (!lastSpeakerAngle || event.altKey || event.ctrlKey || event.metaKey) return;
    if (drag) {
      if (event.key === 'Escape') {
        event.preventDefault();
        if (drag.value !== drag.initial && canAdjust(drag.owner)) setAngle(drag.initial);
        endDrag();
      }
      return;
    }
    const index = angles.indexOf(lastSpeakerAngle);
    let next: Angle | undefined;
    switch (event.key) {
      case 'ArrowUp': case 'ArrowRight': next = angles[index + 1]; break;
      case 'ArrowDown': case 'ArrowLeft': next = angles[index - 1]; break;
      case 'Home': next = widths.narrow; break;
      case 'End': next = widths.wide; break;
      default: return;
    }
    event.preventDefault();
    if (next && next !== lastSpeakerAngle && canAdjust(renderedOwner)) setAngle(next);
  });

  function paintLevels() {
    if (!diagramVisible) return;
    const levels = store.spotifyLevels;
    const current = !!observer && levels?.id === observer && diagram.dataset.mode !== 'stereo';
    const left = String(current ? levels.left / 100 : 0);
    const right = String(current ? levels.right / 100 : 0);
    if (diagram.style.getPropertyValue('--room-left') !== left) diagram.style.setProperty('--room-left', left);
    if (diagram.style.getPropertyValue('--room-right') !== right) diagram.style.setProperty('--room-right', right);
  }

  function paintPose() {
    const pose = store.spotifyPose;
    const room = store.spotifySpatial;
    const usable = !!observer && diagram.dataset.mode === 'tracked' && room?.id === observer && room.mode === 'tracked' && room.routed !== false &&
      (room.status === 'playing' || room.status === 'waiting') && pose?.id === observer &&
      Number.isFinite(pose.yaw) && Number.isFinite(pose.pitch);
    setHidden(center, !usable);
    if (!diagramVisible) return;
    setHidden(facing, !usable);
    if (!usable) {
      if (displayedPose) {
        lastAngle = 0;
        lastPoseAt = poseInterval = 0;
        displayedPose = null;
        listener.style.setProperty('--room-pose-duration', '0ms');
        listener.style.transform = 'rotate(0deg)';
      }
      return;
    }
    if (displayedPose === pose) return;
    displayedPose = pose;
    // Some pairs only deliver a heading about every 200 ms. Match the
    // visual interpolation to the stream cadence so the head keeps moving
    // between reports. This does not change the audio renderer's pose.
    const now = performance.now();
    const firstPose = lastPoseAt === 0;
    if (lastPoseAt && now - lastPoseAt < 450) {
      const gap = Math.max(36, Math.min(220, now - lastPoseAt));
      poseInterval = poseInterval ? poseInterval * .3 + gap * .7 : gap;
    } else {
      poseInterval = 120;
    }
    lastPoseAt = now;
    listener.style.setProperty('--room-pose-duration', `${firstPose ? 0 : Math.round(poseInterval)}ms`);
    // Unwrap the heading before CSS interpolation so moving through 180 degrees
    // continues across the rear seam instead of taking a full turn backwards.
    const delta = ((pose.yaw - lastAngle) % 360 + 540) % 360 - 180;
    lastAngle += delta;
    listener.style.transform = `rotate(${lastAngle}deg)`;
    const yaw = ((pose.yaw % 360 + 540) % 360) - 180;
    const degrees = Math.round(Math.abs(yaw) / 5) * 5;
    const label = degrees === 0 ? 'spatial.forward' : degrees === 180 ? 'spatial.behind' :
      yaw < 0 ? 'spatial.leftAngle' : 'spatial.rightAngle';
    setText(facing, t(label, { degrees }));
  }

  function render() {
    const d = current();
    const deviceState = d && live(d);
    const ready = !!d && deviceState?.ready === true;
    const data = store.spotifySpatial;
    renderedOwner = {
      id: d?.id, connectionId: deviceState?.connectionId ?? 0, ready, profileId: data?.profileId,
      source: data?.source ?? 'windowsMix', mode: data?.mode ?? 'stereo',
    };
    setAttr(center, 'title', t('room.recenterHint'));
    const roomSize = data?.immersion ?? 'natural';
    immersion.set(roomSize);
    level.set(data?.level ?? 'boost');
    const angle = data?.speakerAngle ?? 30;
    setText(speakerCaption, `${angle * 2}° · ${t(immersionLabels[roomSize])}`);
    spacing.set(spacingName(angle));
    if (angle !== lastSpeakerAngle) {
      lastSpeakerAngle = angle;
      setText(angleLabel, `${angle * 2}°`);
      setText(spread, `${angle * 2}°`);
      const rad = angle * Math.PI / 180;
      const dx = offset(angle), y = 128 - 92 * Math.cos(rad);
      diagram.style.setProperty('--room-dx', `${dx}px`);
      diagram.style.setProperty('--room-y', `${y}px`);
      diagram.style.setProperty('--room-angle', `${angle}deg`);
      const edge = `M${180 - dx} ${y}a92 92 0 0 1 ${2 * dx} 0`;
      setAttr(arc, 'd', edge);
      setAttr(stage, 'd', `${edge}L180 128Z`);
    }
    const app = data?.source ?? 'windowsMix';
    if (data?.apps) {
      const saved = data.profileId === d?.id ? data.rememberedSources ?? [] : [];
      const stamp = JSON.stringify([data.apps, saved, t('room.savedSource', { app: '' })]);
      if (stamp !== appListStamp) {
        appListStamp = stamp;
        picker.options[0].text = saved.includes('windowsMix')
          ? t('room.savedSource', { app: t('room.windowsMix') }) : t('room.windowsMix');
        while (picker.options.length > 1) picker.remove(1);
        for (const item of data.apps)
          picker.add(new Option(saved.includes(item.key) ? t('room.savedSource', { app: item.name }) : item.name, item.key));
      }
    }
    if (picker.value !== app) picker.value = app;
    picker.disabled = data?.status === 'starting';
    const player = app === 'windowsMix' ? t('room.windowsMix') :
      data?.apps?.find(item => item.key === app)?.name ?? picker.selectedOptions[0]?.text ?? '';
    const relevant = !data?.id || data.id === d?.id;
    const mode = ready && relevant ? data?.mode ?? 'stereo' : 'stereo';
    const state = ready && relevant ? data?.status ?? 'idle' : 'idle';
    const resumeMode = relevant ? data?.resumeMode : undefined;
    const canObserve = active && ready && store.windowVisible && !document.hidden;
    observe(canObserve ? d.id : null);
    const starting = state === 'starting';
    const saved = data?.profileId === d?.id && data?.rememberedSources?.includes(app) === true;
    setChecked(remember.input, saved);
    setDisabled(remember.input, !ready || starting || (!saved && (data?.rememberedSources?.length ?? 0) >= 24));
    const followEnabled = data?.profileId === d?.id && data?.followEnabled === true;
    const canFollow = data?.profileId === d?.id && (data?.rememberedSources ?? []).some(name => name !== 'windowsMix');
    setChecked(follow.input, followEnabled);
    setDisabled(follow.input, !ready || (!followEnabled && !canFollow));
    setText(follow.desc, t(canFollow ? 'follow.hint' : 'follow.noProfiles'));
    const wantsRoute = data?.savedMode === 'fixed' || data?.savedMode === 'tracked' || data?.savedEqualizer === true;
    const canRecall = !!ready && saved && !resumeMode && wantsRoute && (!relevant || !data?.routed ||
      data.savedMode !== mode || data.savedEqualizer !== data.pcEqEnabled);
    setHidden(recall, !canRecall && document.activeElement !== recall);
    setDisabled(recall, !canRecall || starting);
    if (!canRecall && document.activeElement === recall) { picker.focus(); setHidden(recall, true); }
    const supportsTracking = !!d && capsOf(d).has('sleepDetection');
    const selected = starting ? data?.startingMode ?? mode : resumeMode ?? mode;
    const mixHint = supportsTracking ? 'room.mixIdle' : 'room.mixFixed';
    modes.showItem('tracked', supportsTracking);
    modes.set(selected === 'tracked' && !supportsTracking ? 'fixed' : selected);
    modes.lock(!ready);
    modes.lockItem('tracked', !ready || !supportsTracking, null);
    modes.pause(starting);
    setAttr(diagram, 'data-offline', ready ? null : '');
    const media = store.nowPlaying;
    const routed = ready && data?.id === d.id && (data.routed ?? mode !== 'stereo');
    const formatKnown = routed && !!data?.inputChannels && !!data.inputSampleRate;
    setHidden(formatRow, !formatKnown);
    if (formatKnown) setText(inputFormat, t(data.inputChannels === 2 ? 'room.formatStereo' : 'room.formatChannels',
      { count: data.inputChannels!, rate: data.inputSampleRate! / 1000 }));
    const activePaths = routed ? data?.paths ?? [] : [];
    const mediaKey = media?.spatialSource === undefined && media?.app.toLowerCase() === 'spotify' ? 'spotify' : media?.spatialSource;
    const mediaPaths = mediaKey ? activePaths.filter(path => path.key === mediaKey) : [];
    const onWholeMix = app === 'windowsMix' && mediaPaths.length > 0 && mediaPaths.every(path => path.path === 'spatial');
    const track = ready && relevant && media && (mediaKey === app || onWholeMix) ? media : null;
    const selectable = new Set(data?.apps?.map(item => item.key));
    const stamp = JSON.stringify([activePaths, app, [...selectable], labelsVersion]);
    setHidden(routes, !activePaths.length);
    if (stamp !== previousPaths) {
      previousPaths = stamp;
      routes.replaceChildren(...activePaths.map(({ key, app: name, output, path }) => (
        <li>
          <span>{name}</span>
          <small>{t(`room.path.${path}`, { output })}</small>
          {app !== 'windowsMix' && path === 'direct' && key && key !== app && selectable.has(key)
            ? <button type="button" class="wp-link" l:text="room.useAsSource"
                aria-label={t('room.useSourceNamed', { app: name })}
                onclick={() => selectSource(key)} /> : ''}
        </li>
      )));
    }
    const bypass = activePaths.some(item => item.path === 'direct');
    setText(pathsHint, t(app === 'windowsMix' ? 'room.path.defaultHint' : 'room.path.appHint'));
    const separate = bypass || (app === 'windowsMix' && activePaths.some(item => item.path === 'other'));
    // Windows can send two streams from the same player to different endpoints.
    // Only attribute a bypass to a named player when every matching stream is outside Parity.
    const inspectPaths = media?.playing && mediaPaths.length ? mediaPaths :
      state === 'waiting' ? activePaths : [];
    const bypassedMix = app === 'windowsMix' && mode !== 'stereo' && !resumeMode &&
      (state === 'playing' || state === 'waiting') && inspectPaths.length > 0 &&
      inspectPaths.every(item => item.path !== 'spatial');
    const firstPath = inspectPaths[0];
    const onePlayer = bypassedMix && !!firstPath.key && inspectPaths.every(item => item.key === firstPath.key);
    setHidden(statusMixer, !bypassedMix);
    setHidden(pathsMixer, !separate || app !== 'windowsMix' || bypassedMix);
    setHidden(pathsHint, !separate);
    setHidden(streamStatus, !separate);
    setHidden(sourceCaption, separate);
    setText(sourceCaption, player);
    if (separate) setText(streamStatus, t('room.bypass'));
    const canTest = routed && mode !== 'stereo' && !starting && !resumeMode;
    setHidden(check, !canTest);
    setAttr(check, 'title', t('room.testSequence'));
    setAttr(check, 'aria-description', t('room.testSequence'));
    const currentOutput = store.playbackOutput?.id === d?.id ? store.playbackOutput?.defaultOutput : null;
    const playerOutput = store.spotifyOutput?.id === d?.id ? store.spotifyOutput : null;
    const stereoOutput = app === 'windowsMix' ? currentOutput ?? playerOutput : playerOutput;
    const pairOutputSelected = routed || stereoOutput?.onPair === true;
    const outputName = !ready ? t('status.notConnected') : pairOutputSelected ? d.name : stereoOutput?.name ??
      t(track || app === 'windowsMix' ? 'room.noActiveOutput' : 'room.standbyOutput', { player });
    // A chosen source can be idle or bypass the bridge. Only describe an active route
    // once the stream is flowing, including the Windows mix with several players.
    const signalRoute = routed && state === 'playing' && !bypassedMix && !resumeMode && player
      ? t('room.signalRoute', { source: player, output: outputName }) : outputName;
    setText(outputCaption, signalRoute);
    setAttr(outputCaption, 'title', signalRoute);
    setText(output, signalRoute);
    const liveRoute = routed && !resumeMode && !bypassedMix;
    setText(source, track?.title ? [track.title, track.artist].filter(Boolean).join(' · ') : '');
    setHidden(source, !track?.title);
    // A saved or requested mode may differ from the renderer during a
    // handoff, tracking fallback, or output change.
    const preview = setup.open && ready && relevant && mode === 'stereo' && state === 'idle' && !resumeMode;
    setHidden(changeSource, !ready || !!resumeMode || preview ||
      !(state === 'noPlayer' || state === 'failed' || (mode === 'stereo' && (state === 'idle' || state === 'playing'))));
    const tracking = liveRoute && mode === 'tracked' && (state === 'playing' || state === 'waiting');
    const spatial = liveRoute && mode !== 'stereo' && !starting;
    setAttr(diagram, 'data-mode', tracking ? 'tracked' : spatial || preview ? 'fixed' : 'stereo');
    const adjustable = (spatial || preview) && roomAvailable(renderedOwner);
    if (drag && (!adjustable || !canAdjust(drag.owner))) endDrag();
    setText(dragHint, t(adjustable ? 'room.dragSpeaker' : 'room.spacingHint'));
    setAttr(dial, 'role', adjustable ? 'slider' : null);
    setAttr(dial, 'tabindex', adjustable ? '0' : null);
    setAttr(dial, 'title', adjustable ? t('room.dragSpeaker') : null);
    setAttr(dial, 'aria-label', adjustable ? t('room.spacing') : null);
    setAttr(dial, 'aria-valuemin', adjustable ? '40' : null);
    setAttr(dial, 'aria-valuemax', adjustable ? '110' : null);
    setAttr(dial, 'aria-valuenow', adjustable ? String(angle * 2) : null);
    setAttr(dial, 'aria-valuetext', adjustable ? `${t(`room.${spacingName(angle)}`)} · ${angle * 2}°` : null);
    const title: LabelKey | null = !ready || resumeMode || starting ? null :
      bypassedMix ? 'room.bypass' : preview ? 'room.setupPreview' :
      state === 'waiting' ? 'room.ready' :
      spatial ? tracking ? 'room.trackingActive' : 'room.fixedActive' :
      mode === 'stereo' && (state === 'idle' || state === 'playing') ? 'room.stereoOutput' : null;
    setHidden(headline, !title);
    if (title) setText(headline, t(title));
    setAttr(headline, 'data-live', spatial && state === 'playing' ? '' : null);
    const playing = mode === 'stereo' ? 'room.stereo' : mode === 'tracked' ? 'room.playingTracked' : 'room.playingFixed';
    const pairIsDefault = currentOutput?.onPair === true;
    const showOutputAction = ready && !pairIsDefault &&
      (state === 'usePairDefault' || (state === 'outputChanged' && app === 'windowsMix'));
    const canSwitchOutput = showOutputAction && !!store.otherOutput && store.outputAction !== 'settings';
    setText(status, preview ? t(supportsTracking ? 'room.previewHint' : 'room.previewFixedHint') :
      bypassedMix ? t(onePlayer ? 'room.bypassPlayer' : 'room.bypassApps', { app: firstPath.app }) :
      t(starting ? 'spotify.starting' : resumeMode ? data?.resumeReason === 'reconnectingAudio'
      ? 'room.reconnectRecoveryDetail' : 'room.callRecoveryDetail' : !ready ? 'audioMotion.connect' : state === 'playing' ? playing :
      state === 'idle' ? app === 'windowsMix' ? mixHint : 'room.stereo' :
      state === 'usePairDefault' && pairIsDefault ? mixHint :
      state === 'waiting' && bypass ? 'room.directWaiting' :
      state === 'waiting' && app === 'windowsMix' ? 'room.mixWaiting' : `spotify.${state}`, { player }));
    setHidden(pairOutput, !canSwitchOutput);
    setDisabled(pairOutput, store.outputAction === 'switching');
    setText(pairOutput, t(store.outputAction === 'switching' ? 'home.switchingOutput' : 'diagnostics.useAirPods'));
    setHidden(soundSettings, !showOutputAction || canSwitchOutput);
    setText(cancelResume, t(starting ? 'home.cancel' : 'room.cancelResume'));
    setHidden(cancelResume, !starting && !resumeMode);
    setHidden(retryTracking, state !== 'noMotion' || !canObserve);
    paintLevels();
    paintPose();
  }
  const visibility = () => render();
  const diagramObserver = new IntersectionObserver(entries => {
    if (!active) return;
    diagramVisible = entries[entries.length - 1].isIntersecting;
    observe(observer);
    if (diagramVisible) {
      paintLevels();
      paintPose();
    } else {
      lastPoseAt = 0;
    }
  });
  return {
    el, routing, immersion: immersion.el, outputCaption, render, paintPose, paintLevels,
    enter() {
      active = true;
      diagramObserver.observe(diagram);
      document.addEventListener('visibilitychange', visibility);
    },
    leave() {
      endDrag();
      active = diagramVisible = false;
      diagramObserver.disconnect();
      document.removeEventListener('visibilitychange', visibility);
      observe(null);
    },
  };
};
