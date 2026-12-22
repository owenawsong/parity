import { createDevicePreferences } from '../components/devicePreferences';
import { createNearbyPreference } from '../components/layoutPreferences';
import { NavRow } from '../components/common';
import { createSwitchRow } from '../components/switchRow';
import { setAttr, setChecked, setDisabled, setHidden, setText } from '../dom';
import { deviceArtwork } from '../hardwareArt';
import { isPairside, post } from '../host';
import { t } from '../i18n';
import { Icon } from '../icons';
import { LegalFoot } from './legal';
import { capsOf, current, live, store, updateText } from '../state';
import { getTheme } from '../theme';

import type { Ctx, Page } from './page';

export const createWindowsSettings = (ctx: Ctx): Page => {
  let pendingCharge: { device: string; target: boolean; timer: number } | undefined;
  const clearPendingCharge = () => {
    if (pendingCharge) window.clearTimeout(pendingCharge.timer);
    pendingCharge = undefined;
  };
  const charge = createSwitchRow({
    id: 'optimizedChargingTitle', title: 'prefs.optimizedCharging', desc: null, icon: 'bolt',
    onChange: value => {
      const d = current();
      const state = d && live(d);
      if (!d || !state?.ready || typeof state.optimizedCharging !== 'boolean') return;
      clearPendingCharge();
      pendingCharge = { device: d.id, target: value, timer: window.setTimeout(() => {
        clearPendingCharge();
        ctx.update('features');
      }, 2000) };
      post({ type: 'setOptimizedCharging', id: d.id, value });
      ctx.update('features');
    },
  });
  charge.input.setAttribute('aria-describedby', charge.desc.id);
  charge.desc.setAttribute('role', 'status');
  let deviceName!: HTMLHeadingElement;
  let deviceModel!: HTMLParagraphElement;
  let deviceArt!: HTMLSpanElement;
  let deviceSection!: HTMLElement;
  let deviceInformation!: HTMLDetailsElement;
  let deviceInformationTrigger!: HTMLElement;
  let modelInfoRow!: HTMLDivElement;
  let modelValue!: HTMLElement;
  let firmwareLabel!: HTMLElement;
  let firmwareValue!: HTMLElement;
  let modelArtKey = '';
  let informationDevice = '';

  let langValue!: HTMLSpanElement;
  let themeValue!: HTMLSpanElement;
  let toLanguage!: HTMLButtonElement;
  const nearby = createNearbyPreference();
  const popupBatteries = createSwitchRow({
    id: 'popupSeparateBatteriesTitle',
    title: 'prefs.popupSeparateBatteries',
    desc: 'prefs.popupSeparateBatteriesDesc',
    icon: 'battery',
    onChange: value => post({ type: 'setPopupSeparateBatteries', value }),
  });
  const startup = createSwitchRow({
    id: 'startupTitle',
    icon: 'power',
    title: 'windows.startup',
    desc: 'windows.startupDesc',
    onChange: (value) => {
      store.startup = value;
      post({ type: 'setStartup', value });
    },
  });
  const autoUpdate = createSwitchRow({
    id: 'autoUpdateTitle',
    icon: 'download',
    title: 'update.auto',
    desc: 'update.autoDesc',
    onChange: (value) => {
      store.update.auto = value;
      post({ type: 'setAutoUpdate', value });
    },
  });
  let versionText!: HTMLSpanElement;
  let updateStatus!: HTMLSpanElement;
  let updateBtn!: HTMLButtonElement;
  let updateGroup!: HTMLElement;
  let aboutVersion!: HTMLSpanElement;
  let aboutRow!: HTMLParagraphElement;
  let appearance!: HTMLButtonElement;
  const legal = LegalFoot(ctx, isPairside ? 'about.title' : 'legal.link');
  const devicePreferences = createDevicePreferences(ctx, 'basic');
  let resumeRow!: HTMLLabelElement;
  let resumeSelect!: HTMLSelectElement;
  const batteryHistory = NavRow({ icon: 'battery', title: 'battery.history', onclick: () => ctx.go('battery') });
  setHidden(batteryHistory, !isPairside);
  let basicOffline!: HTMLParagraphElement;
  let resumeHint!: HTMLSpanElement;
  let advanced!: HTMLButtonElement;
  let advancedSummary!: HTMLSpanElement;
  const addPair = NavRow({ icon: 'plus', title: 'pair.title', onclick: () => ctx.go('pair') });
  const connectionHelp = NavRow({ icon: 'bluetooth', title: 'settings.connectionHelp', desc: 'settings.connectionHelpHint',
    onclick: () => ctx.go('advanced', 'diagnostics') });

  const toCaseFinder = NavRow({ icon: 'locator', title: 'finder.title', onclick: () => ctx.go('caseFinder') });
  const el = (
    <div class="wp-page wp-preferences wp-app-settings">
      <section class="wp-group wp-settings-device" aria-labelledby="deviceSettingsTitle" ref={deviceSection} hidden>
        <div class="wp-list wp-settings-rows">
          <div class="wp-settings-profile">
            <header class="wp-settings-identity">
              <span class="wp-settings-product" aria-hidden="true" ref={deviceArt} />
              <div><h2 id="deviceSettingsTitle" ref={deviceName} /><p ref={deviceModel} /></div>
            </header>
            <details class="wp-device-information" ref={deviceInformation} hidden>
              <summary ref={deviceInformationTrigger} l:aria-label="settings.deviceInformation"><Icon name="info" /></summary>
              <dl>
                <div ref={modelInfoRow}><dt l:text="settings.modelNumber" /><dd ref={modelValue} /></div>
                <div><dt ref={firmwareLabel} /><dd ref={firmwareValue} /></div>
              </dl>
            </details>
          </div>
          <p class="wp-settings-device-note" l:text="prefs.airpodsOffline" ref={basicOffline} hidden />
          {devicePreferences.rows}
          <label class="wp-row wp-settings-dependent" ref={resumeRow} hidden>
            <span class="wp-row__text">
              <span class="wp-row__title" id="ear-resume-title" l:text="features.earResume" />
              <span class="wp-row__desc" ref={resumeHint} l:text="features.earResumeOff" hidden />
            </span>
            <select class="wp-choice" aria-labelledby="ear-resume-title" ref={resumeSelect} onchange={() => {
              const device = current();
              if (device) post({ type: 'setHostSetting', id: device.id, name: 'earResumeSeconds', value: Number(resumeSelect.value) });
            }}>
              <option value="15" l:text="features.earResumeShort" />
              <option value="60" l:text="features.earResumeLong" />
              <option value="0" l:text="features.earResumeManual" />
            </select>
          </label>
          {charge.row}
          {nearby.row}
          <div class="wp-settings-tools">{batteryHistory}{toCaseFinder}</div>
        </div>
      </section>
      <section class="wp-group wp-settings-general" aria-labelledby="generalTitle">
        <h2 class="wp-group__title" id="generalTitle" l:text="settings.application" />
        <div class="wp-list wp-settings-rows">
          <button type="button" class="wp-row wp-row--nav wp-settings-value" ref={appearance} onclick={() => ctx.go('appearance')}>
            <span class="wp-row__lead"><Icon name="appearance" /></span>
            <span class="wp-row__text"><span class="wp-row__title" l:text="windows.appearance" /></span>
            <span class="wp-row__end"><span ref={themeValue} /><Icon name="chevron-right" /></span>
          </button>
          <button type="button" class="wp-row wp-row--nav wp-settings-value" ref={toLanguage} onclick={() => ctx.go('language')}>
            <span class="wp-row__lead"><Icon name="globe" /></span>
            <span class="wp-row__text"><span class="wp-row__title" l:text="lang.title" /></span>
            <span class="wp-row__end"><span ref={langValue} /><Icon name="chevron-right" /></span>
          </button>
          {startup.row}
          {isPairside && popupBatteries.row}
          <button type="button" class="wp-row wp-row--nav" ref={advanced} onclick={() => ctx.go('advanced')}>
            <span class="wp-row__lead"><Icon name="adjustments" /></span>
            <span class="wp-row__text">
              <span class="wp-row__title" l:text="overview.advanced" />
              <span class="wp-row__desc" ref={advancedSummary} />
            </span>
            <span class="wp-row__end"><Icon name="chevron-right" /></span>
          </button>
        </div>
      </section>
      <section class="wp-group wp-settings-connection" aria-labelledby="settingsConnectionTitle">
        <h2 class="wp-group__title" id="settingsConnectionTitle" l:text="settings.connection" />
        <div class="wp-list wp-settings-rows">
          {addPair}
          {isPairside && connectionHelp}
        </div>
      </section>
      <section class="wp-group wp-settings-updates" ref={updateGroup}>
        <h2 class="wp-group__title" l:text="update.title" />
        <div class="wp-list wp-settings-rows">
          <div class="wp-row wp-update-availability">
            <span class="wp-row__lead"><Icon name="info" /></span>
            <div class="wp-row__text">
              <span class="wp-row__title" ref={versionText} />
              <span class="wp-row__desc" role="status" ref={updateStatus} />
            </div>
            <span class="wp-row__end">
              <button
                type="button"
                class="wp-btn wp-btn--secondary"
                ref={updateBtn}
                onclick={() => {
                  post({
                    type: store.update.available ? 'updateNow' : 'checkUpdate',
                  });
                }}
              />
            </span>
          </div>
          {autoUpdate.row}
        </div>
      </section>
      <footer class="wp-settings-footer">
        <p ref={aboutRow} hidden><span l:text="app.name" /> · <span ref={aboutVersion} /></p>
        {isPairside && <button type="button" class="wp-btn wp-btn--secondary"
          onclick={() => ctx.go('legal', 'updates')} l:text="update.title" />}
        {legal.el}
      </footer>
    </div>
  ) as HTMLDivElement;

  const renderDeviceHeading = (d: NonNullable<ReturnType<typeof current>>): void => {
    setText(deviceName, d.name || d.model);
    const status = t(`status.${d.conn}`);
    const sameName = !d.name || !d.model || d.name.trim().toLowerCase() === d.model.trim().toLowerCase();
    setText(deviceModel, sameName ? status : `${d.model} · ${status}`);
    setAttr(deviceInformationTrigger, 'title', t('settings.deviceInformation'));
    if (informationDevice !== d.id) {
      deviceInformation.open = false;
      informationDevice = d.id;
    }
    setHidden(deviceInformation, !d.modelNumber && !d.firmwareBuild);
    setHidden(modelInfoRow, !d.modelNumber);
    setText(modelValue, d.modelNumber ?? '');
    setText(firmwareLabel, t(d.firmwareBuild && !d.firmwareLive ? 'settings.lastFirmwareBuild' : 'settings.firmwareBuild'));
    setText(firmwareValue, d.firmwareBuild ?? t(d.conn === 'connected' ? 'settings.firmwareUnavailable' : 'settings.firmwareConnect'));
    setAttr(modelValue, 'dir', d.modelNumber ? 'ltr' : null);
    setAttr(firmwareValue, 'dir', d.firmwareBuild ? 'ltr' : null);
    const art = deviceArtwork(d, false, store.maxFinishes[d.id]);
    const poster = art.headphone ?? art.right ?? '';
    if (modelArtKey === poster) return;
    modelArtKey = poster;
    const image = new Image();
    setAttr(image, 'src', poster || null);
    image.alt = '';
    deviceArt.replaceChildren(image);
  };

  const render = (): void => {
    setChecked(popupBatteries.input, store.popupSeparateBatteries);
    setChecked(startup.input, store.startup);
    const theme = getTheme();
    setText(themeValue, t(theme === 'auto' ? 'windows.themeAuto' : theme === 'light' ? 'windows.themeLight' : 'windows.themeDark'));
    const lang = store.languageByCode.get(store.language);
    setText(langValue, lang ? lang.originalName : t('lang.sameAsWindows'));
    setAttr(langValue, 'lang', lang?.code ?? null);
    const d = current();
    setHidden(deviceSection, !d);
    setHidden(advanced, !d && !isPairside);
    const audio = d ? 'settings.bluetoothAudio' : 'diagnostics.title';
    setText(advancedSummary, d && capsOf(d).has('listeningMode')
      ? t('settings.advancedSummary') : `${t('settings.windowsAudio')} · ${t(audio)}`);
    if (!d) return;
    renderDeviceHeading(d);
    resumeSelect.value = String(d.host.earResumeSeconds ?? 15);
    nearby.render();
  };

  const renderDeviceTools = () => {
    const d = current();
    if (!d) return;
    const caps = capsOf(d);
    const st = live(d);
    const pods = st ?? d.saved;
    const hasCharge = typeof st?.optimizedCharging === 'boolean';
    if (pendingCharge && (!hasCharge || d.id !== pendingCharge.device || pendingCharge.target === st?.optimizedCharging))
      clearPendingCharge();
    setHidden(charge.row, !hasCharge);
    setDisabled(charge.input, !st?.ready || !!pendingCharge);
    setChecked(charge.input, pendingCharge?.target ?? (st?.optimizedCharging === true));
    setAttr(charge.row, 'aria-busy', pendingCharge ? 'true' : null);
    setText(charge.desc, t(pendingCharge ? 'prefs.optimizedChargingPending' : 'prefs.optimizedChargingDesc'));
    const finder = d.model === 'AirPods Pro 3' && d.hasKeys;
    setHidden(toCaseFinder, !finder);
    devicePreferences.render();
    setHidden(resumeRow, !isPairside || !caps.has('earDetection'));
    resumeSelect.disabled = pods.earDetection === false;
    setHidden(resumeHint, !resumeSelect.disabled);
    const hasBasics = devicePreferences.features.some(f => caps.has(f.def.key));
    setHidden(basicOffline, !!st?.ready || !hasBasics);
  };

  const renderUpdate = (): void => {
    const u = store.update;
    const external = isPairside || u.managedExternally === true;
    setHidden(updateGroup, external);
    setHidden(aboutRow, !external);
    if (external) {
      setText(aboutVersion, t('windows.version', { version: u.version }));
      return;
    }
    const busy =
      u.status === 'checking' ||
      u.status === 'downloading' ||
      u.status === 'installing';
    setText(versionText, t('update.version', { version: u.version }));
    // "Update now" restarts the service, which pauses Bluetooth.
    setText(
      updateStatus,
      u.available && !busy
        ? `${updateText()} ${t('update.nowDesc')}`
        : updateText(),
    );
    setText(updateBtn, t(u.available ? 'update.now' : 'update.check'));
    setDisabled(updateBtn, busy);
    setChecked(autoUpdate.input, u.auto);
  };

  return {
    el,
    anchors: { appearance, updates: updateGroup, nearby: nearby.row, popupBatteries: popupBatteries.row, startup: startup.row, advanced, earResume: resumeRow, deviceInformation, connectionHelp,
      optimizedCharging: charge.row, ...devicePreferences.anchors },
    sections: { windows: render, features: renderDeviceTools, hero: renderDeviceTools, update: renderUpdate },
    returnFocus: from => {
      if (from === 'battery') return batteryHistory;
      if (from === 'caseFinder') return toCaseFinder;
      if (from === 'appearance') return appearance;
      if (from === 'advanced') return advanced;
      if (from === 'pair') return addPair;
      if (from === 'legal') return legal.link;
      if (from === 'language') return toLanguage;
      return null;
    },
  };
};
