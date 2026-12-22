import { setAttr, setClass, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { labelsVersion, t } from '../i18n';
import type { DeviceId, State } from '../protocol';
import { capsOf, current, live, store } from '../state';
import type { Ctx } from '../pages/page';

export const listeningLimits = (st: State | null, singleBattery: boolean) => {
  if (!st || singleBattery) return { outOfEar: false, oneIn: false };
  const { left, right } = st.ear;
  const away = (ear: typeof left) => ear === 'out' || ear === 'inCase' || ear === 'disconnected';
  // An unreported ear or missing battery is common during attach. Only lock modes when the
  // wear readings actually establish a restriction.
  const outOfEar = away(left) && away(right);
  const oneIn = st.oneBudAnc !== true && ((left === 'inEar' && away(right)) || (right === 'inEar' && away(left)));
  return { outOfEar, oneIn };
};

let strengthRequest = 0;
export const createAdaptiveBalance = (ctx: Ctx, id: string, inline = false) => {
  let strengthInput!: HTMLInputElement;
  let strengthNotice!: HTMLParagraphElement;
  let strengthValue!: HTMLSpanElement;
  const feedback = <span class="wp-balance-feedback" aria-hidden="true" />;
  let strengthKey = '';
  let strengthPointer: { pointerId: number; id: DeviceId; connectionId: number } | null = null;
  let strengthPresets!: HTMLDivElement;
  const dragMatches = (device: DeviceId | undefined, connectionId: number | undefined) =>
    strengthPointer === null || strengthPointer.id === device && strengthPointer.connectionId === (connectionId ?? 0);
  const finishStrengthDrag = (event?: PointerEvent): void => {
    const drag = strengthPointer;
    if (!drag || event && drag.pointerId !== event.pointerId) return;
    el.classList.remove('is-dragging');
    strengthKey = '';
    // The range's change event follows pointerup. Keep its original connection through the release.
    requestAnimationFrame(() => {
      if (strengthPointer === drag) strengthPointer = null;
      ctx.update('nc');
    });
  };
  window.addEventListener('pointerup', finishStrengthDrag, true);
  window.addEventListener('pointercancel', finishStrengthDrag, true);
  window.addEventListener('blur', () => finishStrengthDrag());
  const showStrength = (value: number | null): void => {
    strengthInput.style.setProperty('--v', `${value ?? 50}%`);
    setAttr(strengthInput, 'data-known', value === null ? 'false' : null);
    const label = value === null ? t('nc.strengthUnknown') : value === 50 ? t('nc.balanced') :
      t(value < 50 ? 'nc.towardTransparency' : 'nc.towardCancellation', { value });
    setAttr(strengthInput, 'aria-valuetext', label);
    if (inline) {
      setText(feedback, value === null ? '' : t(value === 50 ? 'nc.balanced' : value < 50 ? 'nc.moreSound' : 'nc.lessSound'));
      el.parentElement?.style.setProperty('--balance-position', String((value ?? 50) / 100));
      return;
    }
    setText(strengthValue, value === null ? '—' : value === 50 ? t('nc.balanced') : t('nc.balancePercent', { value }));
    setHidden(strengthValue, value === 50);
    for (const button of Array.from(strengthPresets.children)) {
      setAttr(button, 'aria-pressed', String(value !== null && Number(button.getAttribute('value')) === value));
    }
  };
  const applyStrength = (value: number, fromSlider = false): void => {
    const d = current();
    const st = d ? live(d) : null;
    if (!d || !st?.ready || st.listeningMode !== 'adaptive' || strengthInput.disabled) return;
    if (fromSlider && !dragMatches(d.id, st.connectionId)) {
      strengthKey = '';
      ctx.update('nc');
      return;
    }
    const connectionId = st.connectionId ?? 0;
    strengthInput.value = String(value);
    showStrength(value);
    const pending = store.adaptiveStrengthResult;
    if (pending?.id === d.id && pending.connectionId === connectionId && pending.status === 'pending' && pending.value === value) return;
    const request = ++strengthRequest;
    store.adaptiveStrengthResult = { id: d.id, connectionId, request, status: 'pending', value };
    post({ type: 'setAdaptiveStrength', id: d.id, connectionId, request, value });
    ctx.update('nc');
  };

  const input = (
    <input class={inline ? 'wp-mode-balance__input' : 'wp-slider__input'}
      id={id} type="range" min="0" max="100" step="1"
      l:aria-label="nc.strength" aria-describedby={id + (inline ? 'Help' : 'Scale')}
      ref={strengthInput}
      onpointerdown={event => {
        if (!event.isPrimary) return;
        const d = current();
        const state = d ? live(d) : null;
        if (!d || !state?.ready) return;
        strengthPointer = { pointerId: event.pointerId, id: d.id, connectionId: state.connectionId ?? 0 };
        if (inline) el.classList.add('is-dragging');
      }}
      oninput={() => {
        const d = current();
        if (dragMatches(d?.id, d ? live(d)?.connectionId : undefined)) {
          showStrength(Number(strengthInput.value));
        } else {
          strengthKey = '';
          ctx.update('nc');
        }
      }}
      onchange={() => applyStrength(Number(strengthInput.value), true)} />
  );
  const notice = <p class="wp-row__desc" ref={strengthNotice} role="status" hidden />;
  const el = (inline ? (
    <div class="wp-mode-balance">
      <span aria-hidden="true" class="wp-mode-balance__track"><i /><i /></span>
      {input}
      <span class="wp-sr" id={id + 'Help'}><span l:text="nc.moreSound" /> · <span l:text="nc.lessSound" /></span>
    </div>
  ) : (
    <div class="wp-balance-panel">
      <div class="wp-balance-clip">
        <div class="wp-row wp-row--stack wp-adaptive-strength">
          <div class="wp-adaptive-strength__heading">
            <span l:text="nc.strength" />
            <span ref={strengthValue} aria-hidden="true" />
          </div>
          <div class="wp-slider">
            {input}
          </div>
          <div class="wp-adaptive-strength__scale" id={id + "Scale"} ref={strengthPresets}>
            <button type="button" value="0" onclick={() => applyStrength(0)} l:text="nc.moreSound" />
            <button type="button" value="50" onclick={() => applyStrength(50)} l:text="nc.balanced" />
            <button type="button" value="100" onclick={() => applyStrength(100)} l:text="nc.lessSound" />
          </div>
          {notice}
        </div>
      </div>
    </div>
  )) as HTMLDivElement;
  el.inert = true;
  const render = (visible: boolean) => {
    const d = current();
    if (!d) return;
    const st = live(d);
    const caps = capsOf(d);
    const { outOfEar, oneIn } = listeningLimits(st, caps.has('singleBattery'));
    const show = visible && !!st && caps.has('adaptive') && st.listeningMode === 'adaptive';
    const available = show && !outOfEar && !oneIn && st.ready;
    setClass(el, 'is-open', inline ? available : show);
    el.inert = inline ? !available : !show;
    if (inline) setHidden(strengthInput, !available);
    const dragging = available && strengthPointer !== null && dragMatches(d.id, st.connectionId);
    if (!dragging) el.classList.remove('is-dragging');
    const currentAdjustment = store.adaptiveStrengthResult;
    const adjustment = currentAdjustment?.id === d.id && currentAdjustment.connectionId === (st?.connectionId ?? 0)
      ? currentAdjustment : null;
    const result = adjustment?.status ?? null;
    setDisabled(strengthInput, !show || !st.ready || outOfEar || oneIn);
    if (!inline) strengthPresets.inert = strengthInput.disabled;
    const strength = st?.adaptiveStrength ?? null;
    let notice = result ? t(`nc.strength.${result}`) : show && st.ready && strength === null ? t('nc.strengthUnknown') : '';
    if (adjustment?.status === 'different' && adjustment.reportedValue !== null) {
      const reported = adjustment.reportedValue;
      const balance = reported === 0 ? t('nc.moreSound') : reported === 50 ? t('nc.balanced') :
        reported === 100 ? t('nc.lessSound') : t('nc.balancePercent', { value: reported });
      notice = t('nc.appliedBalance', { balance });
    }
    setText(strengthNotice, notice);
    setHidden(strengthNotice, !notice || !show);
    setClass(strengthNotice, 'wp-sr', inline || result === 'pending' || result === 'confirmed' || result === 'unconfirmed');
    const value = adjustment && 'value' in adjustment && adjustment.status !== 'failed' ? adjustment.value : strength;
    const key = `${d.id}:${st?.connectionId}:${show}:${value}:${result}:${labelsVersion}`;
    if (!dragging && strengthKey !== key) {
      strengthKey = key;
      strengthInput.value = String(value ?? 50);
      showStrength(value);
    }
  };

  return { el, input: strengthInput, notice, render, feedback };
};
