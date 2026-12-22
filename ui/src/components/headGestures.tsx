import { createSwitch } from './common';
import { capsOf, current, live, store } from '../state';
import { setAttr, setChecked, setDisabled, setHidden, setText } from '../dom';
import { t } from '../i18n';
import { post } from '../host';
import { Icon } from '../icons';
import type { DeviceId, GestureAction, GestureSensitivity, HeadMotion } from '../protocol';
import type { Ctx } from '../pages/page';
import { gesturePadOffset } from './gesturePad';

const isActive = (head: HeadMotion | null): head is HeadMotion =>
  !!head && (head.status === 'waiting' || head.status === 'calibrating' || head.status === 'ready');

export const createHeadGestures = (ctx: Ctx) => {
  let group!: HTMLElement;
  let status!: HTMLParagraphElement;
  let feedback!: HTMLParagraphElement;
  let practice!: HTMLButtonElement;
  let stopping = false;
  let stoppingPractice = false;
  let startingPractice: HeadMotion | null = null;
  let practiceStopSent = false;
  let stage!: HTMLDivElement;
  let sessionPanel!: HTMLDivElement;
  let shortcutStatus!: HTMLSpanElement;
  let lesson!: HTMLDivElement;
  let safeNote!: HTMLParagraphElement;
  let align!: HTMLButtonElement;
  let lessonSteps!: HTMLDivElement;
  let guidance!: HTMLDivElement;
  let direction!: HTMLElement, detail!: HTMLElement, padLabel!: HTMLSpanElement;
  let nodLesson!: HTMLDivElement;
  let shakeLesson!: HTMLDivElement;
  let sensitivity!: HTMLSelectElement;
  let cursor!: HTMLSpanElement;
  let nodCount!: HTMLElement, shakeCount!: HTMLElement;
  let practiceNods = 0, practiceShakes = 0, counted = -1;
  let practiceSession: DeviceId | null = null;
  let lastDetected: 'nod' | 'shake' | null = null;
  let lastPadPosition = '';
  const actions = ['playPause', 'pause', 'next', 'previous', 'transparency', 'noiseCancellation', 'none'] as const;
  function actionSelect(gesture: 'nod' | 'shake') {
    const select = (
      <select class="wp-gesture-binding" l:aria-label={gesture === 'nod' ? 'hub.nodAction' : 'hub.shakeAction'}
        onchange={() => {
          const value = select.value as GestureAction;
          store[gesture === 'nod' ? 'nodAction' : 'shakeAction'] = value;
          post({ type: 'setGestureBinding', name: gesture, value });
          ctx.update('gesture');
        }} />
    ) as HTMLSelectElement;
    for (const action of actions) select.append(<option value={action} l:text={`hub.action.${action}` as const} />);
    return select;
  }
  const nod = actionSelect('nod');
  const shake = actionSelect('shake');
  const start = (playback: boolean) => {
    const d = current();
    if (!d || !live(d)?.ready || stopping || startingPractice) return;
    const head = store.headMotion;
    const active = isActive(head) && head.id === d.id;
    if (active && (playback || (head.practicing ?? !head.playback))) return;
    const shortcuts = active && head.playback;
    store.headMotion = { id: d.id, status: 'waiting', samples: 0, gesture: null,
      playback: playback || !!shortcuts, practicing: !playback, count: 0, pitch: 0, yaw: 0 };
    startingPractice = playback ? null : store.headMotion;
    practiceStopSent = false;
    post({ type: 'startHeadMotion', id: d.id, name: playback ? 'playback' : undefined });
    ctx.update('features');
  };
  const stop = (practicing = false) => {
    if (stopping || (practicing && practiceStopSent)) return;
    stopping = true;
    stoppingPractice = practicing;
    if (practicing) practiceStopSent = true;
    post({ type: 'stopHeadMotion' });
    ctx.update('gesture');
  };
  const remote = createSwitch('gesture-shortcuts', enabled => {
    const head = store.headMotion;
    if (startingPractice || (isActive(head) && (head.practicing ?? !head.playback))) {
      ctx.update('gesture');
      return;
    }
    if (enabled) start(true);
    else stop();
  });
  const el = (
    <section class="wp-group wp-gesture-remote" ref={group}>
      <h2 class="wp-group__title" l:text="hub.mediaGestures" />
      <div class="wp-gesture-deck">
        <div class="wp-gesture-trainer" ref={sessionPanel}>
          <div class="wp-gesture-practice-head">
            <div>
              <h3 l:text="hub.practiceTitle" />
              <p role="status" ref={status} />
            </div>
            <button class="wp-btn wp-btn--secondary wp-practice-start" type="button" ref={practice} onclick={() => {
              if (stopping) return;
              if (sessionPanel.hasAttribute('data-practicing')) stop(true);
              else start(false);
            }} />
          </div>
          <div class="wp-gesture-lesson" ref={lesson} hidden>
            <div class="wp-gesture-field" aria-hidden="true">
              <span ref={padLabel} />
              <div class="wp-motion-card__pad wp-gesture-pad" ref={stage}>
                <span class="wp-gesture-reticle" />
                <span class="wp-motion-card__dot" ref={cursor} />
              </div>
            </div>
            <div class="wp-gesture-lesson-steps" ref={lessonSteps}>
              <span class="wp-gesture-recognized" l:text="controls.practiceCount" />
              <div class="wp-gesture-lesson-step" ref={nodLesson}>
                <Icon name="nod" />
                <div><strong l:text="hub.nod" /><span l:text="controls.practiceNod" /></div>
                <strong class="wp-practice-count" ref={nodCount} />
              </div>
              <div class="wp-gesture-lesson-step" ref={shakeLesson}>
                <Icon name="shake" />
                <div><strong l:text="hub.shake" /><span l:text="controls.practiceShake" /></div>
                <strong class="wp-practice-count" ref={shakeCount} />
              </div>
            </div>
            <div class="wp-gesture-align" ref={guidance} role="status" hidden>
              <strong ref={direction} />
              <span ref={detail} />
              <div aria-hidden="true"><i /><i /><i /></div>
            </div>
          </div>
          <p class="wp-sr" role="status" ref={feedback} hidden />
          <div class="wp-gesture-practice-footer">
            <p class="wp-gesture-safe" ref={safeNote} l:text="controls.practiceSafe" hidden />
            <button type="button" class="wp-link wp-focusable" ref={align} hidden onclick={() => {
              const head = store.headMotion;
              const device = current();
              if (!device || !live(device)?.ready || !head?.practicing || !head.practiceId ||
                  head.id !== device.id || head.status !== 'ready' || stopping || startingPractice) return;
              post({type: 'alignHeadMotion', id: device.id, request: head.practiceId,
                name: guidance.hidden ? 'start' : 'cancel'});
            }} />
          </div>
        </div>
        <div class="wp-gesture-shortcuts">
          <div class="wp-gesture-enable">
            <div>
              <span id="gesture-shortcuts" l:text="hub.gestureShortcuts" />
              <span role="status" ref={shortcutStatus} />
            </div>
            {remote.el}
          </div>
          <div class="wp-gesture-bindings">
            <div><Icon name="nod" /><strong l:text="hub.nod" />{nod}</div>
            <div><Icon name="shake" /><strong l:text="hub.shake" />{shake}</div>
          </div>
        </div>
        <div class="wp-gesture-sensitivity">
          <label for="gesture-sensitivity" l:text="hub.sensitivity" />
          <select id="gesture-sensitivity" class="wp-gesture-binding" ref={sensitivity}
            aria-describedby="gesture-sensitivity-hint" onchange={() => {
              const value = sensitivity.value as GestureSensitivity;
              store.gestureSensitivity = value;
              post({type:'setGestureSensitivity', value});
              ctx.update('gesture');
            }}>
            <option value="low" l:text="hub.sensitivityLow" />
            <option value="normal" l:text="hub.sensitivityNormal" />
            <option value="high" l:text="hub.sensitivityHigh" />
          </select>
          <p id="gesture-sensitivity-hint" l:text="hub.sensitivityHint" />
        </div>
      </div>
    </section>
  ) as HTMLElement;
  const render = () => {
    const d = current();
    if (!d) return;
    const st = live(d);
    const supported = capsOf(d).has('sleepDetection');
    setHidden(group, !supported);
    if (!supported) return;
    if (nod.value !== store.nodAction) nod.value = store.nodAction;
    if (shake.value !== store.shakeAction) shake.value = store.shakeAction;
    if (sensitivity.value !== store.gestureSensitivity) sensitivity.value = store.gestureSensitivity;
    const modesAvailable = capsOf(d).has('listeningMode');
    for (const select of [nod, shake]) {
      for (const option of select.options) {
        if (option.value === 'transparency' || option.value === 'noiseCancellation') {
          option.disabled = !modesAvailable;
          option.hidden = !modesAvailable && option.value !== select.value;
        }
      }
    }
    const assigned = [nod, shake].some(select => select.value !== 'none' && !select.selectedOptions[0]?.disabled);
    const ready = st?.ready === true;
    const wearing = st?.ear.left === 'inEar' && st?.ear.right === 'inEar';
    const head = store.headMotion?.id === d.id && ready ? store.headMotion : null;
    const active = isActive(head);
    const idle = !head || head.status === 'stopped' || head.status === 'finished';
    const reportedPractice = active && (head.practicing ?? !head.playback);
    // An older playback report may arrive before Start is acknowledged. Keep
    // the practice intent until motion acknowledges it or the session ends.
    if (startingPractice && (!active || head.id !== startingPractice.id ||
        (head !== startingPractice && (reportedPractice || practiceStopSent)))) startingPractice = null;
    const practicing = active && (reportedPractice || !!startingPractice);
    const alignment = practicing && !startingPractice && !stopping ? head.alignment : null;
    const step = alignment === 'center' || alignment === 'lift' || alignment === 'return' ? alignment : null;
    const shortcutsActive = active && head.playback;
    if (practicing && practiceStopSent) stopping = stoppingPractice = true;
    else if (!active || (stoppingPractice && !practicing)) stopping = stoppingPractice = false;
    const failed = !!head && !active && !idle;
    const motionHint = head?.status === 'spatialBusy' ? 'hub.spatialBusy' :
      head ? `audioMotion.head.${head.status}` as const : 'controls.practiceIntro';
    const hint = stopping && stoppingPractice ? 'hub.stopping' :
      !ready ? 'controls.gestureOffline' : failed ? motionHint :
      startingPractice ? 'audioMotion.head.waiting' :
      practicing && head.status !== 'ready' ? motionHint :
      step ? 'controls.alignIntro' : alignment === 'saved' ? 'controls.alignSaved' :
      alignment === 'unsaved' ? 'controls.alignUnsaved' : alignment === 'retry' ? 'controls.alignRetry' :
      practicing ? 'controls.practiceCenter' : 'controls.practiceIntro';
    const shortcutHint = stopping && !stoppingPractice ? 'hub.stopping' :
      practicing && shortcutsActive ? 'hub.practicePausedShortcuts' :
      active && shortcutsActive ? head.status === 'ready' ? 'hub.remoteOn' : motionHint :
      !assigned ? 'hub.assignGesture' : !wearing && ready ? 'hub.wearBoth' : 'controls.shortcutsSaved';
    setAttr(sessionPanel, 'data-practicing', practicing ? 'true' : null);
    setHidden(lesson, !practicing);
    setHidden(safeNote, !practicing || shortcutsActive);
    setHidden(align, !practicing || !reportedPractice || !head.practiceId || !!startingPractice || stopping);
    setDisabled(align, head?.status !== 'ready');
    setText(align, t(step ? 'home.cancel' : 'controls.align'));
    setText(padLabel, t(step ? 'controls.alignTarget' : 'controls.practiceLive'));
    setHidden(guidance, !step);
    setAttr(lessonSteps, 'aria-hidden', step ? 'true' : null);
    setAttr(stage, 'data-align', step);
    if (step) {
      setAttr(guidance, 'data-step', step);
      setText(direction, t(`controls.align.${step}`));
      setText(detail, t(`controls.align.${step}Hint`));
    }
    setAttr(sessionPanel, 'data-failed', failed ? 'true' : null);
    if (practicing) {
      setAttr(stage, 'data-ready', head.status === 'ready' && !startingPractice ? 'true' : null);
      setAttr(stage, 'data-reduced', store.reduceMotion ? 'true' : null);
      const { x, y } = step ? { x: 0, y: step === 'lift' ? -24 : 0 } : gesturePadOffset(head.yaw, head.pitch);
      const position = `translate3d(${x}px,${y}px,0)`;
      if (lastPadPosition !== position) {
        cursor.style.transform = position;
        lastPadPosition = position;
      }
    }
    const result = head?.mediaResult;
    if (practiceSession !== (practicing ? d.id : null)) {
      practiceSession = practicing ? d.id : null;
      practiceNods = practiceShakes = 0;
      counted = -1;
      lastDetected = null;
      setText(feedback, '');
    }
    if (practicing) {
      if (reportedPractice && !startingPractice && head.gesture && head.status === 'ready' && head.count > counted) {
        counted = head.count;
        if (head.gesture === 'nod') practiceNods++;
        else if (head.gesture === 'shake') practiceShakes++;
        lastDetected = head.gesture;
      }
      setText(nodCount, String(practiceNods));
      setText(shakeCount, String(practiceShakes));
      setAttr(nodCount, 'aria-label', t('controls.practiceDetected', { count: practiceNods }));
      setAttr(shakeCount, 'aria-label', t('controls.practiceDetected', { count: practiceShakes }));
      setAttr(nodLesson, 'data-detected', practiceNods > 0 ? 'true' : null);
      setAttr(shakeLesson, 'data-detected', practiceShakes > 0 ? 'true' : null);
      const canPractice = head.status === 'ready' && !startingPractice && !step;
      setAttr(nodLesson, 'data-target', canPractice && !practiceNods ? 'true' : null);
      setAttr(shakeLesson, 'data-target', canPractice && practiceNods > 0 && !practiceShakes ? 'true' : null);
      setAttr(stage, 'data-target', !canPractice ? null : !practiceNods ? 'nod' : !practiceShakes ? 'shake' : null);
      if (lastDetected) setText(feedback, t(`audioMotion.${lastDetected}`, {
        count: lastDetected === 'nod' ? practiceNods : practiceShakes }));
    }
    setText(status, t(!alignment && practicing && !stopping && head.status === 'ready' && practiceNods && practiceShakes ?
      'controls.practiceSuccess' : hint));
    setText(shortcutStatus, t(shortcutsActive && !practicing && !stopping && result ? `hub.result.${result}` : shortcutHint));
    setHidden(feedback, !practicing || (!practiceNods && !practiceShakes));
    setChecked(remote.input, shortcutsActive && (!stopping || stoppingPractice));
    setDisabled(remote.input, !ready || practicing || stopping || (!shortcutsActive && (!wearing || !assigned)));
    setText(practice, t(practicing ? 'hub.stopPractice' : 'hub.practice'));
    setDisabled(practice, !ready);
    setAttr(practice, 'aria-disabled', stopping ? 'true' : null);
  };
  const leave = () => {
    practiceSession = null;
    const head = store.headMotion;
    if (isActive(head) && ((head.practicing ?? !head.playback) || startingPractice?.id === head.id)) {
      // A second Stop after the host resumes playback would disable the
      // shortcuts themselves. Button and navigation share one stop request.
      stop(true);
    }
  };
  return { el, render, leave };
};
