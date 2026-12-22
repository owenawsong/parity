import { createSegmented } from '../components/segmented';
import { createSwitch } from '../components/common';
import { batteryForecast, compareBudReadings, individualBatteryForecast, readingRun, recentBatteryReading, repeatedGap } from '../components/batteryRunTime';
import { setChecked, setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { labelsVersion, t } from '../i18n';
import { Icon } from '../icons';
import type { BatteryHistory, BatteryPart, BatteryPoint, Conn, DeviceId } from '../protocol';
import { current, store } from '../state';
import type { Page } from './page';

const PARTS: BatteryPart[] = ['left', 'right', 'case', 'max'];
const GAP = 15 * 60_000;
// Always fit both traces, including extrema inside the stored time buckets.
// Leave at least 40 percentage points in view, so a 1% change remains small.
function chargeScale(points: BatteryPoint[], peers: (number | null)[], zoomed: boolean) {
  let low = 100, high = 0;
  for (const point of points) {
    low = Math.min(low, point.low);
    high = Math.max(high, point.high);
  }
  for (const value of peers) {
    if (value == null) continue;
    low = Math.min(low, value);
    high = Math.max(high, value);
  }
  const min = Math.max(0, Math.floor((low - 2) / 10) * 10);
  const max = Math.min(100, Math.ceil((high + 2) / 10) * 10);
  const span = Math.max(zoomed ? 20 : 40, max - min);
  const start = Math.max(0, Math.min(100 - span, Math.round((min + max - span) / 20) * 10));
  return { gridMin: start, gridMax: start + span };
}
const duration = (minutes: number) => {
  const hour = Math.floor(minutes/60), minute = minutes%60;
  return hour && minute ? t('battery.timeHoursMinutes',{h:hour,m:minute}) :
    hour ? t('battery.timeHours',{h:hour}) : t('battery.timeMinutes',{m:minute});
};
const partName = (part: BatteryPart) => t(part === 'left' ? 'battery.historyLeftEarbud' :
  part === 'right' ? 'battery.historyRightEarbud' : `battery.${part}`);
const estimateDuration = (forecast: {low: number; high: number}) => forecast.low === 0 ?
  t('battery.under',{time:duration(forecast.high)}) :
  t('battery.timeRange',{low:duration(forecast.low),high:duration(forecast.high)});

function estimateItem() {
  let label!: HTMLElement, value!: HTMLElement, context!: HTMLElement;
  const el = (
    <div class="wp-charge-forecast-item">
      <span ref={label} /><strong ref={value} /><span class="wp-charge-observed" ref={context} />
    </div>
  ) as HTMLDivElement;
  return {el, label, value, context};
}

export const createBatteryHistory = (): Page => {
  let active = false, watched: DeviceId | undefined, watchedPart: BatteryPart | undefined;
  let picked: number | undefined;
  let points: BatteryPoint[] = [];
  let comparison: (number | null)[] = [];
  let compareRow!: HTMLDivElement, thisBud!: HTMLSpanElement, otherBud!: HTMLSpanElement;
  let measured!: HTMLDivElement, measuredTitle!: HTMLSpanElement, measuredLevels!: HTMLElement;
  let zoom!: HTMLButtonElement, zoomed = false, chargingKey!: HTMLSpanElement;
  let expireForecast: number | undefined;
  let viewport!: HTMLDivElement, graph!: HTMLDivElement, stats!: HTMLDivElement, toggleRow!: HTMLDivElement;
  let legend!: HTMLSpanElement, period!: HTMLSpanElement, pct!: HTMLElement, detail!: HTMLElement, hint!: HTMLParagraphElement;
  let stamp!: HTMLSpanElement, latest!: HTMLButtonElement, high!: HTMLSpanElement, low!: HTMLSpanElement;
  let start!: HTMLSpanElement, end!: HTMLSpanElement, range!: HTMLElement, lastCharge!: HTMLElement;
  let marker!: HTMLSpanElement, peerMarker!: HTMLSpanElement, cursor!: HTMLSpanElement, middle!: HTMLSpanElement;
  let previous!: HTMLButtonElement, next!: HTMLButtonElement, position!: HTMLSpanElement;
  let estimateRow!: HTMLDivElement, pairRow!: HTMLDivElement, estimateTitle!: HTMLElement, estimate!: HTMLElement;
  let unavailableEstimate!: HTMLParagraphElement, chargingNote!: HTMLParagraphElement;
  const firstEstimate = estimateItem(), secondEstimate = estimateItem();
  let alertSelect!: HTMLSelectElement;
  let alertLabel!: HTMLLabelElement;
  let bothSelect!: HTMLSelectElement, bothRow!: HTMLDivElement;
  let saveNotice!: HTMLParagraphElement;
  let gapNote!: HTMLParagraphElement;
  let gridMin = 0, gridMax = 100;
  let painted: BatteryHistory | null | undefined;
  let paintedLocale = -1, paintedConn: Conn | undefined;
  let locale = '', date: Intl.DateTimeFormat, time: Intl.DateTimeFormat;
  const refreshFormats = () => {
    const language = document.documentElement.lang || 'en';
    if (locale === language) return;
    locale = language;
    date = new Intl.DateTimeFormat(locale, {month:'short', day:'numeric', hour:'numeric', minute:'2-digit'});
    time = new Intl.DateTimeFormat(locale, {hour:'numeric', minute:'2-digit'});
  };
  const percent = (n: number) => t('battery.pct', {pct:n});
  const tabs = createSegmented<BatteryPart>({name:'history-part', legend:'battery.history',
    items: PARTS.map(value => ({value, label: `battery.${value}` as const})),
    onChange: part => { store.batteryPart = part; render(); }});
  const sw = createSwitch('history-preference', enabled => {
    if (watched) post({type:'setBatteryHistory', id:watched, value:enabled});
  });
  sw.input.setAttribute('aria-describedby', 'history-retention');

  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 400 100'); svg.setAttribute('preserveAspectRatio', 'none');
  svg.setAttribute('aria-hidden', 'true');
  const layer = (name:string) => {
    const path = document.createElementNS(svg.namespaceURI!, 'path');
    path.setAttribute('class','wp-charge-chart__'+name);
    svg.append(path);
    return path;
  };
  const ranges = layer('range'), line = layer('line');
  const companion = layer('companion'), charging = layer('charging');
  const el = (
    <div class="wp-page wp-preferences wp-charge-page">
      {tabs.el}
      <section class="wp-charge-card" aria-labelledby="history-reading-label history-period">
        <div class="wp-charge-card__top">
          <span ref={legend} id="history-reading-label" class="wp-charge-reading-label" />
          <span ref={period} id="history-period" />
        </div>
        <div class="wp-charge-reading">
          <div>
            <strong class="wp-charge-number" ref={pct} />
            <div class="wp-charge-meta"><span ref={stamp} /><span ref={detail} /></div>
          </div>
          <div class="wp-charge-change" ref={measured} hidden>
            <strong ref={measuredLevels} /><span ref={measuredTitle} />
          </div>
        </div>
        <p class="wp-charge-hint" ref={hint} />
        <div ref={graph} class="wp-charge-chart">
          <div class="wp-charge-keys">
            <div class="wp-charge-compare" role="group" l:aria-label="battery.compare" ref={compareRow} hidden>
              <span ref={thisBud} /><span ref={otherBud} />
            </div>
            <span class="wp-charge-key" ref={chargingKey} hidden><Icon name="bolt" /><span l:text="battery.chargingPeriods" /></span>
            <button type="button" ref={zoom} hidden class="wp-link wp-charge-zoom"
              onclick={() => {zoomed = !zoomed; picked = undefined; painted = undefined; render();}} />
          </div>
          <div class="wp-charge-chart__scale" aria-hidden="true"><span ref={high} /><span ref={middle} /><span ref={low} /></div>
          <div class="wp-charge-chart__input wp-focusable" ref={viewport} tabindex="0" role="slider"
            l:aria-label="battery.chartLabel" l:aria-description="battery.inspect" aria-valuemin="1">{svg}
            <span class="wp-charge-chart__cursor" ref={cursor} />
            <span class="wp-charge-chart__marker wp-charge-chart__peer" hidden ref={peerMarker} />
            <span class="wp-charge-chart__marker" ref={marker} />
          </div>
          <div class="wp-charge-chart__axis" aria-hidden="true"><span ref={start} /><span ref={end} /></div>
          <div class="wp-charge-chart__navigation">
            <div class="wp-charge-stepper">
              <button type="button" ref={previous} l:aria-label="battery.historyPreviousReading" onclick={() => stepReading(-1)}>
                <Icon name="chevron-left" />
              </button>
              <span ref={position} />
              <button type="button" ref={next} l:aria-label="battery.historyNextReading" onclick={() => stepReading(1)}>
                <Icon name="chevron-right" />
              </button>
            </div>
            <button type="button" class="wp-link wp-charge-latest" ref={latest}
              onclick={() => { picked = undefined; viewport.focus({preventScroll:true}); showReading(); }} l:text="battery.backToLatest" />
          </div>
        </div>
        <section class="wp-charge-estimate" ref={estimateRow} hidden>
          <h2 l:text="battery.forecast" />
          <div class="wp-charge-pair-estimate" ref={pairRow} hidden>
            <strong ref={estimate} /><span ref={estimateTitle} />
          </div>
          <div class="wp-charge-forecast-items">{firstEstimate.el}{secondEstimate.el}</div>
          <p class="wp-charge-observed" ref={chargingNote} l:text="battery.historyChargeEstimateNote" hidden />
        </section>
        <p class="wp-charge-unavailable" ref={unavailableEstimate} hidden />
      </section>
      <div class="wp-charge-stats" ref={stats}>
        <div><span l:text="battery.historyDayRange" /><strong ref={range} /></div>
        <div><span l:text="battery.lastCharge" /><strong ref={lastCharge} /></div>
      </div>
      <p class="wp-charge-gap" hidden ref={gapNote} />
      <div class="wp-charge-options" ref={toggleRow}>
        <section class="wp-charge-alerts" aria-labelledby="history-alerts-title">
          <h2 id="history-alerts-title" l:text="battery.historyAlerts" />
          <p id="history-alert-hint" l:text="battery.alertHint" />
          <div class="wp-charge-preference">
            <label for="history-alert" ref={alertLabel} />
            <select id="history-alert" class="wp-choice" ref={alertSelect} aria-describedby="history-alert-hint"
              onchange={() => { if (watched && watchedPart) post({type:'setChargeAlert', id:watched,
                name:watchedPart, value:Number(alertSelect.value)}); }}>
              <option value="0" l:text="battery.alertOff" /><option value="80">80%</option>
              <option value="90">90%</option><option value="100">100%</option>
            </select>
          </div>
          <div class="wp-charge-preference" ref={bothRow} hidden>
            <label for="history-both" l:text="battery.bothAlert" />
            <select id="history-both" class="wp-choice" ref={bothSelect} l:aria-description="battery.bothHint"
              onchange={() => { if (watched && !bothRow.hidden) post({type:'setChargeAlert', id:watched,
                name:'both', value:Number(bothSelect.value)}); }}>
              <option value="0" l:text="battery.alertOff" /><option value="80">80%</option>
              <option value="90">90%</option><option value="100">100%</option>
            </select>
          </div>
        </section>
        <section class="wp-charge-storage">
          <div class="wp-charge-preference">
            <div><strong id="history-preference" l:text="battery.track" />
              <p id="history-retention" l:text="battery.retention" /></div>{sw.el}
          </div>
        </section>
        <p class="wp-charge-hint" role="status" hidden ref={saveNotice} l:text="battery.saveFailed" />
      </div>
    </div>
  ) as HTMLDivElement;

  const x = (at: number) => (at - points[0].at) / Math.max(1,points[points.length-1].at - points[0].at);
  const y = (n: number) => (gridMax - n) * 100 / (gridMax - gridMin);
  const closest = (at: number) => {
    let l = 0, r = points.length - 1;
    while (l < r) {
      const m = Math.floor((l+r)/2);
      if (points[m].at < at) l = m + 1; else r = m;
    }
    return l > 0 && at - points[l-1].at < points[l].at - at ? l-1 : l;
  };
  const selectedIndex = () => picked === undefined ? points.length-1 : closest(picked);
  function showReadingLabel(i: number) {
    const recent = recentBatteryReading(points[i], current()?.conn === 'connected', Date.now());
    setText(legend, t('battery.historyReadingLabel', {part:partName(watchedPart!),
      reading:t(i !== points.length-1 ? 'battery.selectedReading' : recent ? 'battery.latest' : 'battery.historyLastReported')}));
  }
  function showReading() {
    if (!points.length) return;
    const last = points.length - 1;
    const i = selectedIndex();
    const p = points[i];
    showReadingLabel(i);
    setText(pct, percent(p.pct)); setText(stamp, date.format(p.at));
    const source = t(p.source==='saved' ? 'battery.source.saved' : p.source==='case' ? 'battery.source.caseDirect' :
      p.source==='nearby' ? 'battery.source.nearbyReport' : 'battery.source.device');
    setText(detail, p.charging ? source + ' · ' + t('battery.charging') : source);
    const run = readingRun(points, i);
    setHidden(measured, !run && p.high === p.low);
    if (!measured.hidden) {
      setText(measuredTitle, run ? t('battery.measuredOver',{time:duration(run.observed)}) : t('battery.bucketRange'));
      setText(measuredLevels, run ? t('battery.measuredLevels',{start:percent(points[run.start].pct),end:percent(p.pct)}) :
        t('battery.pct',{pct:p.low+'–'+p.high}));
    }
    cursor.style.left = marker.style.left = (100*x(p.at))+'%'; marker.style.top = y(p.pct)+'%';
    const peer = comparison[i];
    setHidden(peerMarker, !!compareRow.hidden || peer == null);
    if (peer != null) {
      peerMarker.style.left = marker.style.left;
      peerMarker.style.top = y(peer)+'%';
    }
    viewport.setAttribute('aria-valuenow', String(i+1));
    let reading = percent(p.pct);
    if (!compareRow.hidden) {
      const side = watchedPart === 'left';
      const label = (left: boolean, value: number | null) => t('battery.readingPair', {
        side: t(left ? 'battery.left' : 'battery.right'), level: value == null ? t('battery.noMatch') : percent(value),
      });
      const primary = label(side, p.pct), secondary = label(!side, comparison[i]);
      setText(thisBud, primary);
      // The tooltip and slider description retain the full missing-reading
      // explanation. A changing legend must not move the plot under a drag.
      setText(otherBud, peer == null ? t('battery.readingPair', {
        side: t(side ? 'battery.right' : 'battery.left'), level: '—',
      }) : secondary);
      otherBud.title = peer == null ? secondary : '';
      reading = primary + ', ' + secondary;
    }
    viewport.setAttribute('aria-valuetext', [date.format(p.at), reading, detail.textContent,
      measured.hidden ? '' : measuredTitle.textContent+' '+measuredLevels.textContent].filter(Boolean).join(', '));
    setText(position,t('battery.historyPosition',{index:i+1,count:points.length}));
    // Move focus before disabling or visually concealing a navigation control.
    const focus = document.activeElement;
    if ((i === 0 && focus === previous) || (i === last && (focus === next || focus === latest)))
      viewport.focus({preventScroll:true});
    setDisabled(previous, i===0);
    setDisabled(next, i===last);
    setDisabled(latest, i===last);
  }
  function selectReading(index: number) {
    picked = index === points.length-1 ? undefined : points[index].at;
    showReading();
  }
  function stepReading(step: number) {
    if (points.length < 2) return;
    const index = selectedIndex();
    const target = Math.max(0,Math.min(points.length-1,index+step));
    if (target !== index) selectReading(target);
  }
  function inspect(e: PointerEvent) {
    if (points.length < 2) return;
    const rect = viewport.getBoundingClientRect();
    const fraction = Math.max(0,Math.min(1,(e.clientX-rect.left)/rect.width));
    const i = closest(points[0].at + fraction * (points[points.length-1].at-points[0].at));
    selectReading(i);
  }
  viewport.onpointerdown = e => {
    if (e.button !== 0) return;
    viewport.focus({preventScroll:true}); viewport.setPointerCapture(e.pointerId); inspect(e);
  };
  viewport.onpointermove = e => { if (viewport.hasPointerCapture(e.pointerId)) inspect(e); };
  viewport.onkeydown = e => {
    if (!points.length) return;
    const i = selectedIndex();
    const next = e.key==='ArrowLeft' || e.key==='ArrowDown' ? Math.max(0,i-1) :
      e.key==='ArrowRight' || e.key==='ArrowUp' ? Math.min(points.length-1,i+1) :
      e.key==='Home' ? 0 : e.key==='End' ? points.length-1 : -1;
    if (next >= 0) { e.preventDefault(); selectReading(next); }
  };
  function updateEstimate() {
    window.clearTimeout(expireForecast);
    const h = store.batteryHistory;
    if (!active || !store.windowVisible || document.hidden) return;
    if (!h?.enabled || h.id !== watched || h.part !== watchedPart || !watchedPart) {
      setHidden(estimateRow, true);
      setHidden(unavailableEstimate, true);
      return;
    }
    const now = Date.now();
    const connected = current()?.conn === 'connected';
    const buds = h.part === 'left' || h.part === 'right';
    const selected = individualBatteryForecast(h.points, h.part, connected, now);
    const oppositePart = h.part === 'left' ? 'right' : 'left';
    const opposite = buds ? individualBatteryForecast(h.otherBudPoints ?? [], oppositePart, connected, now) : null;
    const pair = batteryForecast(h, connected, now);
    const pairAvailable = pair && pair.title !== 'battery.toEighty' && pair.title !== 'battery.nowToLow';
    // When a particular bud determines the pair estimate, its own interval
    // already communicates the pair's time. Keep the independent pair range
    // when overlapping intervals prevent naming a side.
    const showPairRange = pairAvailable && (pair.title === 'battery.pairToEighty' || pair.title === 'battery.pairToLow');
    const anyForecast = selected || opposite;
    setHidden(estimateRow, !anyForecast);
    setHidden(pairRow, !pairAvailable);
    setHidden(estimate, !showPairRange);
    setText(estimate, showPairRange ? estimateDuration(pair) : '');
    setHidden(chargingNote, !selected?.charging && !opposite?.charging);
    const last = h.points.at(-1);
    const recent = last && recentBatteryReading(last, connected, now);
    setHidden(unavailableEstimate, !!anyForecast || !last || (recent && points.length < 2) || h.part === 'case' && !last.charging);
    if (!unavailableEstimate.hidden) setText(unavailableEstimate, t(recent ? 'battery.historyEstimateBuilding' : 'battery.historyEstimateStale'));
    if (pairAvailable) {
      setText(estimateTitle, t(pair.title));
    }
    const writeItem = (item: ReturnType<typeof estimateItem>, part: BatteryPart,
      forecast: ReturnType<typeof individualBatteryForecast>, series: BatteryPoint[]) => {
      const lastReading = series.at(-1);
      const fresh = lastReading && recentBatteryReading(lastReading, connected, now);
      setText(item.label, partName(part));
      setText(item.value, forecast ? estimateDuration(forecast) : '—');
      setText(item.context, forecast ? t(forecast.charging ? 'battery.historyEstimateToEighty' : 'battery.historyEstimateToLow',
        {time:duration(forecast.observed)}) : t(fresh ? 'battery.historyNoEstimate' : 'battery.historyNoRecentReport'));
    };
    if (anyForecast) {
      const rightFirst = buds && h.part === 'right';
      const otherPoints = h.otherBudPoints ?? [];
      writeItem(firstEstimate, rightFirst ? oppositePart : h.part, rightFirst ? opposite : selected,
        rightFirst ? otherPoints : h.points);
      setHidden(secondEstimate.el, !buds);
      if (buds) writeItem(secondEstimate, rightFirst ? h.part : oppositePart, rightFirst ? selected : opposite,
        rightFirst ? h.points : otherPoints);
    }
    // Age reports and forecasts independently of the chart geometry.
    if (recent || anyForecast) {
      const delay = Math.min(60_000, (selected?.expiresAt ?? Infinity)-now, (opposite?.expiresAt ?? Infinity)-now);
      expireForecast = window.setTimeout(updateEstimate, delay);
    }
    if (points.length) showReadingLabel(selectedIndex());
  }
  let pageVisible = false;
  function render() {
    if (!active) return;
    const resumed = !pageVisible;
    pageVisible = store.windowVisible && !document.hidden;
    if (!pageVisible) {
      window.clearTimeout(expireForecast);
      return;
    }
    const d = current();
    const single = d?.art === 'max';
    const part = store.batteryPart = single ? 'max' : store.batteryPart === 'max' ? 'left' : store.batteryPart;
    if (watched !== d?.id || watchedPart !== part) {
      for (const option of PARTS) tabs.showItem(option, option === 'max' ? single : !single);
      setHidden(tabs.el, !!single); tabs.set(part); painted = undefined;
      watched = d?.id; watchedPart = part; picked = undefined; zoomed = false; store.batteryHistory = null;
      post({type:'watchBatteryHistory', id:watched, name:part});
    }
    const h = store.batteryHistory;
    const changed = painted !== h || paintedLocale !== labelsVersion;
    const connChanged = paintedConn !== d?.conn;
    paintedConn = d?.conn;
    if (!changed) {
      if (resumed || connChanged) updateEstimate();
      return;
    }
    painted = h; paintedLocale = labelsVersion;
    refreshFormats();
    const history = h?.id === watched && h?.part === part ? h.points : [];
    const run = readingRun(history, history.length-1);
    const canZoom = run && run.start > 0 && history.length-run.start >= 3;
    if (!canZoom) zoomed = false;
    setHidden(zoom, !canZoom);
    setText(period,t(zoomed ? 'battery.historyLatestRun' : 'battery.period'));
    setText(zoom, t(zoomed ? 'battery.allReadings' : 'battery.focusRun'));
    zoom.setAttribute('aria-pressed', String(zoomed));
    points = zoomed && run ? history.slice(run.start) : history;
    setHidden(toggleRow, !h); setChecked(sw.input, h?.enabled === true); setDisabled(sw.input, !h);
    setHidden(saveNotice, !h?.saveFailed);
    setText(alertLabel, partName(part));
    alertSelect.value = String(h?.target ?? 0);
    setHidden(graph, points.length < 2); setHidden(stats, !points.length);
    const earbud = part === 'left' || part === 'right';
    setHidden(bothRow, !earbud || h?.bothTarget === undefined);
    bothSelect.value = String(h?.bothTarget ?? 0);
    const other = h?.otherBudPoints;
    comparison = earbud && other ? compareBudReadings(points, other) : [];
    setHidden(compareRow, !earbud || !other?.length);
    const gap = h?.enabled && other && (part === 'left' || part === 'right')
      ? repeatedGap(part === 'left' ? history : other, part === 'left' ? other : history) : null;
    setHidden(gapNote, !gap);
    if (gap) setText(gapNote, t(gap === 'left' ? 'battery.gapLeft' : 'battery.gapRight'));
    setHidden(hint, points.length > 1);
    if (!points.length) {
      setHidden(measured,true); setText(legend,partName(part)); setText(pct,'—');
      setText(stamp,h ? t(h.enabled ? 'battery.historyEmpty' : 'battery.historyPaused') : t('battery.historyLoading'));
      setText(detail,''); setText(hint, h?.enabled ? t(part==='case' ? 'battery.caseEmptyHint' : 'battery.emptyHint') : '');
      updateEstimate();
      return;
    }
    setText(hint,t('battery.building'));
    const bottom=Math.min(...history.map(p=>p.low)), top=Math.max(...history.map(p=>p.high));
    ({gridMin, gridMax} = chargeScale(points, comparison, zoomed));
    setText(range,bottom===top ? percent(top) : t('battery.pct',{pct:bottom+'–'+top}));
    const charged=history.reduce((last,p)=>Math.max(last,p.chargedAt??0),0);
    setText(lastCharge,charged ? date.format(charged) : t('battery.noCharge'));
    setText(high,percent(gridMax)); setText(middle,percent((gridMin+gridMax)/2)); setText(low,percent(gridMin));
    const firstAt = points[0].at, lastAt = points[points.length-1].at;
    const axisFormat = new Date(firstAt).toDateString() === new Date(lastAt).toDateString() ? time : date;
    setText(start,axisFormat.format(firstAt)); setText(end,axisFormat.format(lastAt));
    const trace:string[] = [], spread:string[] = [], peer:string[] = [], charges:string[] = [];
    for (let i=0; i<points.length; i++) {
      const p=points[i], px=(400*x(p.at)).toFixed(2), py=y(p.pct).toFixed(2);
      const begins = i===0 || p.at-points[i-1].at>GAP;
      trace.push((begins?'M':'L')+px+' '+py+(begins?'l0.01 0':''));
      if (p.charging || p.chargedAt != null) {
        const joined = !begins && points[i-1].charging && p.charging;
        charges.push(joined ? 'H'+px : 'M'+px+' 104l0.01 0');
      }
      const level = comparison[i];
      if (!compareRow.hidden && level != null) {
        const startRun = begins || comparison[i-1] == null;
        peer.push((startRun?'M':'L')+px+' '+y(level).toFixed(2)+(startRun?'l0.01 0':''));
      }
      if (p.high>p.low) spread.push('M'+px+' '+y(p.high).toFixed(2)+'V'+y(p.low).toFixed(2));
    }
    companion.setAttribute('d',peer.join(' '));
    charging.setAttribute('d',charges.join(' '));
    setHidden(chargingKey, !charges.length);
    line.setAttribute('d',trace.join(' ')); ranges.setAttribute('d',spread.join(' '));
    viewport.setAttribute('aria-valuemax',String(points.length));
    showReading();
    updateEstimate();
  }
  return {el, sections:{batteryHistory:render, hero:render},
    enter:()=>{active=true; document.addEventListener('visibilitychange', render); render();}, leave:()=>{
      document.removeEventListener('visibilitychange', render);
      active=false; watched=undefined; watchedPart=undefined; painted=undefined;
      window.clearTimeout(expireForecast);
      picked=undefined; points=[]; comparison=[]; store.batteryHistory=null;
      post({type:'watchBatteryHistory'});
    }};
};
