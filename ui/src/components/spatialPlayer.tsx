import { createSegmented } from './segmented';
import { roomListener } from './spotifySpatial';
import { SpatialStage, channelLayout, type ReferencePosition, type ReferenceSound } from './spatialStage';
import { setAttr, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { t, type LabelKey } from '../i18n';
import { Icon } from '../icons';
import { capsOf, current, live, store } from '../state';
import type { DeviceId } from '../protocol';

type Mode = 'stereo' | 'fixed' | 'tracked';
let nextRequest = 0;

type Playback = { stage: SpatialStage; id: DeviceId; request: number; playing: boolean };

export const createSpatialPlayer = () => {
  let mode: Mode = 'fixed';
  let session: Playback | null = null;
  let source: ReferenceSound | File = 'voice';
  let message: LabelKey = 'spatial.description';
  let timer: number | undefined;
  let primary!: HTMLButtonElement;
  let primaryLabel!: HTMLSpanElement;
  let useStereo!: HTMLButtonElement;
  let sourceRow!: HTMLDivElement;
  let center!: HTMLButtonElement;
  let route!: HTMLButtonElement;
  let sourceSelect!: HTMLSelectElement;
  let fileOption!: HTMLOptionElement;
  let selectedFile: File | null = null;
  let status!: HTMLParagraphElement;
  let picker!: HTMLInputElement;
  let placementRow!: HTMLDivElement;
  let listener!: SVGSVGElement;
  let position: ReferencePosition = 'front';
  let facing!: HTMLDivElement;
  let needle!: HTMLSpanElement;
  let heading!: HTMLElement;
  let tourHead!: SVGSVGElement;
  let tourCounter!: HTMLElement;
  let tourPosition!: HTMLElement;
  let tourTimer: number | undefined;
  let tourAngle = 0;
  let displayedAngle = 0;
  let lastPoseAt = 0;
  let poseInterval = 0;
  const positions = ['tour.center', 'tour.frontRight', 'tour.right', 'tour.rearRight',
    'tour.rearLeft', 'tour.left', 'tour.frontLeft', 'tour.sub'] as const;
  const dots = positions.map(() => <span aria-hidden="true" /> as HTMLSpanElement);
  const tourPanel = (
    <div class="wp-room-tour" hidden>
      <div class="wp-room-tour__dial" aria-hidden="true">
        <svg ref={tourHead} viewBox="-40 -40 80 80">{roomListener()}</svg>
      </div>
      <div>
        <span ref={tourCounter} />
        <strong ref={tourPosition} />
      </div>
    </div>
  ) as HTMLDivElement;
  tourHead.parentElement!.append(...dots);

  function tourTick() {
    clearTimeout(tourTimer);
    if (tourPanel.hidden) return;
    const step = session?.playing ? session.stage.tourStep() : null;
    const index = step?.index ?? -1;
    setText(tourCounter, index < 0 ? '7.1' : (index + 1) + ' / ' + positions.length);
    setText(tourPosition, t(index < 0 ? 'tour.title' : positions[index]));
    dots.forEach((dot, i) => dot.classList.toggle('is-active', index === i));
    const angle = store.spotifySpatial?.speakerAngle ?? 30;
    if (tourAngle !== angle) {
      tourAngle = angle;
      [0, angle, 90, 145, 215, 270, 360 - angle, 180].forEach((bearing, i) => {
        dots[i].style.setProperty('--bearing', bearing + 'deg');
      });
    }
    if (step) tourTimer = window.setTimeout(tourTick, step.nextMs);
  }

  const mixActive = () => !!store.spotifySpatial?.resumeMode || (store.spotifySpatial?.source === 'windowsMix' &&
    (store.spotifySpatial.mode !== 'stereo' || store.spotifySpatial.status === 'starting'));

  function stop(reason: LabelKey = 'spatial.description') {
    const previous = session;
    session = null;
    clearTimeout(timer);
    if (previous) {
      if (previous.request) post({ type: 'stopSpatialMotion', id: previous.id, request: previous.request });
      previous.stage.close();
    }
    message = reason;
    paint();
  }

  function beginTracking(owner: Playback) {
    owner.request = ++nextRequest;
    message = 'spatial.calibrate';
    timer = window.setTimeout(() => { if (session === owner) continueFixed(owner, 'spatial.noSignal'); }, 9000);
    post({ type: 'startSpatialMotion', id: owner.id, request: owner.request });
  }

  function continueFixed(owner: Playback, reason: LabelKey) {
    clearTimeout(timer);
    const request = owner.request;
    owner.request = 0;
    mode = 'fixed';
    owner.stage.setMode(mode);
    owner.stage.pose(0, 0);
    message = reason;
    if (request) post({ type: 'stopSpatialMotion', id: owner.id, request });
    paint();
  }

  async function start() {
    if (session) { stop(); return; }
    const d = current();
    if (!d || !live(d)?.ready || store.otherOutput || mixActive()) return;
    let owner: Playback | undefined;
    try {
      const prefs = store.spotifySpatial;
      owner = { stage: new SpatialStage(prefs?.speakerAngle, prefs?.level, prefs?.immersion),
        id: d.id, request: 0, playing: false };
      session = owner;
      message = 'quick.starting';
      paint();
      // A suspended device or stalled decoder need not reject its promise.
      // Close this graph and leave Play available for a fresh attempt.
      timer = window.setTimeout(() => {
        if (session === owner && !owner.playing) stop('spatial.fileError');
      }, 10000);
      await owner.stage.context.resume();
      if (session !== owner) return;
      owner.stage.setMode(mode);
      owner.stage.placeReference(position);
      await owner.stage.play(source, () => { if (session === owner) stop(); },
        () => { if (session === owner) stop('spatial.fileError'); });
      if (session !== owner) return;
      clearTimeout(timer);
      owner.playing = true;
      if (mode === 'tracked') beginTracking(owner);
      else message = mode === 'fixed' ? 'spatial.fixedPlaying' : 'spatial.stereoPlaying';
      paint();
    } catch { if (!owner || owner === session) stop('spatial.fileError'); }
  }

  const modes = createSegmented<Mode>({
    name: 'spatialMode', legend: 'room.previewMode',
    items: [{ value: 'stereo', label: 'spatial.stereo' }, { value: 'fixed', label: 'spatial.fixed' }, { value: 'tracked', label: 'spatial.tracked' }],
    onChange(value) {
      if (mode === value) return;
      mode = value;
      const owner = session;
      if (owner) {
        owner.stage.setMode(mode);
        if (!owner.playing) { paint(); return; }
        clearTimeout(timer);
        if (owner.request) post({ type: 'stopSpatialMotion', id: owner.id, request: owner.request });
        owner.request = 0;
        owner.stage.pose(0, 0);
        if (mode === 'tracked') beginTracking(owner);
        else {
          message = mode === 'fixed' ? 'spatial.fixedPlaying' : 'spatial.stereoPlaying';
        }
      } else message = 'spatial.description';
      paint();
    },
  });

  const placement = createSegmented<ReferencePosition>({
    name: 'spatialReferencePosition', legend: 'spatial.referencePosition',
    items: [{ value: 'left', label: 'battery.left' }, { value: 'front', label: 'spatial.front' },
      { value: 'right', label: 'battery.right' }, { value: 'rear', label: 'spatial.rear' }],
    onChange(value) {
      position = value;
      session?.stage.placeReference(value);
    },
  });

  // The reference direction stays in the room while the head turns. Keep
  // native radio navigation, with each label on its physical side.
  placement.el.classList.add('wp-spatial__map');
  placement.el.append(
    <svg class="wp-spatial__bearing" viewBox="-60 -60 120 120" aria-hidden="true">
      <path d="M-14-51Q0-57 14-51M-9-43Q0-47 9-43" />
    </svg>,
    <svg ref={listener} viewBox="-60 -60 120 120" aria-hidden="true">
      {roomListener()}
    </svg>,
  );
  const el = (
    <section class="wp-group wp-spatial">

      <div class="wp-list wp-spatial__card">
        <div class="wp-spatial__preview-mode">
          <span l:text="room.previewMode" />
          {modes.el}
        </div>
        <div class="wp-spatial__source" ref={sourceRow}>
          <label class="wp-spatial__source-select">
            <span l:text="spatial.sourceLabel" />
            <select class="wp-listen-card__source" ref={sourceSelect} onchange={() => {
              stop();
              source = sourceSelect.value === 'file' && selectedFile ? selectedFile :
                sourceSelect.value === 'tap' ? 'tap' : sourceSelect.value === 'tour' ? 'tour' : 'voice';
              if (source === 'tour') SpatialStage.prepareTour();
              paint();
            }}>
              <option value="voice" l:text="spatial.voice" />
              <option value="tour" l:text="tour.title" />
              <option value="tap" l:text="spatial.sample" />
              <option value="file" ref={fileOption} hidden />
            </select>
          </label>
          <button type="button" class="wp-link" l:text="spatial.openFile" onclick={() => picker.click()} />
          <input ref={picker} type="file" hidden onchange={() => {
            const next = picker.files?.[0];
            if (next) {
              stop();
              selectedFile = source = next;
              fileOption.textContent = next.name;
              void channelLayout(next).then(layout => {
                if (layout && selectedFile === next)
                  fileOption.textContent = layout.split(' ')[0] + ' · ' + next.name;
              }).catch(() => { /* The player reports unreadable files when Play is pressed. */ });
              fileOption.hidden = false;
              sourceSelect.value = 'file';
              picker.value = '';
              paint();
            }
          }} />
        </div>
        {tourPanel}
        <div class="wp-spatial__placement" ref={placementRow}>
          <span l:text="spatial.referencePosition" />
          {placement.el}
        </div>
        <div class="wp-spatial__facing" ref={facing} hidden>
          <span class="wp-spatial__dial" aria-hidden="true"><span ref={needle} /></span>
          <span l:text="spatial.facing" /><strong ref={heading} />
        </div>
        <p class="wp-row__desc" role="status" ref={status} />
        <div class="wp-spatial__actions">
          <button type="button" class="wp-btn wp-btn--primary wp-spatial__play" ref={primary} onclick={() => void start()}>
            <Icon name="play" /><span ref={primaryLabel} />
          </button>
          <button type="button" class="wp-btn wp-btn--secondary" ref={useStereo} hidden l:text="room.switchStereo"
            onclick={() => {
              const d = current();
              if (d && mixActive()) post({ type: 'spotifySpatialMode', id: d.id, name: 'stereo' });
            }} />
          <button type="button" class="wp-btn wp-btn--secondary" ref={center} onclick={() => {
            if (session?.request) post({ type: 'centerSpatialMotion', id: session.id, request: session.request });
          }}><Icon name="locator" /><span l:text="spatial.center" /></button>
          <button type="button" class="wp-link" ref={route} l:text="home.changeOutput"
            onclick={() => post({ type: 'openSoundSettings' })} />
        </div>
      </div>
    </section>
  ) as HTMLElement;

  picker.accept = "audio/*,.flac,.m4a,.wav,.mp3,.ogg";

  function paint() {
    const d = current();
    const ready = !!d && !!live(d)?.ready;
    const mismatch = ready && !!store.otherOutput;
    if (session && (!ready || session.id !== d?.id || mismatch || mixActive() || !store.windowVisible)) { stop(); return; }
    const prefs = store.spotifySpatial;
    if (session && prefs) session.stage.configure(prefs.speakerAngle, prefs.level, prefs.immersion);
    const supports = !!d && capsOf(d).has('sleepDetection');
    if (!supports && mode === 'tracked') mode = 'fixed';
    modes.showItem('tracked', supports);
    modes.set(mode);
    placement.set(position);
    const occupied = ready && mixActive();
    setHidden(modes.el.parentElement!, occupied);
    setHidden(sourceRow, occupied);
    setHidden(primary, occupied);
    setHidden(useStereo, !occupied);
    setDisabled(useStereo, store.spotifySpatial?.status === 'starting');
    setHidden(placementRow, occupied || typeof source !== 'string' || mode === 'stereo' || source === 'tour');
    setHidden(tourPanel, occupied || source !== 'tour');
    tourTick();
    modes.lockItem('tracked', !supports || !ready, null);
    setText(primaryLabel, t(session?.playing ? 'spatial.stop' : session ? 'home.cancel' : 'spatial.play'));
    setAttr(primary, 'data-playing', session?.playing ? '' : null);
    setAttr(primary, 'data-starting', session && !session.playing ? '' : null);
    setDisabled(primary, !ready || mismatch || mixActive());
    const tracking = !!session?.request && message === 'spatial.trackedPlaying';
    if (!tracking && lastPoseAt) {
      displayedAngle = lastPoseAt = poseInterval = 0;
      el.style.setProperty('--room-pose-duration', '0ms');
      needle.style.transform = listener.style.transform = tourHead.style.transform = '';
    }
    setAttr(center, 'title', t('room.recenterHint'));
    setHidden(center, !tracking);
    setHidden(facing, !tracking);
    setHidden(route, !mismatch);
    const info: LabelKey = message === 'spatial.description'
      ? (source === 'tour' ? 'tour.hint' : mode === 'tracked' ? 'spatial.trackedPlaying' : mode === 'fixed' ? 'spatial.fixedPlaying' : 'spatial.stereoPlaying')
      : message;
    setText(status, !ready ? t('audioMotion.connect') : mixActive() ? t('spatial.mixAudition') : mismatch ? t('spatial.output', { name: store.otherOutput! }) : t(info));
  }

  function updatePose() {
    const pose = store.spatialPose;
    const owner = session;
    if (!store.windowVisible && owner) { stop(); return; }
    if (!owner?.request || !pose || pose.id !== owner.id || pose.request !== owner.request) return;
    if (pose.status === 'ready') {
      const yaw = pose.yaw;
      if (!Number.isFinite(yaw) || !Number.isFinite(pose.pitch) || !Number.isFinite(pose.roll ?? 0)) return;
      clearTimeout(timer);
      owner.stage.pose(yaw, pose.pitch, pose.roll ?? 0);
      const turn = ((yaw % 360 + 540) % 360) - 180;
      const degrees = Math.round(Math.abs(turn) / 5) * 5;
      const key = degrees === 180 ? 'spatial.behind' : degrees === 0 ? 'spatial.forward' :
        turn < 0 ? 'spatial.leftAngle' : 'spatial.rightAngle';
      // Match the live room's interpolation and take the short path across ±180°.
      const now = performance.now();
      const gap = now - lastPoseAt;
      if (lastPoseAt && gap < 450) {
        poseInterval = poseInterval * .3 + Math.max(36, Math.min(220, gap)) * .7;
      } else poseInterval = 120;
      el.style.setProperty('--room-pose-duration', lastPoseAt ? `${Math.round(poseInterval)}ms` : '0ms');
      lastPoseAt = now;
      displayedAngle += ((turn - displayedAngle) % 360 + 540) % 360 - 180;
      needle.style.transform = `rotate(${displayedAngle}deg)`;
      listener.style.transform = needle.style.transform;
      tourHead.style.transform = needle.style.transform;
      setText(heading, t(key, { degrees }));
      if (message !== 'spatial.trackedPlaying') {
        message = 'spatial.trackedPlaying';
        paint();
      }
    } else if (pose.status === 'waiting' || pose.status === 'calibrating') {
      if (message !== 'spatial.calibrate') {
        message = 'spatial.calibrate';
        paint();
      }
    } else {
      continueFixed(owner, pose.status === 'unavailable' ? 'spatial.busy' : 'spatial.noSignal');
    }
  }

  document.addEventListener('visibilitychange', () => { if (document.hidden && session) stop(); });
  return { el, render: paint, updatePose, leave: () => stop() };
};
