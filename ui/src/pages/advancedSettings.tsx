import { createAppleHearingHistory } from '../components/appleHearingHistory';
import { createPulseFeed } from '../components/pulseFeed';
import { createAdaptiveBalance } from '../components/adaptiveBalance';
import { NavRow, Note } from '../components/common';
import { createDevicePreferences } from '../components/devicePreferences';
import { createConnectionCheck } from '../components/connectionCheck';
import { connectionReport } from '../components/connectionReport';
import { t } from '../i18n';
import { createSwitchRow, type SwitchRow } from '../components/switchRow';
import { createWindowsSpatial } from '../components/windowsSpatial';
import { createPcEqualizer } from '../components/pcEqualizer';
import { setAttr, setChecked, setDisabled, setHidden, setText } from '../dom';
import { isPairside, post } from '../host';
import { Icon, Spinner } from '../icons';
import { capsOf, current, live, store } from '../state';
import type { Ctx, Page } from './page';

export const createAdvancedSettings = (ctx: Ctx): Page => {
  const hostToggle =
    (name: 'disableHandsFree' | 'lowLatency' | 'lowLatencyMic') =>
    (value: boolean): void => {
      const d = current();
      if (d) {
        d.host[name] = value;
        post({ type: 'setHostSetting', id: d.id, name, value });
        ctx.update('windows');
      }
    };
  const handsFree = createSwitchRow({
    id: 'hfpTitle',
    icon: 'speaker',
    title: 'windows.handsFree',
    desc: null,
    onChange: hostToggle('disableHandsFree'),
  });
  handsFree.input.setAttribute('aria-describedby', handsFree.desc.id);
  // Windows takes a few seconds to apply a change, so a spinner takes the switch's place meanwhile.
  const handsFreeSwitch = handsFree.row.lastElementChild as HTMLElement;
  const handsFreeSpin = (
    <span
      class="wp-switch-spin"
      role="img"
      l:aria-label="common.checking"
      hidden
    >
      <Spinner class="wp-spinner--sm" />
    </span>
  ) as HTMLSpanElement;
  handsFree.row.append(handsFreeSpin);
  const latency = createSwitchRow({
    id: 'latencyTitle',
    icon: 'latency',
    title: 'windows.latency',
    desc: 'windows.latencyDesc',
    stack: true,
    onChange: hostToggle('lowLatency'),
  });
  const latencyNote = Note({ label: 'windows.latencyNote', warning: true });
  latencyNote.hidden = true;
  latency.row.append(latencyNote);
  const micLatency = createSwitchRow({
    id: 'micLatencyTitle',
    icon: 'mic',
    title: 'windows.latencyMic',
    desc: 'windows.latencyMicDesc',
    stack: true,
    onChange: hostToggle('lowLatencyMic'),
  });
  const micLatencyNote = Note({ label: 'windows.latencyMicNote', warning: true });
  micLatencyNote.hidden = true;
  micLatency.row.append(micLatencyNote);
  const deviceNote = Note({ label: 'windows.deviceOffline' });
  const devicePreferences = createDevicePreferences(ctx, 'advanced');
  const balance = createAdaptiveBalance(ctx, 'settingsAdaptiveStrength');
  const pulseFeed = createPulseFeed();
  const appleHistory = createAppleHearingHistory();
  let active = false;
  appleHistory.el.addEventListener('toggle', () => {
    if (active && appleHistory.el.open) appleHistory.enter();
    else appleHistory.leave();
  });
  const windowsSpatial = createWindowsSpatial();
  const pcEq = isPairside ? createPcEqualizer(() => ctx.go('audioMotion', 'routing')) : null;
  const mixer = NavRow({
    icon: 'mixer', title: 'mixer.title', desc: 'mixer.desc', onclick: () => ctx.go('mixer'),
  });
  let windowsGroup!: HTMLElement;
  let deviceSection!: HTMLElement;
  let deviceName!: HTMLHeadingElement;
  let bluetoothStatus!: HTMLSpanElement;
  let modeStatus!: HTMLSpanElement;
  let deviceAdvanced!: HTMLDetailsElement;
  let balanceBlock!: HTMLDivElement;
  let balanceHint!: HTMLDivElement;
  let reportSection!: HTMLElement, reportPanel!: HTMLDetailsElement, reportText!: HTMLTextAreaElement, copyStatus!: HTMLElement;
  const check = createConnectionCheck();
  const refreshReport = () => {
    if (!reportPanel.open) return;
    const device = current();
    const text = connectionReport(store.update.version, device, device ? live(device)?.ready : undefined,
      store.playbackOutput, store.adapterUnsupported, store.restartPending,
      check.snapshot(), device ? store.lastSpatialPlayback.get(device.id) : undefined);
    if (reportText.value !== text) {
      reportText.value = text;
      copyStatus.textContent = '';
    }
  };
  const copyReport = async () => {
    refreshReport();
    const text = reportText.value;
    try {
      await navigator.clipboard.writeText(text);
      if (active && reportPanel.open && reportText.value === text) setText(copyStatus, t('diagnostics.copied'));
    } catch {
      if (!active || !reportPanel.open || reportText.value !== text) return;
      reportText.focus();
      reportText.select();
      setText(copyStatus, t('diagnostics.manualCopy'));
    }
  };
  const el = (
    <div class="wp-page wp-preferences wp-advanced-page">
      <section class="wp-group" aria-labelledby="advancedDeviceTitle" ref={deviceSection}>
        <h2 class="wp-group__title" id="advancedDeviceTitle" ref={deviceName} />
        {deviceNote}
        <div class="wp-list wp-settings-rows">
          <details class="wp-settings-fold" ref={deviceAdvanced}>
            <summary class="wp-row">
              <span class="wp-row__lead"><Icon name="nc-adaptive" /></span>
              <span class="wp-row__text">
                <span class="wp-row__title" l:text="settings.listening" />
                <span class="wp-row__desc" ref={modeStatus} />
              </span>
              <Icon name="chevron-down" />
            </summary>
            <div class="wp-settings-balance" ref={balanceBlock}>
              {balance.el}
              <div class="wp-row wp-row--stack" ref={balanceHint}>
                <span class="wp-row__title" l:text="nc.strength" />
                <span class="wp-row__desc" l:text="overview.balanceHint" />
              </div>
            </div>
            {devicePreferences.rows}
          </details>
          <details class="wp-settings-fold">
            <summary class="wp-row">
              <span class="wp-row__lead"><Icon name="bluetooth" /></span>
              <span class="wp-row__text">
                <span class="wp-row__title" l:text="settings.bluetoothAudio" />
                <span class="wp-row__desc" ref={bluetoothStatus} />
              </span>
              <Icon name="chevron-down" />
            </summary>
            {handsFree.row}
            {latency.row}
            {micLatency.row}
          </details>
        </div>
      </section>
      <section class="wp-group" aria-labelledby="advancedPlaybackTitle" ref={windowsGroup}>
        <h2 class="wp-group__title" id="advancedPlaybackTitle" l:text="settings.windowsAudio" />
        <div class="wp-list wp-settings-rows">
          {mixer}
          {windowsSpatial.el}
          <button class="wp-row wp-row--nav" type="button" onclick={() => post({ type: 'openSoundSettings' })}>
            <span class="wp-row__lead"><Icon name="windows" /></span>
            <span class="wp-row__text"><span class="wp-row__title" l:text="soundWorkspace.soundSettings" /></span>
            <Icon name="external" />
          </button>
        </div>
        {pcEq?.el ?? ''}
      </section>
      <section class="wp-group" ref={reportSection} aria-labelledby="supportReportTitle">
        <h2 class="wp-group__title" id="supportReportTitle" l:text="diagnostics.title" />
        {check.el}
        <details class="wp-tool-details wp-report" ref={reportPanel} ontoggle={() => {
          if (reportPanel.open) refreshReport();
          else copyStatus.textContent = '';
        }}>
          <summary><Icon name="info" /><span l:text="diagnostics.report" /><Icon name="chevron-down" /></summary>
          <p l:text="diagnostics.reportPrivacy" />
          <textarea ref={reportText} l:aria-label="diagnostics.report" />
          <div class="wp-report__actions">
            <button type="button" class="wp-link" onclick={copyReport} l:text="diagnostics.copy" />
            <span role="status" ref={copyStatus} />
            {isPairside && <button type="button" class="wp-link" onclick={() => post({ type: 'openIssueForm' })}>
              <span l:text="diagnostics.openIssue" /><Icon name="external" />
            </button>}
          </div>
        </details>
      </section>
      {appleHistory.el}
      {pulseFeed.el}
    </div>
  ) as HTMLDivElement;
  reportText.readOnly = true;
  reportText.spellcheck = false;
  reportText.rows = 8;

  const renderHost = (row: SwitchRow, on: boolean, locked: boolean): void => {
    setChecked(row.input, on);
    setDisabled(row.input, locked);
  };
  const renderHostControls = () => {
    const d = current();
    setHidden(deviceSection, !d);
    if (pcEq) setHidden(pcEq.el, !d);
    if (!d) return;
    const locked = !live(d)?.ready;
    setText(deviceName, d.name || d.model);
    setHidden(deviceNote, !locked);
    setText(handsFree.desc, t(d.stereoMicSupported === false ? 'windows.handsFreeNoStereoMic' : 'windows.handsFreeDesc'));
    renderHost(handsFree, d.host.disableHandsFree, locked);
    const applying = store.handsFreeApplying.has(d.id);
    setAttr(handsFree.row, 'aria-busy', applying ? 'true' : null);
    const summary = [t(applying ? 'common.checking' : d.host.disableHandsFree ? 'settings.handsFreeOff' : 'settings.handsFreeOn')];
    if (d.host.lowLatency) summary.push(t('windows.latency'));
    if (d.stereoMicSupported !== false && d.host.lowLatencyMic) summary.push(t('windows.latencyMic'));
    setText(bluetoothStatus, summary.join(' · '));
    setHidden(handsFreeSwitch, applying);
    setHidden(handsFreeSpin, !applying);
    renderHost(latency, d.host.lowLatency, locked);
    setHidden(latencyNote, !d.host.lowLatency);
    setHidden(micLatency.row, d.stereoMicSupported === false);
    renderHost(micLatency, d.host.lowLatencyMic, locked);
    setHidden(micLatencyNote, !d.host.lowLatencyMic);
  };
  const renderDevice = () => {
    const d = current();
    if (!d) { setHidden(deviceAdvanced, true); return; }
    const caps = capsOf(d);
    const st = live(d);
    devicePreferences.render();
    const supported = caps.has('listeningMode') && caps.has('adaptive');
    const mode = st?.listeningMode;
    setText(modeStatus, mode ? t(`nc.${mode}`) : '');
    setHidden(modeStatus, !mode);
    setHidden(deviceAdvanced, !(st && supported) && !devicePreferences.features.some(f => caps.has(f.def.key)));
    setHidden(balanceBlock, !supported || !st);
    setHidden(balanceHint, st?.listeningMode === 'adaptive');
    balance.render(supported);
  };

  return { el, anchors: { audio: handsFree.row, latency: latency.row, latencyMic: micLatency.row, balance: balanceBlock,
      windowsSpatial: windowsGroup, diagnostics: reportSection, connectionReport: reportPanel,
      deviceFeed: pulseFeed.devicePanel, heartFeed: pulseFeed.panel,
      appleHistory: appleHistory.el, ...(pcEq ? { pcEq: pcEq.el } : {}), ...devicePreferences.anchors },
    sections: { windows: () => { renderHostControls(); refreshReport(); }, nc: renderDevice,
      hero: () => { check.syncDevice(); renderHostControls(); refreshReport(); pcEq?.render(); },
      features: () => { renderDevice(); windowsSpatial.refresh(); },
      windowsSpatial: windowsSpatial.paint, outputRoute: () => { windowsSpatial.refresh(); refreshReport(); check.outputChanged(); },
      connectionCheck: () => { check.paint(); refreshReport(); }, pulseFeed: pulseFeed.render, appleHistory: appleHistory.render,
      pcEq: pcEq?.render, spotifySpatial: pcEq?.render },
    enter: () => {
      active = true;
      pcEq?.enter();
      if (isPairside) pulseFeed.enter();
      windowsSpatial.enter();
      check.enter();
      if (appleHistory.el.open) appleHistory.enter();
    },
    leave: () => {
      active = false;
      pcEq?.leave();
      appleHistory.leave();
      windowsSpatial.leave();
      check.leave();
      reportPanel.open = false;
      copyStatus.textContent = '';
    },
    returnFocus: (from, previousFocus) => {
      if (from === 'mixer') return mixer;
      if (from === 'audioMotion' && pcEq && previousFocus === pcEq.routingLink && !pcEq.el.hidden) {
        pcEq.el.open = true;
        return pcEq.routingLink;
      }
      return null;
    } };
};
