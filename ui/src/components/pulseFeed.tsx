import { createSwitchRow } from './switchRow';
import { setChecked, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { t } from '../i18n';
import { store } from '../state';
import { Icon } from '../icons';

const example = `$pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'Parity.Device.v1', 'In')
try {
    $pipe.Connect(3000)
    $reader = [System.IO.StreamReader]::new($pipe)
    $reader.ReadLine() | ConvertFrom-Json
} finally {
    $pipe.Dispose()
}`;

export function createPulseFeed() {
  let devicePanel!: HTMLDetailsElement, sharing!: HTMLDivElement, deviceStatus!: HTMLSpanElement,
    deviceFeedback!: HTMLParagraphElement, code!: HTMLTextAreaElement;
  const deviceToggle = createSwitchRow({
    id:'deviceFeedEnabled', title:'deviceFeed.enable', desc:'deviceFeed.hint', stack:true,
    onChange: value => {
      setDisabled(deviceToggle.input,true);
      post({type:'setDeviceFeed',value});
    }
  });
  const copyExample = async () => {
    try {
      await navigator.clipboard.writeText(example);
      setText(deviceFeedback,t('deviceFeed.copied'));
    } catch {
      setHidden(code,false);
      code.focus();
      code.select();
    }
  };
  let links!: HTMLDivElement;
  let status!: HTMLParagraphElement;
  let fallback!: HTMLInputElement;
  let panel!: HTMLDetailsElement, feedState!: HTMLSpanElement;
  let rotate!: HTMLButtonElement;
  let replacing: string | null = null;
  const clearLink = () => {
    fallback.value = '';
    setHidden(fallback, true);
    setText(status, '');
  };
  const toggle = createSwitchRow({
    id: 'pulseFeedEnabled', title: 'pulse.feed.enable', desc: 'pulse.feed.hint',
    onChange: value => {
      setDisabled(toggle.input, true);
      clearLink();
      post({ type: 'setPulseFeed', value });
    },
  });
  async function copy(kind: 'overlay' | 'data') {
    const url = store.pulseFeed?.[kind];
    if (!url || replacing || toggle.input.disabled) return;
    const current = () => panel.open && !replacing && !toggle.input.disabled && store.pulseFeed?.[kind] === url;
    clearLink();
    try {
      await navigator.clipboard.writeText(url);
      if (!current()) return;
      setText(status, t('pulse.feed.copied'));
    } catch {
      if (!current()) return;
      fallback.value = url;
      setHidden(fallback, false);
      fallback.focus();
      fallback.select();
      setText(status, t('pulse.feed.manualCopy'));
    }
  }
  const el = (
    <section class="wp-group wp-pulse-feed" aria-labelledby="pulseFeedHeading">
      <h2 class="wp-group__title" id="pulseFeedHeading" l:text="pulse.feed.title" />
      <details class="wp-tool-details wp-device-api" ref={devicePanel} ontoggle={() => {
        if (devicePanel.open) post({type:'readDeviceFeed'});
        else { setHidden(code,true); setText(deviceFeedback,''); }
      }}>
        <summary><Icon name="preview-wave" /><span l:text="deviceFeed.title" /><span class="wp-feed-state" ref={deviceStatus} /><Icon name="chevron-down" /></summary>
        <div class="wp-list">
          {deviceToggle.row}
          <div class="wp-api-example" ref={sharing} hidden>
            <code>Parity.Device.v1</code>
            <p l:text="deviceFeed.how" />
            <button class="wp-link" type="button" l:text="deviceFeed.copy" onclick={() => void copyExample()} />
            <textarea ref={code} hidden l:aria-label="deviceFeed.copy" />
          </div>
          <p class="wp-pulse-feed-status" role="status" ref={deviceFeedback} />
        </div>
      </details>
      <details class="wp-tool-details" ref={panel} ontoggle={() => {
        if (panel.open) post({ type: 'readPulseFeed' });
        else clearLink();
      }}>
        <summary><Icon name="pulse" /><span l:text="pulse.feed.summary" /><span class="wp-feed-state" ref={feedState} /><Icon name="chevron-down" /></summary>
        <div class="wp-list">
          {toggle.row}
          <div class="wp-row wp-row--stack" ref={links} hidden>
            <p class="wp-pulse-feed-hint" l:text="pulse.feed.privateLink" />
            <div class="wp-pulse-feed-links">
              <button class="wp-btn wp-btn--secondary" type="button" l:text="pulse.feed.copyOverlay" onclick={() => void copy('overlay')} />
              <button class="wp-btn wp-btn--secondary" type="button" l:text="pulse.feed.copyData" onclick={() => void copy('data')} />
              <button class="wp-link" type="button" ref={rotate} l:text="pulse.feed.rotate" onclick={() => {
                if (replacing || toggle.input.disabled || !store.pulseFeed?.overlay) return;
                clearLink();
                replacing = store.pulseFeed.overlay;
                setDisabled(rotate, true);
                post({ type: 'rotatePulseFeed' });
              }} />
            </div>
            <input type="text" ref={fallback} l:aria-label="pulse.feed.url" hidden />
          </div>
          <p class="wp-pulse-feed-status" role="status" ref={status} />
        </div>
      </details>
    </section>
  ) as HTMLElement;

  fallback.readOnly = true;
  code.readOnly = true;
  code.value = example;
  const renderDevice = () => {
    const state = store.deviceFeed;
    const enabled = state?.enabled === true;
    setChecked(deviceToggle.input, enabled);
    setDisabled(deviceToggle.input, !state);
    setHidden(sharing,!enabled);
    setHidden(code,true);
    deviceStatus.classList.toggle('is-on',enabled);
    setText(deviceStatus,t(enabled ? 'deviceFeed.on' : 'deviceFeed.off'));
    setText(deviceFeedback,state?.unavailable ? t('deviceFeed.failed') : '');
  };
  setDisabled(deviceToggle.input,true);
  setDisabled(toggle.input,true);
  return { el, devicePanel, panel, enter: () => post({type:'readDeviceFeed'}), render: () => {
    renderDevice();
    const state = store.pulseFeed;
    const enabled = !!state?.overlay;
    setDisabled(toggle.input, !state);
    setChecked(toggle.input, enabled);
    setHidden(links, !enabled);
    feedState.classList.toggle('is-on', enabled);
    setText(feedState, state ? t(enabled ? 'deviceFeed.on' : 'deviceFeed.off') : '');
    if (!enabled || replacing) clearLink();
    if (state?.unavailable) setText(status, t('pulse.feed.unavailable'));
    else if (replacing && enabled && state?.overlay !== replacing && panel.open) {
      setText(status, t('pulse.feed.replaced'));
      status.scrollIntoView({ block: 'nearest' });
    }
    if (state?.unavailable || !enabled || state?.overlay !== replacing) replacing = null;
    setDisabled(rotate, !!replacing);
  } };
}
