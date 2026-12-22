import type { LabelKey } from '../i18n';
import type { BatteryHistory, BatteryPart, BatteryPoint } from '../protocol';

const MINUTE = 60_000;
const CHARGE_FRESH_MS = 6 * MINUTE;
const DISCHARGE_FRESH_MS = 10 * MINUTE;
type Estimate = { low: number; high: number; observed: number; expiresAt: number };

// The displayed change is between two actual reports. Stop at a change of source
// or charge state, even when the beginning of a five-minute bucket hid a charge.
export function readingRun(points: BatteryPoint[], end: number) {
  const last = points[end];
  if (!last || last.charging == null || (last.source !== 'device' && last.source !== 'case')) return null;
  let start = end;
  while (start > 0) {
    const p = points[start-1], next = points[start];
    if (p.source !== last.source || p.charging !== last.charging || next.at <= p.at ||
        next.at - p.at > 10*MINUTE || (!last.charging && next.chargedAt != null)) break;
    start--;
  }
  const observed = Math.round((last.at - points[start].at) / MINUTE);
  return observed > 0 ? { start, observed, change:last.pct - points[start].pct } : null;
}

// Ignore short intervals where rounding a battery percentage dominates the slope.
function rateBounds(points: BatteryPoint[], start: number, minMinutes: number) {
  const rates: number[] = [];
  for (let i=start; i<points.length-1; i++)
    for (let j=i+1; j<points.length; j++) {
      const elapsed = (points[j].at - points[i].at) / MINUTE;
      if (elapsed >= minMinutes) rates.push(Math.abs(points[i].pct - points[j].pct)/elapsed);
    }
  rates.sort((a,b)=>a-b);
  const slow=rates[Math.floor((rates.length-1)*.2)], fast=rates[Math.ceil((rates.length-1)*.8)];
  return slow > 0 && fast/slow <= 1.65 ? {slow, fast} : null;
}

// Stop when the earliest plausible crossing has passed, even if the rounded
// upper bound still says several minutes remain.
function estimate(last: BatteryPoint, now: number, observed: number, earliest: number, latest: number,
  step: number, freshness: number): Estimate | null {
  const expiresAt = last.at + Math.min(freshness + 1, Math.ceil(earliest * MINUTE));
  if (now >= expiresAt) return null;
  const age = (now-last.at)/MINUTE;
  return {
    low: step * Math.floor((earliest-age)/step),
    high: step * Math.ceil((latest-age)/step),
    observed: Math.round(observed), expiresAt,
  };
}

// Only project to 80%. A later slowdown or charging hold makes a linear
// estimate to full misleading, even when the user has a higher alert set.
export function timeToEighty(points: BatteryPoint[], now: number) {
  const last = points.at(-1);
  if (!last?.charging || last.pct >= 80 || last.at > now || now - last.at > CHARGE_FRESH_MS) return null;
  const run = readingRun(points, points.length-1);
  if (!run) return null;
  let start = run.start;
  while (last.at - points[start].at > 35*MINUTE) start++;
  const first = points[start], elapsed = (last.at - first.at)/MINUTE;
  if (points.length-start < 4 || elapsed < 14 || last.pct-first.pct < 8 || last.pct <= points.at(-2)!.pct) return null;
  for (let i=start; i<points.length; i++) {
    const p = points[i];
    if (p.high > p.pct || (i > start && (p.pct < points[i-1].pct || p.at - points[i-1].at > 8*MINUTE))) return null;
  }
  const rates = rateBounds(points, start, 9);
  if (!rates) return null;
  const remaining = 80 - last.pct;
  const earliest = remaining / (rates.fast * 1.2);
  const latest = remaining / (rates.slow * .8);
  if (latest > Math.min(60, 2*elapsed)) return null;
  return estimate(last, now, elapsed, earliest, latest, 5, CHARGE_FRESH_MS);
}

// Approximate the time until this earbud reaches 10% using only its recent, uninterrupted
// discharge. Five-minute source buckets can hide small changes, so compare longer intervals.
export function timeToLowBattery(points: BatteryPoint[], part: BatteryPart, now: number) {
  const last = points.at(-1);
  if (part === 'case' || !last || last.pct <= 10 || last.at > now || now - last.at > DISCHARGE_FRESH_MS) return null;
  let start = points.length;
  for (let i = points.length-1; i >= 0; --i) {
    const p = points[i], next = points[i+1];
    if (p.source !== 'device' || p.charging !== false || p.chargedAt !== null ||
        last.at - p.at > 90*MINUTE || (next && (next.at <= p.at || next.at-p.at > 12*MINUTE || next.pct > p.pct))) break;
    start = i;
  }
  if (points.length - start < 7) return null;
  const first = points[start];
  const observed = Math.round((last.at - first.at) / MINUTE);
  if (observed < 35 || first.pct-last.pct < 8) return null;
  // An unstable recent discharge doesn't support a useful extrapolation.
  const rates = rateBounds(points, start, 15);
  if (!rates) return null;
  const {slow,fast} = rates;
  const remaining = last.pct - 10;
  const range = estimate(last, now, observed, remaining/(fast*1.15), remaining/(slow*.85), 15, DISCHARGE_FRESH_MS);
  return range && range.high <= 12*60 ? range : null;
}

// Listening with both buds lasts only until the first one reaches the reserve.
export function pairTimeToLow(first: Estimate | null, second: Estimate | null) {
  if (!first || !second) return null;
  return {
    low: Math.min(first.low, second.low),
    high: Math.min(first.high, second.high),
    observed: Math.min(first.observed, second.observed),
    expiresAt: Math.min(first.expiresAt, second.expiresAt),
  };
}

// Count a repeat only after a measured charge, and only when both buds report
// a sustained difference while discharging. A missing bud is never a zero.
export function repeatedGap(left: BatteryPoint[], right: BatteryPoint[]) {
  const bucket = (p: BatteryPoint) => Math.floor(p.at / (5 * MINUTE));
  const sides = [left, right].map(points => new Map(points.map(p => [bucket(p), p])));
  const periods = [0, 0];
  const counted = [false, false];
  let previousBucket = -2;
  let previousSide = -1;
  let run = 0;
  const buckets = new Set([...sides[0].keys(), ...sides[1].keys()]);
  for (const key of [...buckets].sort((a,b) => a-b)) {
    const a = sides[0].get(key), b = sides[1].get(key);
    if ([a,b].some(p => p?.source === 'device' && (p.charging || p.chargedAt != null))) {
      counted.fill(false);
      run = 0;
      continue;
    }
    if (!a || !b || a.source !== 'device' || b.source !== 'device' ||
        a.charging !== false || b.charging !== false || Math.abs(a.at - b.at) > MINUTE ||
        Math.abs(a.pct - b.pct) < 15) {
      run = 0;
      continue;
    }
    const side = a.pct < b.pct ? 0 : 1;
    run = key === previousBucket + 1 && previousSide === side ? run + 1 : 1;
    previousBucket = key;
    previousSide = side;
    if (run >= 3 && !counted[side]) {
      counted[side] = true;
      periods[side]++;
    }
  }
  // A pattern alternating between sides isn't informative.
  if (periods[0] >= 2 && !periods[1]) return 'left';
  if (periods[1] >= 2 && !periods[0]) return 'right';
  return null;
}

function simultaneous(p: BatteryPoint, q: BatteryPoint) {
  return (p.source === 'device' || p.source === 'case') && p.source === q.source && Math.abs(q.at-p.at) <= MINUTE;
}

// Compare readings taken together. Crossing a bucket boundary by a second is
// fine, but never fill in an absent earbud, a cached percentage or a long gap.
export function compareBudReadings(points: BatteryPoint[], other: BatteryPoint[]): (number | null)[] {
  let j = 0;
  return points.map(p => {
    while (j+1 < other.length && Math.abs(other[j+1].at-p.at) <= Math.abs(other[j].at-p.at)) j++;
    const q = other[j];
    return q && simultaneous(p, q) ? q.pct : null;
  });
}

export function firstToReserve(left: Estimate | null, right: Estimate | null) {
  // Rounded or overlapping forecast intervals don't justify picking a side.
  if (!left || !right) return null;
  if (left.high < right.low) return 'left';
  if (right.high < left.low) return 'right';
  return null;
}

// A forecast belongs to a particular part. The other earbud can have enough
// recent samples for its own forecast even when the selected earbud doesn't.
export function individualBatteryForecast(points: BatteryPoint[], part: BatteryPart, connected: boolean, now: number):
  (Estimate & { charging: boolean }) | null {
  const last = points.at(-1);
  if (!last || (!connected && last.source !== 'case')) return null;
  const charge = timeToEighty(points, now);
  if (charge) return {...charge, charging:true};
  const discharge = timeToLowBattery(points, part, now);
  return discharge ? {...discharge, charging:false} : null;
}

export function recentBatteryReading(point: BatteryPoint, connected: boolean, now: number) {
  return (point.source === 'case' || (connected && point.source === 'device')) && point.at <= now &&
    now - point.at <= (point.charging ? CHARGE_FRESH_MS : DISCHARGE_FRESH_MS);
}

export function batteryForecast({part, points, otherBudPoints}: BatteryHistory, connected: boolean, now: number):
  (Estimate & { title: LabelKey; charging: boolean }) | null {
  const last = points.at(-1), selected = individualBatteryForecast(points, part, connected, now);
  if (!last || !selected) return null;
  const other = part === 'left' || part === 'right' ? otherBudPoints : null;
  const peer = other?.at(-1);
  const matched = other && peer && simultaneous(last, peer) ? other : null;
  const opposite = matched && individualBatteryForecast(matched, part === 'left' ? 'right' : 'left', connected, now);
  if (selected.charging) {
    const charge = selected;
    if (!opposite?.charging) return {...charge, title:'battery.toEighty'};
    // Both are ready only after the later crossing. Name a side only when
    // even its earliest time comes after the other's latest time.
    const later = charge.low > opposite.high ? part :
      opposite.low > charge.high ? (part === 'left' ? 'right' : 'left') : null;
    return {
      low: Math.max(charge.low, opposite.low),
      high: Math.max(charge.high, opposite.high),
      observed: Math.min(charge.observed, opposite.observed),
      expiresAt: Math.min(charge.expiresAt, opposite.expiresAt),
      title: later === 'left' ? 'battery.leftLast' : later === 'right' ? 'battery.rightLast' : 'battery.pairToEighty',
      charging: true,
    };
  }
  const discharge = opposite && !opposite.charging ? opposite : null;
  const pair = pairTimeToLow(selected, discharge);
  const first = part === 'left' ? firstToReserve(selected, discharge) : firstToReserve(discharge, selected);
  return {...(pair ?? selected), charging:false,
    title: first === 'left' ? 'battery.leftFirst' : first === 'right' ? 'battery.rightFirst' :
      pair ? 'battery.pairToLow' : 'battery.nowToLow'};
}
