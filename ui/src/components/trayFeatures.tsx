import { createSwitch } from './common';
import { createSegmented } from './segmented';
import { setAttr, setChecked, setHidden } from '../dom';
import { post } from '../host';
import { t } from '../i18n';
import { Icon } from '../icons';
import { capsOf, current, live, store } from '../state';
import { defaultQuickControls, quickControlChoices, traySwitches } from '../quickControls';
import { createTraySpatial } from './trayAudio';
import type { Ctx } from '../pages/page';

/** Edit the tray's saved layout without leaving the listening context. */
export const createQuickCustomizer = (ctx: Ctx, trigger: HTMLButtonElement, refreshPanels: () => void) => {
  let page: HTMLElement | null = null;
  let title!: HTMLHeadingElement;
  let reset!: HTMLButtonElement;
  let list!: HTMLDivElement;
  const art = createSegmented<'compact' | 'full'>({
    name: 'trayBatteryLayout', legend: 'quick.artSize',
    items: [{value: 'compact', label: 'quick.artSmall'}, {value: 'full', label: 'quick.artLarge'}],
    onChange: size => setSize(size === 'full'),
  });
  function setSize(large: boolean) {
    if (!page || store.largeTrayArtwork === large) return;
    store.largeTrayArtwork = large;
    post({ type: 'setTrayArtwork', value: large });
    render();
  }
  const controls = quickControlChoices.map(({ title, bit, icon }) => {
    const id = `quick-layout-${bit}`;
    const control = createSwitch(id, on => {
      save(on ? store.quickControls | bit : store.quickControls & ~bit);
    });
    control.el.classList.add('wp-quick-editor__choice');
    control.el.prepend(Icon({ name: icon }), <span id={id} l:text={title} />);
    return { ...control, bit };
  });
  const el = (
    <section class="wp-quick-editor" id="quick-layout-editor" aria-labelledby="quick-layout-title">
      <header class="wp-quick-editor__header">
        <h2 id="quick-layout-title" tabindex="-1" ref={title} l:text="quick.customize" />
        <button type="button" class="wp-link wp-focusable" l:text="quick.resetLayout" ref={reset}
          onclick={() => { setSize(true); save(defaultQuickControls); }} />
      </header>
      <div class="wp-quick-editor__size">
        <span l:text="quick.artSize" />
        {art.el}
      </div>
      <div class="wp-quick-editor__list" ref={list} />
      <footer class="wp-quick-editor__footer">
        <button type="button" class="wp-link wp-focusable" onclick={() => {
          close();
          ctx.go('appearance', 'quickControls');
        }}><span l:text="settings.more" /><Icon name="chevron-right" /></button>
        <button type="button" class="wp-btn wp-btn--primary" l:text="quick.done" onclick={() => close()} />
      </footer>
    </section>
  ) as HTMLElement;
  list.append(...controls.map(item => item.el));

  function save(value: number) {
    if (!page || value === store.quickControls) return;
    store.quickControls = value;
    post({ type: 'setQuickControls', value });
    ctx.update('windows', 'features', 'nowPlaying');
    render();
  }
  function render() {
    document.documentElement.toggleAttribute('data-tray-large-art', store.largeTrayArtwork);
    if (!page) return;
    art.set(store.largeTrayArtwork ? 'full' : 'compact');
    controls.forEach(item => setChecked(item.input, !!(store.quickControls & item.bit)));
    // Keep focus on Reset when activated; disabling it would send focus to the document.
    setAttr(reset, 'aria-disabled', store.quickControls === defaultQuickControls && store.largeTrayArtwork ? 'true' : null);
  }
  function close(restoreFocus = true) {
    if (!page) return false;
    page.classList.remove('wp-quick-customizing');
    el.remove();
    page = null;
    setAttr(trigger, 'aria-expanded', 'false');
    setAttr(trigger, 'aria-controls', null);
    if (restoreFocus) {
      trigger.focus({ preventScroll: true });
      refreshPanels();
    } else ctx.update('features', 'nowPlaying', 'nc');
    return true;
  }
  function toggle(host: HTMLElement) {
    if (close()) return;
    page = host;
    page.classList.add('wp-quick-customizing');
    page.append(el);
    setAttr(trigger, 'aria-controls', el.id);
    setAttr(trigger, 'aria-expanded', 'true');
    render();
    title.focus({ preventScroll: true });
    refreshPanels();
  }
  return { toggle, close, render };
};

export const createTrayFeatures = (ctx: Ctx, focusDevice: () => void, suspended: () => boolean) => {
  const el = <div class="wp-tray-features" hidden /> as HTMLDivElement;
  const spatial = createTraySpatial(ctx, focusDevice, suspended);
  el.append(spatial.el);
  const session = () => {
    const d = current();
    const st = d && live(d);
    return !suspended() && d && st?.ready && store.windowVisible && document.documentElement.dataset.presentation === 'tray'
      ? `${d.id}:${st.connectionId ?? 0}` : null;
  };
  let displayed: string | null = null;
  let revision = 0;
  const pressKey = () => displayed && `${revision}/${displayed}`;
  const switches = traySwitches.map(({ name, bit, icon, title, desc }) => {
    let pressed: string | null | undefined;
    const id = `tray-${name}`;
    const control = createSwitch(id, value => {
      const d = current();
      const st = d && live(d);
      const origin = pressed === undefined ? pressKey() : pressed;
      pressed = undefined;
      if (!d || !st?.ready || !origin || displayed !== session() || origin !== pressKey() ||
          !(store.quickControls & bit) || !capsOf(d).has(name) || el.hidden || control.el.hidden) {
        setChecked(control.input, st?.[name] === true);
        return;
      }
      st[name] = value;
      if (name === 'personalizedVolume') st.adaptiveVolumeReported = false;
      post({ type: 'setToggle', name, value, id: d.id, connectionId: st.connectionId ?? 0 });
      ctx.update('features', 'nc');
    });
    // A reconnect between press and release must never change another pair.
    control.el.addEventListener('pointerdown', () => { pressed = pressKey(); });
    control.el.addEventListener('pointercancel', () => { pressed = undefined; });
    control.input.addEventListener('keydown', e => { if (e.code === 'Space' && !e.repeat) pressed = pressKey(); });
    control.el.prepend(
      Icon({ name: icon }),
      <span id={id} l:text={title} /> as HTMLSpanElement,
    );
    el.append(control.el);
    return { ...control, name, bit, desc };
  });
  const render = () => {
    const d = current();
    const st = d && live(d);
    const next = session();
    if (next !== displayed) revision++;
    displayed = next;
    spatial.render();
    let any = !spatial.el.hidden;
    for (const control of switches) {
      const visible = !!displayed && !!d && !!st?.ready && st[control.name] != null &&
        !!(store.quickControls & control.bit) && capsOf(d).has(control.name);
      if (!visible && control.input === document.activeElement) focusDevice();
      setHidden(control.el, !visible);
      if (visible) {
        any = true;
        const description = t(control.name === 'earDetection' && capsOf(d).has('singleBattery')
          ? 'features.earDescMax' : control.desc);
        setAttr(control.el, 'title', description);
        setAttr(control.input, 'aria-description', description);
        setChecked(control.input, st[control.name] === true);
      }
    }
    setHidden(el, !any);
  };
  return { el, render, spatial: () => {
    spatial.render();
    setHidden(el, spatial.el.hidden && switches.every(item => item.el.hidden));
  } };
};
