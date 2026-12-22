import { createSwitchRow } from '../components/switchRow';
import { setAttr, setChecked, setClass, setDisabled, setHidden, setText } from '../dom';
import { Icon } from '../icons';
import { post } from '../host';
import { t } from '../i18n';
import type { MixerDevice } from '../protocol';
import { store } from '../state';
import type { Ctx, Page } from './page';

type Item = {
  device: MixerDevice;
  el: HTMLDivElement;
  row: HTMLButtonElement;
  name: HTMLElement;
  desc: HTMLSpanElement;
  input: HTMLInputElement;
  value: HTMLSpanElement;
  adjusting: boolean;
};
type Filter = 'disconnected' | 'disabled';

// A picked device always shows, whatever the filters.
const filtered = (d: MixerDevice): boolean => {
  const m = store.mixer;
  if (d.on || d.state === 'active') {
    return false;
  }

  return d.state === 'disabled' ? m.hideDisabled : m.hideDisconnected;
};

// A hot-plug or filter change can reorder the list during a keyboard edit
// or pointer drag. Keep the focused source mounted, moving its siblings.
const place = (list: HTMLElement, nodes: HTMLElement[]): void => {
  const children = list.children;
  if (children.length === nodes.length && nodes.every((node, i) => children[i] === node)) return;
  const index = nodes.findIndex(node => node.contains(document.activeElement));
  if (index < 0) return list.replaceChildren(...nodes);
  const anchor = nodes[index];
  for (const child of [...children]) if (child !== anchor) child.remove();
  anchor.before(...nodes.slice(0, index));
  anchor.after(...nodes.slice(index + 1));
};

const showVolume = (item: Item, volume: number): void => {
  item.input.style.setProperty('--v', `${volume}%`);
  const reading = t('battery.pct', { pct: volume });
  setText(item.value, reading);
  setAttr(item.input, 'aria-valuetext', reading);
};

export const createMixer = (ctx: Ctx): Page => {
  const items = new Map<string, Item>();
  const filter =
    (name: Filter) =>
    (show: boolean): void => {
      if (name === 'disconnected') {
        store.mixer.hideDisconnected = !show;
      } else {
        store.mixer.hideDisabled = !show;
      }
      post({ type: 'setMixerFilter', name, value: show });
      ctx.update('mixer');
    };
  const enabled = createSwitchRow({
    id: 'mixerEnabledTitle',
    title: 'mixer.monitor',
    desc: null,
    onChange: (value) => {
      store.mixer.enabled = value;
      post({ type: 'setMixerEnabled', value });
      ctx.update('mixer');
    },
  });
  const showDisconnected = createSwitchRow({
    id: 'mixerDisconnectedTitle',
    title: 'mixer.showDisconnected',
    desc: null,
    onChange: filter('disconnected'),
  });
  const showDisabled = createSwitchRow({
    id: 'mixerDisabledTitle',
    title: 'mixer.showDisabled',
    desc: null,
    onChange: filter('disabled'),
  });
  setHidden(showDisconnected.desc, true);
  setHidden(showDisabled.desc, true);
  setAttr(enabled.input, 'aria-describedby', enabled.desc.id);

  const create = (d: MixerDevice): Item => {
    const id = d.id;
    let name!: HTMLElement;
    let desc!: HTMLSpanElement;
    let row!: HTMLButtonElement;
    let input!: HTMLInputElement;
    let value!: HTMLSpanElement;
    const el = (
      <div class="wp-mix-source">
        <button class="wp-mix-pick wp-focusable" type="button" role="checkbox" ref={row} onclick={() => {
          const device = item.device;
          device.on = !device.on;
          post({ type: 'setMixerSource', id, value: device.on });
          ctx.update('mixer');
        }}>
          <span class="wp-mix-check"><Icon name="check" /></span>
          <span class="wp-row__text">
            <bdi class="wp-row__title" ref={name} />
            <span class="wp-row__desc" ref={desc} />
          </span>
          <span class="wp-mix-percent" ref={value} />
        </button>
        <div class="wp-mixer__volume-panel">
          <div class="wp-mixer__volume-clip">
            <input class="wp-slider__input" type="range" min="0" max="100" ref={input}
              oninput={() => {
                const v = input.valueAsNumber;
                item.adjusting = true;
                showVolume(item, v);
                post({ type: 'previewMixerVolume', id, value: v });
              }}
              onchange={() => {
                item.adjusting = false;
                item.device.volume = input.valueAsNumber;
                post({ type: 'setMixerVolume', id, value: item.device.volume });
              }} />
          </div>
        </div>
      </div>
    ) as HTMLDivElement;
    const item: Item = { device: d, el, row, name, desc, input, value, adjusting: false };

    return item;
  };

  let inputGroup!: HTMLElement;
  let inputList!: HTMLDivElement;
  let outputGroup!: HTMLElement;
  let outputList!: HTMLDivElement;
  let empty!: HTMLDivElement;
  let message!: HTMLParagraphElement;
  let openSound!: HTMLButtonElement;
  const el = (
    <div class="wp-page wp-preferences wp-preferences--stack wp-input-mixer">
      <div class="wp-list wp-mix-master">{enabled.row}</div>
      <section class="wp-group wp-mix-bank" ref={inputGroup}>
        <h2
          class="wp-group__title"
          id="mixerInputsTitle"
          l:text="mixer.inputs"
        />
        <div
          class="wp-list"
          role="group"
          aria-labelledby="mixerInputsTitle"
          ref={inputList}
        />
      </section>
      <section class="wp-group wp-mix-bank" ref={outputGroup}>
        <h2
          class="wp-group__title"
          id="mixerOutputsTitle"
          l:text="mixer.outputs"
        />
        <p class="wp-row__desc" id="mixOutputHint" l:text="mixer.avoidEcho" />
        <div
          class="wp-list"
          role="group"
          aria-labelledby="mixerOutputsTitle"
          aria-describedby="mixOutputHint"
          ref={outputList}
        />
      </section>
      <div class="wp-mix-empty" ref={empty}>
        <p role="status" ref={message} />
        <button class="wp-btn wp-btn--secondary" type="button" ref={openSound} l:text="mic.openSound"
          onclick={() => post({ type: 'openSoundSettings' })} />
      </div>
      <details class="wp-pref-section wp-mixer-filters">
        <summary><Icon name="controls" /><span><strong l:text="mixer.filters" /></span><Icon name="chevron-down" /></summary>
        <div class="wp-list">{showDisconnected.row}{showDisabled.row}</div>
      </details>
    </div>
  ) as HTMLDivElement;

  const renderMaster = () => {
    const m = store.mixer;
    const pair = store.attached ? store.byId.get(store.attached) : null;
    setChecked(enabled.input, m.enabled);
    setText(enabled.title, pair ? t('mixer.playOn', { name: pair.name }) : t('mixer.monitor'));
    // The empty-state message replaces selection instructions when the list
    // is empty. Only the host knows whether a listed source is available.
    let hint = '';
    if (!pair) hint = t('mixer.noPair');
    else if (m.devices.some(d => d.on)) {
      const available = m.devices.some(d => d.on && d.state === 'active');
      hint = t(!m.enabled ? 'mixer.saved' : available ? 'mixer.alongside' : 'mixer.offline');
    } else if (m.devices.some(d => !filtered(d))) {
      hint = t(m.enabled ? 'mixer.selectLive' : 'mixer.select');
    }
    setText(enabled.desc, hint);
    setHidden(enabled.desc, !hint);
  };
  const render = (): void => {
    const m = store.mixer;
    renderMaster();
    setClass(el, 'is-enabled', m.enabled);
    setChecked(showDisconnected.input, !m.hideDisconnected);
    setChecked(showDisabled.input, !m.hideDisabled);
    const inputs: HTMLElement[] = [];
    const outputs: HTMLElement[] = [];
    const shown = new Set<string>();
    for (const d of m.devices) {
      if (filtered(d)) {
        continue;
      }
      shown.add(d.id);
      let item = items.get(d.id);
      if (!item) {
        item = create(d);
        items.set(d.id, item);
      }
      item.device = d;
      if (item.name.textContent !== d.name) item.name.textContent = d.name;
      const active = d.state === 'active';
      setAttr(item.row, 'aria-checked', String(d.on));
      setClass(item.el, 'is-offline', !active);
      setHidden(item.desc, active);
      if (!active) {
        setText(
          item.desc,
          t(d.state === 'disabled' ? 'mixer.disabled' : 'mixer.notConnected'),
        );
      }
      setDisabled(item.input, !d.on);
      setAttr(item.input, 'aria-hidden', d.on ? null : 'true');
      setClass(item.el, 'is-picked', d.on);
      setAttr(item.input, 'aria-label', t('mixer.volume', { name: d.name }));
      if (!d.on) item.adjusting = false;
      if (!item.adjusting) {
        if (item.input.value !== String(d.volume)) item.input.value = String(d.volume);
        showVolume(item, d.volume);
      }
      (d.flow === 'input' ? inputs : outputs).push(item.el);
    }
    for (const id of items.keys()) {
      if (!shown.has(id)) {
        items.delete(id);
      }
    }
    place(inputList, inputs);
    place(outputList, outputs);
    setHidden(inputGroup, inputs.length === 0);
    setHidden(outputGroup, outputs.length === 0);
    setHidden(empty, shown.size !== 0);
    setHidden(openSound, m.devices.length !== 0);
    setText(message, t(m.devices.length ? 'mixer.filteredEmpty' : 'mixer.empty'));
  };

  return { el, sections: { mixer: render, windows: renderMaster } };
};
