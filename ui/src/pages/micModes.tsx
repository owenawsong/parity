import { Choice, createChoiceList } from '../components/choiceList';
import { WeightMeter } from '../components/weightMeter';
import { setAttr, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { bindText, labelsVersion, t } from '../i18n';
import { Icon } from '../icons';
import type { MicMode, MicOption } from '../protocol';
import { applyMicConfig, current, effectiveMode, live, store } from '../state';
import { createCheck, createLoading, type Mark } from './enhancement';
import type { Ctx } from './page';

type Hint = { el: HTMLSpanElement; option: MicOption };
type ModelGroup = { rows: Map<string, HTMLButtonElement>; check: Mark; summary: HTMLSpanElement };

const MODES: MicMode[] = ['standard', 'voiceIsolation', 'wideSpectrum'];
const MODE_MIN = 1;
const RAW = 'raw';
// MMAC/s from which the hint shows GMAC/s.
const GMAC = 1000;

export const createProcessingModels = (ctx: Ctx) => {
  const modes = createChoiceList<MicMode>({
    items: [
      { value: 'standard', label: 'mic.standard' },
      { value: 'voiceIsolation', label: 'mic.voiceIsolation' },
      { value: 'wideSpectrum', label: 'mic.wideSpectrum' },
    ],
    onPick: (mode) => {
      const enabled = store.micEnabled;
      const on = !enabled.has(mode);
      if (!on && enabled.size <= MODE_MIN) {
        return;
      }
      const next: MicMode[] = [];
      for (const m of MODES) {
        if (m === mode ? on : enabled.has(m)) {
          next.push(m);
        }
      }
      applyMicConfig({ ...store.micConfig, modes: next });
      post({ type: 'setMicModes', modes: next });
      ctx.update('mic');
    },
  });

  const groups = {} as Record<MicMode, ModelGroup>;
  const hints: Hint[] = [];
  const load = createLoading();
  let hintsVersion = -1;

  let modeHint!: HTMLParagraphElement;
  const el = (
    <div class="wp-mic-models wp-tool-details__body" role="group" l:aria-label="mic.modesGroup"
      aria-describedby="micModeHint">
      <p class="wp-row__desc" id="micModeHint" role="status" ref={modeHint} />
    </div>
  ) as HTMLDivElement;
  for (const [index, mode] of MODES.entries()) {
    const toggle = modes.rows[index];
    toggle.id = `${mode}ModelsTitle`;
    const modelId = `${mode}CurrentModel`;
    const listId = `${mode}Models`;
    let trigger!: HTMLButtonElement;
    let summary!: HTMLSpanElement;
    let list!: HTMLDivElement;
    const rows = new Map<string, HTMLButtonElement>();
    const expand = (open: boolean) => {
      setHidden(list, !open);
      setAttr(trigger, 'aria-expanded', String(open));
    };
    // Keep a single tab stop in each model list. Escape returns to this
    // picker, leaving the surrounding Processing models section open.
    const navigate = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const options = [...rows.values()];
      const index = options.indexOf(e.target as HTMLButtonElement);
      if (index < 0) return;
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        expand(false);
        trigger.focus();
        return;
      }
      const rtl = document.documentElement.dir === 'rtl';
      let next: number;
      switch (e.key) {
        case 'ArrowDown': next = index + 1; break;
        case 'ArrowUp': next = index - 1; break;
        case 'ArrowRight': next = index + (rtl ? -1 : 1); break;
        case 'ArrowLeft': next = index + (rtl ? 1 : -1); break;
        case 'Home': next = 0; break;
        case 'End': next = options.length - 1; break;
        default: return;
      }
      e.preventDefault();
      const item = options[(next + options.length) % options.length];
      item.focus();
      if (item !== options[index]) item.click();
    };
    el.append(
      <div class="wp-mode-pair">
        {toggle}
        <button type="button" class="wp-mode-model" ref={trigger} aria-expanded="false" aria-controls={listId}
          aria-labelledby={`${toggle.id} ${modelId}`} onclick={() => expand(!!list.hidden)}>
          <span id={modelId} ref={summary} /><Icon name="chevron-down" />
        </button>
        <div class="wp-list" id={listId} role="radiogroup" aria-labelledby={toggle.id}
          ref={list} hidden onkeydown={navigate} />
      </div>,
    );
    for (const option of store.micCatalog[mode]) {
      const pick = (): void => {
        store.micConfig.models[mode] = option.id;
        post({ type: 'setMicModel', mode, name: option.id });
        ctx.update('mic');
      };
      let row: HTMLButtonElement;
      if (option.id === RAW) {
        row = Choice(
          'radio',
          bindText('mic.raw'),
          pick,
          (
            <span class="wp-row__desc">{bindText('mic.rawDesc')}</span>
          ) as HTMLSpanElement,
        );
      } else {
        const hint = (<span />) as HTMLSpanElement;
        hints.push({ el: hint, option });
        row = Choice(
          'radio',
          option.name || option.id,
          pick,
          (
            <span class="wp-row__desc wp-weight">
              {WeightMeter(option.weight)}
              {hint}
            </span>
          ) as HTMLSpanElement,
        );
      }
      rows.set(option.id, row);
      list.append(row);
    }
    setDisabled(trigger, rows.size === 0);
    groups[mode] = { rows, check: createCheck(), summary };
  }

  const renderHints = (): void => {
    const format = new Intl.NumberFormat(document.documentElement.lang, {
      maximumFractionDigits: 1,
    });
    for (const { el: hint, option } of hints) {
      const delay = format.format(option.latencyMs);
      const threads = option.threads;
      const mmacs = option.mmacs;
      let compute: string;
      if (mmacs === 0) {
        compute = t('mic.computeDsp');
      } else if (mmacs >= GMAC) {
        compute = `${format.format(mmacs / GMAC)} GMAC/s`;
      } else {
        compute = `${format.format(mmacs)} MMAC/s`;
      }
      setText(
        hint,
        threads > 1
          ? t('mic.usageThreads', { threads, compute, delay })
          : t('mic.usage', { compute, delay }),
      );
    }
  };

  const render = (): void => {
    if (hintsVersion !== labelsVersion) {
      hintsVersion = labelsVersion;
      renderHints();
    }
    const models = store.micConfig.models;
    const d = current();
    const active = d && effectiveMode(d.host.micMode);
    const minimum = store.micEnabled.size === MODE_MIN;
    setText(modeHint, t(minimum ? 'mic.modeMinimum' : 'mic.modeHint'));
    for (const [index, mode] of MODES.entries()) {
      modes.set(mode, store.micEnabled.has(mode));
      setDisabled(modes.rows[index], minimum && store.micEnabled.has(mode));
      setAttr(modes.rows[index], 'aria-current', active === mode ? 'true' : null);
      const group = groups[mode];
      const model = store.micCatalog[mode].find(option => option.id === models[mode]);
      setText(group.summary, model?.id === RAW ? t('mic.raw') : model?.name || models[mode] || '—');
      const checked = group.rows.get(models[mode]) ?? null;
      group.check(checked);
      const tabStop = checked ?? group.rows.values().next().value;
      for (const row of group.rows.values()) {
        const tabIndex = row === tabStop ? 0 : -1;
        if (row.tabIndex !== tabIndex) row.tabIndex = tabIndex;
      }
    }
    const loadingId = store.micLoading.mode;
    load(
      d && live(d) && active && loadingId !== null
        ? (groups[active].rows.get(loadingId) ?? null)
        : null,
    );
  };

  return { el, render };
};
