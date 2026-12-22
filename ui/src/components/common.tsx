import { createSegmented } from './segmented';
import { store } from '../state';
import { setAttr, setClass } from '../dom';
import type { LabelKey } from '../i18n';
import { Icon, type IconName, Spinner } from '../icons';

export const Note = (p: {
  label: LabelKey;
  id?: string;
  warning?: boolean;
}): HTMLParagraphElement => {
  const el = (
    <p class={p.warning ? 'wp-note wp-note--warning' : 'wp-note'}>
      <Icon name={p.warning ? 'warning' : 'info'} />
      <span l:text={p.label} />
    </p>
  ) as HTMLParagraphElement;
  if (p.id) {
    el.id = p.id;
  }

  return el;
};

const VALUE_KEYS = new Set([
  ' ',
  'ArrowLeft',
  'ArrowRight',
  'ArrowUp',
  'ArrowDown',
  'Home',
  'End',
  'PageUp',
  'PageDown',
]);

export type Busy = {
  spin: HTMLSpanElement;
  set: (spin: boolean, block: boolean) => void;
};
export const createBusy = (
  control: HTMLElement,
  items: Iterable<Element>,
): Busy => {
  let blocked = false;
  const stop = (e: Event): void => {
    if (blocked) {
      e.preventDefault();
    }
  };
  control.addEventListener('click', stop, true);
  control.addEventListener('mousedown', stop, true);
  control.addEventListener(
    'keydown',
    (e) => {
      if (VALUE_KEYS.has(e.key)) {
        stop(e);
      }
    },
    true,
  );
  const spin = (
    <span class="wp-row__end wp-busy" role="img" l:aria-label="common.checking">
      <Spinner class="wp-spinner--sm" />
    </span>
  ) as HTMLSpanElement;

  return {
    spin,
    set: (spinning, block) => {
      blocked = block;
      setClass(spin, 'is-busy', spinning);
      setAttr(control, 'aria-busy', spinning ? 'true' : null);
      for (const item of items) {
        setAttr(item, 'aria-disabled', block ? 'true' : null);
      }
    },
  };
};

type Switch = { el: HTMLLabelElement; input: HTMLInputElement };
export const createSwitch = (
  labelledBy: string,
  onChange: (on: boolean) => void,
): Switch => {
  let input!: HTMLInputElement;
  const el = (
    <label class="wp-switch">
      <input
        class="wp-switch__input"
        type="checkbox"
        role="switch"
        aria-labelledby={labelledBy}
        ref={input}
        onchange={() => {
          onChange(input.checked);
        }}
      />
      <span class="wp-switch__track">
        <span class="wp-switch__thumb" />
      </span>
    </label>
  ) as HTMLLabelElement;

  return { el, input };
};

const Step = (p: { n: string; title: LabelKey; desc?: LabelKey }) => (
  <li>
    <span class="wp-steps__icon t-body-strong" aria-hidden="true">{p.n}</span>
    <span>
      <span class="wp-steps__title" l:text={p.title} />
      {p.desc ? <span class="wp-steps__desc" l:text={p.desc} /> : document.createDocumentFragment()}
    </span>
  </li>
);

export const PairSteps = () => {
  const models = [
    {
      value: 'front', label: 'pair.front', compatibility: 'pair.frontModels',
      steps: <ol class="wp-steps">
        <Step n="1" title="pair.step1Title" />
        <Step n="2" title="pair.tapCase" desc="pair.step2Desc" />
        <Step n="3" title="pair.step3Title" desc="pair.step3Desc" />
      </ol>,
    },
    {
      value: 'rear', label: 'pair.rear', compatibility: 'pair.rearModels',
      steps: <ol class="wp-steps">
        <Step n="1" title="pair.step1Title" />
        <Step n="2" title="pair.step2Title" desc="pair.holdForWhite" />
        <Step n="3" title="pair.step3Title" desc="pair.step3Desc" />
      </ol>,
    },
    {
      value: 'max', label: 'pair.max', compatibility: 'pair.maxModels',
      steps: <ol class="wp-steps">
        <Step n="1" title="pair.maxReady" desc="pair.maxControl" />
        <Step n="2" title="pair.maxButton" desc="pair.holdForWhite" />
        <Step n="3" title="pair.step3Title" desc="pair.step3Desc" />
      </ol>,
    },
  ] as const;
  let instructions!: HTMLDivElement;
  const captions = models.map(model => {
    const caption = <span id={`pair-compat-${model.value}`} l:text={model.compatibility} /> as HTMLSpanElement;
    caption.hidden = model.value !== 'front';
    return caption;
  });
  let resize: Animation | null = null;
  let reveal: Animation | null = null;
  const picker = createSegmented({
    name: 'pairModel', legend: 'pair.model', items: models.map(({ value, label }) => ({ value, label })),
    onChange: selected => {
      const animate = instructions.isConnected && !store.reduceMotion && !matchMedia('(prefers-reduced-motion: reduce)').matches;
      const previous = animate ? instructions.getBoundingClientRect().height : 0;
      resize?.cancel();
      reveal?.cancel();
      for (const model of models) (model.steps as HTMLElement).hidden = model.value !== selected;
      captions.forEach((caption, index) => { caption.hidden = models[index].value !== selected; });
      if (animate) {
        const current = models.find(model => model.value === selected)?.steps as HTMLElement | undefined;
        const height = instructions.getBoundingClientRect().height;
        if (Math.abs(previous - height) > 1) {
          resize = instructions.animate([{ height: `${previous}px` }, { height: `${height}px` }],
            { duration: 185, easing: 'cubic-bezier(.2,.7,.2,1)' });
        }
        if (current) reveal = current.animate([{ opacity: .72 }, { opacity: 1 }], { duration: 150, easing: 'ease-out' });
      }
    },
  });
  picker.set('front');
  for (const model of models) {
    picker.lockItem(model.value, false, `pair-compat-${model.value}`);
  }
  const compatibility = <p class="wp-pair-compat" /> as HTMLParagraphElement;
  compatibility.append(...captions);
  const el = <div class="wp-pair-instructions">
    <span class="wp-pair-instructions__label" l:text="pair.model" />{picker.el}
    {compatibility}
    <div class="wp-pair-instructions__steps" ref={instructions} />
  </div> as HTMLDivElement;
  for (const model of models) {
    (model.steps as HTMLElement).hidden = model.value !== 'front';
    instructions.append(model.steps);
  }
  return el;
};

export const NavRow = (p: {
  icon: IconName;
  title: LabelKey;
  desc?: LabelKey;
  onclick: () => void;
}): HTMLButtonElement =>
  (
    <button type="button" class="wp-row wp-row--nav" onclick={p.onclick}>
      <span class="wp-row__lead">
        <Icon name={p.icon} />
      </span>
      <span class="wp-row__text">
        <span class="wp-row__title" l:text={p.title} />
        {p.desc ? <span class="wp-row__desc" l:text={p.desc} /> : document.createDocumentFragment()}
      </span>
      <span class="wp-row__end">
        <Icon name="chevron-right" />
      </span>
    </button>
  ) as HTMLButtonElement;
