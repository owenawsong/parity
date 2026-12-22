import assert from 'node:assert/strict';
import { build } from 'esbuild';
import { fileURLToPath } from 'node:url';

const source = fileURLToPath(new URL('../src/components/batteryRunTime.ts', import.meta.url));
const result = await build({entryPoints:[source], bundle:true, format:'esm', write:false});
const {timeToLowBattery: forecast, pairTimeToLow, repeatedGap, compareBudReadings, firstToReserve,
  timeToEighty, readingRun, batteryForecast} = await import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].contents).toString('base64'));
const now = Date.UTC(2026,10,22,3,30);
const points = Array.from({length:13}, (_,i) => ({
  at:now-(12-i)*300000, pct:88-i, low:88-i, high:88-i, source:'device', charging:false, chargedAt:null,
}));
const normal = forecast(points,'left',now);
assert.ok(normal && normal.low <= 330 && normal.high >= 330 && normal.observed === 60);
assert.equal(forecast(points,'case',now),null);
assert.equal(forecast(points,'right',now+15*60000),null);
assert.equal(forecast(points.slice(-5),'max',now),null);
assert.equal(forecast(points.map(p=>({...p,pct:80})),'left',now),null);
assert.equal(forecast(points.map((p,i)=>i===9?{...p,charging:true}:p),'left',now),null);
assert.equal(forecast(points.map((p,i)=>i===11?{...p,chargedAt:p.at-60000}:p),'left',now),null);
assert.equal(forecast(points.filter((_,i)=>i<8 || i>11),'left',now),null);
assert.equal(forecast(points.map((p,i)=>({...p,pct:i<9 ? 92 : 92-4*(i-8)})),'left',now),null);
assert.equal(forecast(points.map(p=>({...p,pct:p.pct-66})),'left',now),null);
assert.equal(forecast(points.map(p=>({...p,pct:p.pct-65})),'left',now+9*60000),null);
const nearReserve = points.map(p=>({...p,pct:p.pct-65}));
const reserveExpiry = forecast(nearReserve,'left',now).expiresAt;
assert.ok(reserveExpiry > now+4*60000 && reserveExpiry < now+5*60000);
assert.equal(forecast(nearReserve,'left',reserveExpiry-1).low,0);
assert.equal(forecast(nearReserve,'left',reserveExpiry),null);
assert.equal(forecast([...points,points.at(-1)],'left',now),null);
const shorter = forecast(points.map(p=>({...p,pct:p.pct-40})),'right',now);
assert.ok(shorter && shorter.high < normal.low);
assert.deepEqual(pairTimeToLow(normal,shorter),shorter);
assert.deepEqual(pairTimeToLow(shorter,normal),shorter);
assert.equal(pairTimeToLow(normal,forecast(points,'right',now+11*60000)),null);
assert.equal(pairTimeToLow(normal,forecast(points.map(p=>({...p,source:'nearby'})),'right',now)),null);
assert.equal(forecast(points.map(p=>({...p,source:'case'})),'right',now),null);
assert.ok(forecast(points,'left',now+9*60000).low <= normal.low);
console.log('PASS individual and paired discharge forecasts, freshness, source and uncertainty checks');
const recharge = points.map((p,i)=>({...p, charging:i===6}));
const lagging = points.map(p=>({...p,pct:p.pct-20}));
assert.equal(repeatedGap(lagging, recharge),'left');
assert.equal(repeatedGap(recharge, lagging),'right');
assert.equal(repeatedGap(points, lagging),null);
assert.equal(repeatedGap(recharge, lagging.filter((_,i)=>i%2===0)),null);
assert.equal(repeatedGap(recharge, lagging.map(p=>({...p,at:p.at+90_000}))),null);
assert.equal(repeatedGap([], recharge),null);
console.log('PASS repeated per-bud gap, intervening charge, missing readings and asynchronous reports');
assert.equal(firstToReserve(normal,shorter),'right');
assert.equal(firstToReserve(shorter,normal),'left');
assert.equal(firstToReserve(normal,normal),null);
assert.equal(firstToReserve(shorter,null),null);
assert.equal(firstToReserve(shorter,{...normal,low:shorter.high}),null);
assert.deepEqual(compareBudReadings(points, []),points.map(()=>null));
assert.deepEqual(compareBudReadings(points, lagging.map(p=>({...p,at:p.at+5000}))),lagging.map(p=>p.pct));
const intermittent = lagging.map(p=>({...p}));
intermittent[0].source='saved';
intermittent[2].at-=61000;
intermittent[4].pct=0;
intermittent.splice(6,2);
assert.deepEqual(compareBudReadings(points,intermittent).slice(0,9),[null,67,null,65,0,63,null,null,60]);
console.log('PASS simultaneous earbud comparisons, gaps, zero percent and conservative reserve ordering');

const charging = points.slice(-7).map((p,i) => ({
  ...p, charging:true, chargedAt:p.at, pct:40+i*5, low:40+i*5, high:40+i*5,
}));
const update = (index, patch) => charging.map((p,i)=>i===index ? {...p,...patch} : p);
const offset = delta => charging.map(p=>({...p,pct:p.pct+delta,low:p.low+delta,high:p.high+delta}));
assert.deepEqual(timeToEighty(charging,now),{low:5,high:15,observed:30,expiresAt:now+360_001});
assert.deepEqual(timeToEighty(charging.map(p=>({...p,source:'case'})),now),timeToEighty(charging,now));
assert.deepEqual(timeToEighty(offset(9),now),{low:0,high:5,observed:30,expiresAt:now+50_000});
assert.equal(timeToEighty(offset(9),now+60_000),null);
assert.equal(timeToEighty(offset(10),now),null);
assert.equal(timeToEighty(offset(-40),now),null);
assert.equal(timeToEighty(charging,now-1),null);
assert.equal(timeToEighty(charging,now+360_001),null);
assert.equal(timeToEighty(charging.slice(-3),now),null);
assert.equal(timeToEighty(charging.filter((_,i)=>i!==4),now),null);
assert.equal(timeToEighty(update(5,{charging:false}),now),null);
assert.equal(timeToEighty(update(5,{charging:null}),now),null);
assert.equal(timeToEighty(update(5,{source:'case'}),now),null);
for (const source of ['saved','nearby']) assert.equal(timeToEighty(charging.map(p=>({...p,source})),now),null);
assert.equal(timeToEighty(update(6,{pct:65,low:65,high:65}),now),null);
assert.equal(timeToEighty(update(5,{high:66}),now),null);
assert.equal(timeToEighty(charging.map((p,i)=>i<5?{...p,pct:40,high:40,low:40}:p),now),null);
console.log('PASS charging to 80%, rate stability, holds, source switches, precision, horizon and freshness');

const prediction = (points, otherBudPoints, {part='left',connected=true,at=now}={}) =>
  batteryForecast({part,points,otherBudPoints},connected,at);
const slower = offset(-20);
const pair = prediction(charging,slower);
assert.deepEqual(pair,{...timeToEighty(slower,now),title:'battery.rightLast',charging:true});
assert.deepEqual(prediction(slower,charging,{part:'right'}),pair);
assert.equal(prediction(slower,charging).title,'battery.leftLast');
assert.equal(prediction(charging,offset(-8)).title,'battery.pairToEighty'); // touching ranges
assert.equal(prediction(charging,offset(-4)).title,'battery.pairToEighty'); // overlapping ranges
assert.equal(prediction(charging,slower.slice(-6)).observed,25);
const almost = offset(9);
assert.equal(prediction(charging,almost).expiresAt,now+50_000);
assert.equal(prediction(charging,almost,{at:now+50_000}).title,'battery.toEighty');
assert.equal(prediction(almost,charging,{at:now+50_000}),null);
const fromCase = series => series.map(p=>({...p,source:'case'}));
const docked = fromCase(charging), otherDocked = fromCase(slower);
assert.deepEqual(compareBudReadings(docked,otherDocked),slower.map(p=>p.pct));
assert.deepEqual(compareBudReadings(docked,slower),slower.map(()=>null));
assert.deepEqual(prediction(docked,otherDocked,{connected:false}),pair);
assert.equal(prediction(charging,slower,{connected:false}),null);
assert.equal(prediction(docked,slower,{connected:false}).title,'battery.toEighty');
assert.equal(prediction(charging,slower,{part:'case'}).title,'battery.toEighty');
assert.equal(prediction(charging,slower,{part:'max'}).title,'battery.toEighty');
for (const peer of [null, [], points, otherDocked, update(6,{charging:false}),
  slower.map(p=>({...p,at:p.at-61_000})), slower.map(p=>({...p,at:p.at+1}))])
  assert.equal(prediction(charging,peer).title,'battery.toEighty');
const older = slower.map(p=>({...p,at:p.at-45_000}));
assert.equal(prediction(charging,older).expiresAt,now+315_001);
assert.equal(prediction(charging,older,{at:now+315_001}).title,'battery.toEighty');
assert.equal(prediction(charging,older,{at:now+360_001}),null);
assert.equal(prediction(points,lagging).title,'battery.pairToLow');
assert.equal(prediction(points,points.map(p=>({...p,pct:p.pct-40}))).title,'battery.rightFirst');
assert.equal(prediction(points,points).title,'battery.pairToLow');
assert.equal(prediction(points,lagging,{connected:false}),null);
assert.equal(prediction(points,lagging.map(p=>({...p,at:p.at-61_000}))).title,'battery.nowToLow');
console.log('PASS paired charge and discharge estimates, overlap, docked comparisons and precise expiry');

assert.equal(readingRun([], -1),null);
assert.equal(readingRun(charging,0),null);
assert.deepEqual(readingRun(charging,3),{start:0,observed:15,change:15});
assert.deepEqual(readingRun(points,7),{start:0,observed:35,change:-7});
assert.deepEqual(readingRun(recharge,9),{start:7,observed:10,change:-2});
assert.deepEqual(readingRun(update(3,{source:'case'}),6),{start:4,observed:10,change:10});
assert.deepEqual(readingRun(points.map((p,i)=>i===8?{...p,chargedAt:p.at}:p),10),{start:8,observed:10,change:-2});
assert.equal(readingRun(points.filter((_,i)=>i<10 || i===12),10),null);
assert.equal(readingRun(update(3,{source:'saved'}),3),null);
console.log('PASS selected reading measurements stop at interruptions, embedded charges and source changes');
