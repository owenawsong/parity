import { createLayoutPreferences } from '../components/layoutPreferences';
import { createSwitchRow } from '../components/switchRow';
import { quickControlChoices } from '../quickControls';
import { Icon } from '../icons';
import { setAttr, setChecked, setDisabled, setHidden, setText } from '../dom';
import { deviceArtwork, hasImportedArtwork, headphoneFinishes } from '../hardwareArt';
import { isPairside, post } from '../host';
import { t, type LabelKey } from '../i18n';
import type { Theme } from '../protocol';
import { current, store } from '../state';
import { getTheme, getUseAccent, setThemePrefs } from '../theme';
import type { Ctx, Page } from './page';

const themeChoices = [
  { value: 'light', label: 'windows.themeLight' },
  { value: 'dark', label: 'windows.themeDark' },
  { value: 'auto', label: 'windows.themeAuto' },
] as const satisfies ReadonlyArray<{ value: Theme; label: LabelKey }>;

const themePreview = (theme: 'light' | 'dark'): HTMLSpanElement => {
  const el = (
    <span class="wp-theme-chip__window">
      <span class="wp-theme-mini"><i /><b /><em /></span>
    </span>
  ) as HTMLSpanElement;
  el.dataset.theme = theme;
  return el;
};

const createThemePicker = (onChange: () => void) => {
  const inputs = new Map<Theme, HTMLInputElement>();
  const el = (
    <fieldset class="wp-theme-picker" aria-describedby="windowsThemeDesc">
      <legend class="wp-sr" l:text="windows.theme" />
    </fieldset>
  );
  for (const { value, label } of themeChoices) {
    let input!: HTMLInputElement;
    const preview = (
      <span class="wp-theme-chip__preview" aria-hidden="true" />
    ) as HTMLSpanElement;
    if (value === 'auto') {
      preview.append(themePreview('light'), themePreview('dark'));
    } else {
      preview.append(themePreview(value));
    }
    el.append(
      <label class="wp-theme-chip">
        <input
          class="wp-sr"
          type="radio"
          name="theme"
          value={value}
          ref={input}
          onchange={() => {
            if (input.checked) {
              setThemePrefs({ theme: value });
              onChange();
              post({ type: 'setTheme', theme: value });
            }
          }}
        />
        {preview}
        <span class="wp-theme-chip__label" l:text={label} />
      </label>,
    );
    inputs.set(value, input);
  }
  return {
    el,
    set: (theme: Theme): void => {
      for (const [value, input] of inputs) {
        setChecked(input, value === theme);
      }
    },
  };
};

export function createAppearance(ctx: Ctx): Page {
  let headphoneGroup!: HTMLElement;
  let finishPicker!: HTMLSelectElement;
  const finishImage = new Image();
  finishImage.alt = '';
  let finishModel: string | undefined;
  let artworkInfo: HTMLParagraphElement | undefined;
  let artwork!: HTMLElement;
  let importArtwork: HTMLButtonElement | undefined;
  let clearArtwork: HTMLButtonElement | undefined;
  const layout = createLayoutPreferences(ctx);
  const player = createSwitchRow({
    id: 'overviewPlayer', icon: 'play', title: 'appearance.overviewPlayer', desc: null,
    onChange: value => {
      store.hideOverviewPlayer = !value;
      ctx.update('windows', 'nowPlaying');
      post({ type: 'setOverviewPlayer', value });
    },
  });
  player.desc.hidden = true;
  const theme = createThemePicker(() => ctx.update('windows'));
  const accent = createSwitchRow({
    id: 'accentTitle',
    icon: 'appearance',
    title: 'windows.accent',
    desc: 'windows.accentDesc',
    onChange: (value) => {
      setThemePrefs({ useAccent: value });
      post({ type: 'setAccent', value });
    },
  });
  const motion = createSwitchRow({
    id: 'appearanceMotion', icon: 'pause', title: 'appearance.reduceMotion', desc: 'appearance.motionHint',
    onChange: value => {
      store.reduceMotion = value;
      post({ type: 'setReduceMotion', value });
    },
  });
  let quickSection!: HTMLDetailsElement;
  let quickCount!: HTMLSpanElement;
  let openTray!: HTMLButtonElement;
  const quickList = document.createDocumentFragment();
  const shortcuts = quickControlChoices.map(
    ({ bit, title, icon }) => {
      const control = createSwitchRow({
        id: `quickShortcut${bit}`, title, icon, desc: null,
        onChange: visible => {
          store.quickControls = visible ? store.quickControls | bit : store.quickControls & ~bit;
          ctx.update('windows');
          post({ type: 'setQuickControls', value: store.quickControls });
        },
      });
      control.desc.hidden = true;
      quickList.append(control.row);
      return { bit, ...control };
    });
  const el = (
    <div class="wp-page wp-preferences wp-appearance-page">
      <section class="wp-group">
        <h2 class="wp-group__title" l:text="windows.theme" />
        <div class="wp-list wp-settings-rows">
          <div class="wp-theme-options">{theme.el}<p class="wp-row__desc" id="windowsThemeDesc" l:text="windows.themeDesc" /></div>
          {accent.row}
          {motion.row}
        </div>
      </section>
      <section class="wp-group">
        <h2 class="wp-group__title" l:text={isPairside ? 'settings.windowAndTray' : 'appearance.window'} />
        <div class="wp-list wp-settings-rows">
          {layout.order}
          {isPairside && player.row}
          {isPairside && <details class="wp-settings-fold" ref={quickSection}>
            <summary class="wp-row">
              <span class="wp-row__lead"><Icon name="compact" /></span>
              <span class="wp-row__text"><span class="wp-row__title" l:text="window.quickControls" /></span>
              <span class="wp-row__desc" ref={quickCount} />
              <Icon name="chevron-down" />
            </summary>
            <p class="wp-row__desc wp-quick-hint" l:text="quick.hint" />
            {quickList}
            <div class="wp-quick-links">
              <button type="button" class="wp-link" l:text="quick.keys" onclick={() => ctx.go('hotkeys', 'quick')} />
              <button type="button" class="wp-link" l:text="quick.open" ref={openTray} onclick={() => post({ type: 'openCompactWindow' })} />
            </div>
          </details>}
          {layout.size}
        </div>
      </section>
      {isPairside && <section class="wp-group" ref={artwork}>
        <h2 class="wp-group__title" l:text="artwork.title" />
        <div class="wp-list wp-settings-rows">
          <div class="wp-row wp-row--stack">
            <p class="wp-row__desc" role="status" ref={artworkInfo} />
            <div class="wp-artwork-actions">
              <button type="button" class="wp-btn wp-btn--secondary" l:text="artwork.import" ref={importArtwork}
                onclick={() => post({ type: 'importArtwork' })} />
              <button type="button" class="wp-link" l:text="artwork.clear" ref={clearArtwork}
                onclick={() => post({ type: 'clearArtwork' })} hidden />
            </div>
          </div>
        </div>
      </section>}
      <section class="wp-group" ref={headphoneGroup} hidden>
        <h2 class="wp-group__title">AirPods Max</h2>
        <div class="wp-list wp-settings-rows">
          <label class="wp-row wp-finish-picker">
            {finishImage}
            <span class="wp-row__text"><span class="wp-row__title" id="headphoneFinishTitle" l:text="appearance.maxFinish" /></span>
            <select class="wp-choice" aria-labelledby="headphoneFinishTitle" ref={finishPicker} onchange={() => {
              const device = current();
              if (device && device.model === finishModel) post({ type: 'setMaxFinish', id: device.id, value: finishPicker.value });
            }}>
              <option value="" l:text="appearance.defaultFinish" />
            </select>
          </label>
        </div>
      </section>
    </div>
  ) as HTMLDivElement;
  return {
    el, anchors: { order: layout.order, motion: motion.row, size: layout.size, finish: finishPicker,
      ...(isPairside ? { quickControls: quickSection, overviewPlayer: player.row, artwork } : {}) },
    enter: () => { if (isPairside) post({ type: 'readArtworkStatus' }); },
    sections: { windows: () => {
      theme.set(getTheme());
      setChecked(accent.input, getUseAccent());
      setChecked(motion.input, store.reduceMotion);
      setChecked(player.input, !store.hideOverviewPlayer);
      for (const item of shortcuts) setChecked(item.input, !!(store.quickControls & item.bit));
      if (quickCount) setText(quickCount, t('settings.trayCount', {
        count: shortcuts.filter(item => item.input.checked).length, total: shortcuts.length,
      }));
      layout.render();
      renderFinish();
      if (artworkInfo && importArtwork && clearArtwork) {
        const state = store.artworkStatus;
        setText(artworkInfo, t(state?.busy ? 'artwork.loading' : state?.notice ? `artwork.${state.notice}` :
          hasImportedArtwork ? 'artwork.active' : 'artwork.hint'));
        setDisabled(importArtwork, !!state?.busy);
        setDisabled(clearArtwork, !!state?.busy);
        setHidden(clearArtwork, state?.notice === 'cleared' || (!hasImportedArtwork && state?.notice !== 'imported'));
      }
    }, hero: () => {
      renderFinish();
      if (openTray) setHidden(openTray, !current());
    } },
  };
  function renderFinish() {
    const device = current();
    const model = device?.model;
    const finishes = headphoneFinishes(model);
    setHidden(headphoneGroup, finishes.length === 0);
    if (!device || finishes.length === 0) return;
    if (model !== finishModel) {
      finishModel = model;
      finishPicker.length = 1;
      for (const finish of finishes) finishPicker.add(new Option(finish.label, finish.id));
    }
    const value = store.maxFinishes[device.id];
    finishPicker.value = finishes.some(finish => finish.id === value) ? value : '';
    const image = deviceArtwork(device, false, finishPicker.value).headphone;
    setAttr(finishImage, 'src', image ?? null);
    setHidden(finishImage, !image);
  }
}
