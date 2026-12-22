import { createBatteries } from '../components/batteryReadings';
import { createAcousticPreview } from '../components/acousticPreview';
import { createConnectionMotion } from '../components/connectionMotion';
import { createHeroMotion } from '../components/heroMotion';
import { createWaitingMotion } from '../components/waitingMotion';
import { setAttr, setClass, setHidden, setText } from '../dom';
import { finishArtworkKey, hardwareArt, headphoneFinishes, overviewMotion } from '../hardwareArt';
import { Icon } from '../icons';
import { createOfferView } from '../popup/offer';
import type { Offer } from '../protocol';
import { store } from '../state';
import type { Page } from './page';

const choices = [
  'AirPods 1', 'AirPods 2', 'AirPods 3', 'AirPods 4', 'AirPods 4 (ANC)', 'AirPods 5',
  'AirPods Max 1', 'AirPods Max 2', 'AirPods Pro 1', 'AirPods Pro 2', 'AirPods Pro 3',
] as const;
const scenes = [
  ['overview', 'Overview'], ['sequence', 'Overview connection'], ['offer', 'Nearby popup'], ['connecting', 'Connecting popup'],
  ['connected', 'Connected popup'], ['failed', 'Failed connection'],
] as const;
type Scene = typeof scenes[number][0];
type Selection = { model: string; finish: string; label: string };
const initial: Selection = { model: 'AirPods Pro 3', finish: '', label: '' };

function picker(entries: ReadonlyArray<readonly [string, string]>, initial: string, change: () => void) {
  const select = document.createElement('select');
  for (const [value, label] of entries) select.add(new Option(label, value));
  select.value = initial;
  select.onchange = change;
  return select;
}

function slider(label: string, initial: number, preview: () => void) {
  let input!: HTMLInputElement;
  let value!: HTMLSpanElement;
  const el = (
    <label class="wp-owner-slider">
      <span>{label}</span>
      <input ref={input} type="range" min="0" max="100" value={String(initial)} oninput={() => {
        setText(value, `${input.value}%`);
        preview();
      }} />
      <span class="wp-owner-percent" ref={value}>{`${initial}%`}</span>
    </label>
  ) as HTMLLabelElement;
  return { el, read: () => Number(input.value), reset: () => {
    input.value = String(initial);
    setText(value, `${initial}%`);
  } };
}

export const createOwnerPreview = (): Page => {
  const acoustic = createAcousticPreview();
  let overview!: HTMLElement;
  let heading!: HTMLDivElement;
  let popupFrame!: HTMLDivElement;
  let charge!: HTMLInputElement;
  let separate!: HTMLInputElement;
  let stage!: HTMLDivElement;
  let motionActions!: HTMLDivElement;
  let confirm!: HTMLButtonElement;
  let replay!: HTMLButtonElement;
  let unavailable!: HTMLParagraphElement;
  let finishes!: HTMLDivElement;
  let swatches!: HTMLDivElement;
  let finishName!: HTMLSpanElement;
  let swap!: HTMLButtonElement;
  let swapName!: HTMLSpanElement;
  let announce!: HTMLSpanElement;
  let separateLabel!: HTMLLabelElement;
  let previous: Selection | undefined;
  let current = initial;
  const poster = new Image();
  poster.alt = '';
  poster.className = 'wp-connect-wait wp-hero__art--poster';
  const waitingMotion = createWaitingMotion();
  const successMotion = createConnectionMotion();
  const heroMotion = createHeroMotion();
  const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)');
  const still = () => reduceMotion.matches || store.reduceMotion;
  let phase: 'waiting' | 'connecting' | 'confirming' | 'settled' = 'waiting';
  let timer = 0;
  const batteryView = createBatteries();
  const model = picker(choices.map(value => [value, value]), current.model, () => choose(model.value));
  model.setAttribute('aria-label', 'AirPods model');
  if (CSS.supports('appearance: base-select')) {
    for (const option of model.options) {
      const art = hardwareArt(option.value);
      const src = art?.headphone ?? art?.left;
      if (!src) continue;
      const image = new Image();
      image.alt = '';
      image.src = src;
      option.prepend(image);
    }
  }
  const finishInputs: HTMLInputElement[] = [];
  function stepModel(direction: number) {
    choose(choices[(model.selectedIndex + direction + choices.length) % choices.length]);
  }
  function choose(id: string, finish?: string) {
    const options = headphoneFinishes(id);
    const option = options.find(item => item.id === finish) ?? options[0];
    const next = { model: id, finish: option?.id ?? '', label: option?.label ?? '' };
    if (id === current.model && current.finish === next.finish) return;
    previous = current;
    current = next;
    model.value = id;
    // A held popup frame belongs to the previous finish, even on the same model.
    popup.stopMotion();
    updateFinishes();
    restart();
  }
  function updateFinishes() {
    setText(announce, [current.model, current.label].filter(Boolean).join(' · '));
    setHidden(swap, !previous);
    if (previous) {
      const name = [previous.model, previous.label].filter(Boolean).join(' · ');
      setText(swapName, ' with ' + (previous.model === current.model ? previous.label : previous.model));
      swap.title = 'Swap with ' + name;
      swap.setAttribute('aria-label', swap.title);
    }
    setHidden(finishes, !current.finish);
    setText(finishName, current.label);
    // Reuse the native radio group while changing finishes so arrow keys keep focus.
    if (swatches.dataset.model === current.model) {
      for (const radio of finishInputs) radio.checked = radio.value === current.finish;
      return;
    }
    swatches.dataset.model = current.model;
    swatches.replaceChildren();
    finishInputs.length = 0;
    for (const option of headphoneFinishes(current.model)) {
      const image = new Image();
      image.alt = '';
      const artwork = hardwareArt(current.model, false, option.id)?.headphone;
      if (artwork) image.src = artwork;
      else image.alt = option.label;
      let input!: HTMLInputElement;
      const tile = <label><input ref={input} type="radio" name="owner-finish"
        onchange={() => choose(model.value, option.id)} />{image}</label> as HTMLLabelElement;
      tile.title = option.label;
      input.value = option.id;
      input.setAttribute('aria-label', option.label);
      input.checked = option.id === current.finish;
      finishInputs.push(input);
      swatches.append(tile);
    }
  }
  const scene = picker(scenes, 'overview', restart);
  scene.setAttribute('aria-label', 'View');
  const left = slider('Left', 82, render);
  const right = slider('Right', 78, render);
  const box = slider('Case', 64, render);
  const max = slider('Headphones', 82, render);
  const popup = createOfferView({
    onConnect: () => {
      clearTimeout(timer);
      scene.value = 'connecting';
      render();
      timer = window.setTimeout(() => { scene.value = 'connected'; render(); }, 1100);
    },
    onSecondary: () => {
      clearTimeout(timer);
      scene.value = scene.value === 'connecting' ? 'offer' : 'overview';
      render();
      if (popupFrame.hidden) scene.focus({ preventScroll: true });
    },
  });
  const reset = () => {
    clearTimeout(timer);
    resetMotion();
    previous = undefined;
    current = initial;
    model.value = current.model;
    updateFinishes();
    scene.value = 'overview';
    charge.checked = separate.checked = false;
    for (const item of [left, right, box, max]) item.reset();
    render();
    model.focus();
  };
  function restart() {
    clearTimeout(timer);
    resetMotion();
    render();
  }
  function resetMotion() {
    waitingMotion.reset();
    successMotion.reset();
    heroMotion.reset();
    phase = 'waiting';
  }
  function confirmConnection() {
    const id = model.value;
    const headphones = id.startsWith('AirPods Max ');
    const { waiting, success } = overviewMotion(finishArtworkKey(id, current.finish));
    if (!waiting || (!headphones && !success)) return;
    if (scene.value === 'overview' || phase === 'settled') {
      scene.value = 'sequence';
      restart();
      return;
    }
    if (phase === 'confirming') return;
    if (phase === 'waiting' && headphones) {
      phase = 'connecting';
      render();
      return;
    }
    if (!success || headphones || still()) {
      phase = 'settled';
      render();
      return;
    }
    phase = 'confirming';
    render();
    const settle = () => {
      waitingMotion.reset();
      phase = 'settled';
      render();
    };
    successMotion.show(id, {
      source: success, aligned: waiting.aligned === true,
      cue: () => waitingMotion.cue(id),
      onStart: matched => waitingMotion.finishHandoff(id, matched),
      onEnd: settle,
    });
  }
  function render() {
    const selected = model.value;
    const art = hardwareArt(selected, false, current.finish);
    const headphones = selected.startsWith('AirPods Max ');
    setClass(overview, 'wp-owner-overview--headphones', headphones);
    setClass(stage, 'wp-hero__visual--headphones', headphones);
    const screen = scene.value as Scene;
    const battery = (pct: number) => ({ pct, charging: charge.checked });
    const data = headphones
      ? { left: null, right: null, case: null, headphone: battery(max.read()) }
      : { left: battery(left.read()), right: battery(right.read()), case: battery(box.read()), headphone: null };
    for (const item of [left, right, box]) setHidden(item.el, headphones);
    setHidden(max.el, !headphones);
    separate.disabled = headphones;
    setHidden(separateLabel, headphones);
    const sequence = screen === 'sequence';
    const overviewVisible = screen === 'overview' || sequence;
    const { waiting, success } = overviewMotion(finishArtworkKey(selected, current.finish));
    const available = !!waiting && (headphones || !!success);
    const hasSequence = sequence && available;
    const step = phase === 'settled' ? 'connected' : phase === 'connecting' ? 'connecting' : 'nearby';
    const animate = hasSequence && headphones && !still()
      ? heroMotion.prepare(selected, step, overview, stage, heading, motionActions, null, batteryView.el) : undefined;
    setHidden(overview, !overviewVisible);
    setHidden(popupFrame, overviewVisible);
    setHidden(unavailable, !sequence || !!hasSequence);
    setHidden(confirm, !overviewVisible || !available);
    setAttr(confirm, 'aria-disabled', phase === 'confirming' ? 'true' : null);
    setText(confirm, !sequence ? 'Play opening' : phase === 'settled' ? 'Replay opening' :
      phase === 'confirming' ? 'Connecting…' : headphones && phase === 'waiting' ? 'Connect' : 'Confirm connection');
    setHidden(replay, overviewVisible && (!hasSequence || phase === 'settled'));
    replay.title = overviewVisible ? 'Restart opening' : 'Replay popup';
    setAttr(replay, 'aria-label', replay.title);
    const showStage = Boolean(hasSequence && phase !== 'settled');
    setHidden(stage, !showStage);
    setHidden(batteryView.el, showStage);
    if (showStage && waiting) {
      setAttr(poster, 'src', waiting.poster);
      setClass(stage, 'wp-hero__visual--pro3', waiting.aligned === true);
      setClass(stage, 'wp-hero__visual--model-motion', waiting.aligned !== true);
      setClass(stage, 'wp-hero__visual--revealing', phase === 'confirming');
      if ((phase === 'waiting' || phase === 'connecting') && !still()) {
        waitingMotion.show(selected, waiting, true);
        if (success && !headphones) successMotion.warm(success);
      }
    } else {
      waitingMotion.reset();
    }
    if (overviewVisible) {
      popup.stopMotion();
      batteryView.update(data, { left: '', right: '' }, art);
    } else {
      const family: Offer['art'] = headphones ? 'max' : selected.startsWith('AirPods Pro') ? 'pro' :
        selected === 'AirPods 3' ? 'airpods3' : /^AirPods [45]/.test(selected) ? 'airpods4' : 'airpods';
      popup.render({ id: selected, name: selected, model: selected, art: family, state: screen, batteries: data },
        !store.reduceMotion, separate.checked, false, current.finish);
    }
    animate?.();
  }

  const el = (
    <div class="wp-page wp-owner-preview">
      <div class="wp-owner-pickers" ref={heading}>
        <div class="wp-owner-model">
          <button type="button" class="wp-iconbtn" aria-label="Previous model" onclick={() => stepModel(-1)}>
            <Icon name="chevron-left" />
          </button>
          {model}
          <button type="button" class="wp-iconbtn" aria-label="Next model" onclick={() => stepModel(1)}>
            <Icon name="chevron-right" />
          </button>
        </div>
        <button type="button" class="wp-link wp-owner-swap" ref={swap} hidden
          onclick={() => { if (previous) choose(previous.model, previous.finish); }}>
          Swap<span ref={swapName} />
        </button>
        <span class="wp-sr" role="status" ref={announce} />
      </div>
      <div class="wp-owner-motion-actions" ref={motionActions}>
        {scene}
        <button type="button" class="wp-iconbtn wp-owner-replay" ref={replay} onclick={() => {
          popup.stopMotion();
          restart();
        }}><Icon name="cycle" /></button>
        <button type="button" class="wp-btn wp-btn--primary" ref={confirm} onclick={confirmConnection} />
      </div>
      <div class="wp-owner-finishes" ref={finishes} hidden>
        <span ref={finishName} />
        <div class="wp-owner-swatches" role="radiogroup" aria-label="Headphone finish" ref={swatches} />
      </div>
      <section class="wp-owner-overview wp-device-home" ref={overview}>
        <div class="wp-hero__visual wp-hero__visual--film wp-owner-stage" ref={stage} hidden>
          {poster}{waitingMotion.intro}{waitingMotion.rotation}{successMotion.el}
        </div>
        {batteryView.el}
        <p class="wp-owner-description" ref={unavailable} hidden>No connection animation is available for this model.</p>
      </section>
      <div class="wp-popup wp-owner-popup" ref={popupFrame} hidden>{popup.el}</div>
      <details class="wp-tool-details wp-owner-tools">
        <summary><Icon name="battery" /><span>Battery settings</span><Icon name="chevron-down" /></summary>
        <div class="wp-owner-sliders">{left.el}{right.el}{box.el}{max.el}</div>
        <div class="wp-owner-toggles">
          <label><input type="checkbox" ref={charge} onchange={render} /> Charging</label>
          <label ref={separateLabel}><input type="checkbox" ref={separate} onchange={render} /> Separate earbuds in popup</label>
        </div>
      </details>
      {acoustic.el}
      <div class="wp-owner-footer">
        <p class="wp-owner-description">Previews don’t change your AirPods settings.</p>
        <button type="button" class="wp-link" onclick={reset}>Reset preview</button>
      </div>
    </div>
  ) as HTMLDivElement;
  function changeMotion() {
    if (still() && phase === 'confirming') phase = 'settled';
    successMotion.reset();
    waitingMotion.reset();
    heroMotion.reset();
    render();
  }
  return {
    el,
    sections: { headphoneLevel: acoustic.render, features: acoustic.render, hero: acoustic.render },
    enter: () => {
      reduceMotion.addEventListener('change', changeMotion);
      acoustic.enter();
      updateFinishes();
      render();
    },
    leave: () => {
      reduceMotion.removeEventListener('change', changeMotion);
      acoustic.leave();
      clearTimeout(timer);
      resetMotion();
      popup.stopMotion();
      batteryView.pause();
    },
  };
};
