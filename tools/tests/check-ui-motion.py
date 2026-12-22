"""Compare packaged UI responsiveness with a muted simulated device in headless Edge.

Example:
  python tools/tests/check-ui-motion.py .build/v032/before/web .build/v032/shell1 --output .build/motion
The report records browser-relative timings for actual application handlers
triggered by DOM click events. rAF samples are paint opportunities, not display
presentations or hardware input latency. Only workflow correctness is checked;
timing samples are descriptive because host load and headless rendering vary.
The comparison report groups repeated runs by build and motion preference.
Use --runs 2 for repeated, counterbalanced build order.
"""

import argparse
import importlib.util
import json
from pathlib import Path
from statistics import median
import sys

from playwright.sync_api import Error, expect, sync_playwright

SPEC = importlib.util.spec_from_file_location(
    "packaged_ui", Path(__file__).with_name("check-packaged-ui.py")
)
packaged = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(packaged)

HOST = packaged.MAIN_HOST.replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    "const send = data => receive?.({data: structuredClone(data)}); window.motionFixture = send;",
)
ROUTES = ["audioMotion", "pulse", "controls", "micSetup", "windows", "home"]
MARKERS = {
    "home": ".wp-home", "audioMotion": ".wp-audio-motion", "pulse": ".wp-pulse",
    "controls": ".wp-controls-workspace", "micSetup": ".wp-mic-setup",
    "windows": ".wp-app-settings",
}

# Measurements stay in the renderer. Mutations and long tasks are passive;
# frame sampling is enabled only for the interactive workloads. The per-frame
# visibility check also reads computed opacity, which has a small cost.
INSTALL = r"""markers => {
  const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
  const frame = () => new Promise(resolve => requestAnimationFrame(resolve));
  const ready = id => document.querySelector('.wp-body ' + markers[id]) &&
    document.querySelector('[data-destination="' + id + '"][aria-current=page]');
  const body = () => document.querySelector('.wp-body');
  const root = () => body()?.querySelector('.wp-page');
  const round = n => Math.round(n * 100) / 100;
  const describe = el => el?.tagName?.toLowerCase() +
    (el?.id ? '#'+el.id : '') + (el?.classList?.length ? '.'+Array.from(el.classList).slice(0,2).join('.') : '');
  const current = () => document.querySelector('[data-destination][aria-current=page]')?.dataset.destination ?? null;
  let phase = null;
  const noteMutations = records => {
    if (!phase) return;
    for (const record of records) {
      const node = record.target.nodeType === Node.ELEMENT_NODE ? record.target : record.target.parentElement;
      const area = node?.closest('.wp-now-playing') ? 'media'
        : node?.closest('.wp-destinations') ? 'navigation'
        : node?.closest('.wp-body') ? 'content' : 'other';
      phase.mutations[area] = (phase.mutations[area] || 0) + 1;
      const key = record.type === 'attributes' ? record.attributeName : record.type;
      phase.changes[key] = (phase.changes[key] || 0) + 1;
      const target = describe(node) + ':' + key;
      phase.targetChanges[target] = (phase.targetChanges[target] || 0) + 1;
      if (record.type === 'childList') {
        phase.nodesAdded += record.addedNodes.length;
        phase.nodesRemoved += record.removedNodes.length;
      }
    }
  };
  const observer = new MutationObserver(noteMutations);
  observer.observe(document.documentElement, {subtree:true, childList:true, attributes:true, characterData:true});
  const supportsLongTasks = PerformanceObserver.supportedEntryTypes.includes('longtask');
  const longTasks = supportsLongTasks ? new PerformanceObserver(list => {
    if (phase) phase.longTasks.push(...list.getEntries().map(e => round(e.duration)));
  }) : null;
  longTasks?.observe({entryTypes:['longtask']});
  let raf = 0, lastFrame = null;
  const monitor = now => {
    if (!phase) return;
    if (lastFrame !== null) phase.frames.push(round(now-lastFrame));
    lastFrame = now;
    const el = root();
    const opacity = el ? Number(getComputedStyle(el).opacity) : 0;
    if (!el?.checkVisibility({checkOpacity:true, checkVisibilityCSS:true}) || opacity < .02) {
      phase.blankFrames.push({time:round(performance.now()-phase.started), page:current(), opacity});
    }
    if (el) phase.minimumOpacity = Math.min(phase.minimumOpacity, opacity);
    const active = document.getAnimations().filter(animation => animation.playState === 'running');
    phase.peakAnimations = Math.max(phase.peakAnimations, active.length);
    const longer = active.filter(a => Number(a.effect?.getComputedTiming().duration) > 50);
    phase.peakLongAnimations = Math.max(phase.peakLongAnimations, longer.length);
    for (const animation of longer) {
      const name = describe(animation.effect?.target) + ':' +
        (animation.animationName || animation.transitionProperty || 'web-animation');
      phase.longAnimationTargets[name] = (phase.longAnimationTargets[name] || 0) + 1;
    }
    raf = requestAnimationFrame(monitor);
  };
  const openPhase = sampleFrames => {
    observer.takeRecords();
    longTasks?.takeRecords();
    lastFrame = null;
    phase = {started:performance.now(), mutations:{}, changes:{}, targetChanges:{}, nodesAdded:0, nodesRemoved:0,
      frames:[], blankFrames:[], minimumOpacity:1, peakAnimations:0, peakLongAnimations:0,
      longAnimationTargets:{}, longTasks:[],
      longTasksSupported:supportsLongTasks};
    if (sampleFrames) raf = requestAnimationFrame(monitor);
  };
  const closePhase = () => {
    cancelAnimationFrame(raf);
    noteMutations(observer.takeRecords());
    if (longTasks) phase.longTasks.push(...longTasks.takeRecords().map(e => round(e.duration)));
    const result = {...phase, elapsedMs:round(performance.now()-phase.started)};
    result.targetChanges = Object.fromEntries(Object.entries(result.targetChanges)
      .sort((a,b)=>b[1]-a[1]).slice(0,20));
    delete result.started;
    phase = null;
    return result;
  };

  async function waitRoute(id, start=performance.now()) {
    // Two frames after the destination DOM is present are a paint opportunity,
    // not a guarantee that the OS compositor has physically displayed it.
    while (!ready(id)) {
      if (performance.now()-start > 2500) throw Error('Destination did not render: '+id);
      await frame();
    }
    const domMs = performance.now()-start;
    await frame();
    await frame();
    return {domMs:round(domMs), frameMs:round(performance.now()-start)};
  }

  const click = id => {
    const button = document.querySelector('[data-destination="' + id + '"]');
    if (!button?.checkVisibility()) throw Error('Missing destination: '+id);
    button.click();
  };
  async function navigate(ids, hold) {
    const visits = [];
    for (const id of ids) {
      const started = performance.now();
      click(id);
      visits.push({page:id, ...await waitRoute(id, started)});
      if (hold) await pause(hold);
    }
    return visits;
  }

  async function rapid(ids, cadence) {
    const observed = [];
    const begun = performance.now();
    for (const id of ids) {
      click(id);
      await pause(cadence);
      observed.push({page:current(),ms:round(performance.now()-begun)});
    }
    // Also test reversing before the pending animation frame can commit.
    const reversal = performance.now();
    click('audioMotion');
    click('home');
    const final = await waitRoute('home', reversal);
    await pause(280);
    return {requested:ids, observed, final:current(), finalTiming:final};
  }

  async function disclosure(selector) {
    const details = document.querySelector(selector);
    const summary = details?.querySelector(':scope > summary');
    if (!summary?.checkVisibility()) throw Error('Missing disclosure: '+selector);
    summary.scrollIntoView({block:'center', behavior:'instant'});
    if (details.open) summary.click();
    await pause(280);
    const initial = details.getBoundingClientRect().height;
    const points = [], actions = [];
    let sampling = true;
    const begun = performance.now();
    const sample = () => {
      if (!sampling) return;
      points.push({ms:round(performance.now()-begun), open:details.open,
        height:round(details.getBoundingClientRect().height)});
      requestAnimationFrame(sample);
    };
    const toggle = () => {
      const before = details.open;
      summary.click();
      actions.push({ms:round(performance.now()-begun),before,after:details.open});
    };
    requestAnimationFrame(sample);
    toggle();
    await pause(65);
    toggle();
    await pause(65);
    toggle();
    await pause(310);
    const openHeight = details.getBoundingClientRect().height;
    toggle();
    await pause(310);
    sampling = false;
    return {initialHeight:round(initial), expandedHeight:round(openHeight),
      finalHeight:round(details.getBoundingClientRect().height), finalOpen:details.open, points, actions};
  }

  const mediaPosition = () => Number(document.querySelector('.wp-media-time input')?.value);
  async function tickPulse(count, cadence) {
    const first = Date.now() - 120000;
    const points = Array.from({length:120},(_,i)=>({time:first+i*1000,bpm:70+(i%9)}));
    const initialRoot = root();
    const scroll = body().scrollTop;
    let maxHeightChange = 0;
    let maxScrollChange = 0;
    let sameRoot = true;
    let height;
    const sample = () => {
      sameRoot &&= root() === initialRoot;
      const nextHeight = root().getBoundingClientRect().height;
      height ??= nextHeight;
      maxHeightChange = Math.max(maxHeightChange, Math.abs(nextHeight-height));
      maxScrollChange = Math.max(maxScrollChange, Math.abs(body().scrollTop-scroll));
    };
    for (let i=0;i<count;i++) {
      points.push({time:first+120000+i*1000,bpm:72+(i%8)});
      const bpm = points.map(p=>p.bpm);
      motionFixture({type:'pulseLive',id:'pro',recording:true,automatic:false,windowSeconds:60,
        trace:{first,last:points.at(-1).time,points,count:points.length,key:1,
          coveredMs:points.at(-1).time-first,low:Math.min(...bpm),high:Math.max(...bpm),
          mean:Math.round(bpm.reduce((a,b)=>a+b,0)/bpm.length)},notice:null});
      await frame();
      await frame();
      sample();
      await pause(cadence);
    }
    return {ticks:count, current:current(), sameRoot, maxHeightChange:round(maxHeightChange),
      maxScrollChange:round(maxScrollChange)};
  }

  window.motionAudit = {openPhase,closePhase,navigate,rapid,disclosure,mediaPosition,tickPulse};
}"""

COUNTERS = (
    "LayoutCount", "RecalcStyleCount", "LayoutDuration", "RecalcStyleDuration",
    "ScriptDuration", "TaskDuration", "Nodes", "JSHeapUsedSize",
)


def counters(session):
    return {entry["name"]: entry["value"] for entry in session.send("Performance.getMetrics")["metrics"]
            if entry["name"] in COUNTERS}


def percentile(values, quantile):
    if not values:
        return None
    values = sorted(values)
    at = (len(values) - 1) * quantile
    low = int(at)
    high = min(low + 1, len(values) - 1)
    return round(values[low] + (values[high] - values[low]) * (at - low), 2)


def summarize(samples):
    frames = samples.pop("frames")
    samples["frameStats"] = {
        "count":len(frames), "p50Ms":percentile(frames, .5), "p95Ms":percentile(frames, .95),
        "maxMs":max(frames, default=None), "over25Ms":sum(ms > 25 for ms in frames),
        "over50Ms":sum(ms > 50 for ms in frames),
    }
    return samples


def comparison(reports):
    """Condense repeated runs without claiming statistical significance."""
    groups = {}
    for run in reports:
        groups.setdefault((run["web"], run["motion"]), []).append(run)
    result = []
    for (web, motion), runs in groups.items():
        phases = {}
        for phase in dict.fromkeys(name for run in runs for name in run["phases"]):
            samples = [run["phases"][phase] for run in runs if phase in run["phases"]]
            frame_p95 = [s["frameStats"]["p95Ms"] for s in samples
                         if s["frameStats"]["p95Ms"] is not None]
            timings = [visit["domMs"] for s in samples for visit in s["detail"]] if (
                phase in ("cold-navigation","warm-navigation")) else []
            phases[phase] = {
                "samples":len(samples),
                "medianDestinationMs":median(timings) if timings else None,
                "worstDestinationMs":max(timings) if timings else None,
                "medianFrameP95Ms":median(frame_p95) if frame_p95 else None,
                "medianTaskMs":round(median(s["counters"].get("TaskDuration",0)*1000 for s in samples),2),
                "medianLayoutCount":median(s["counters"].get("LayoutCount",0) for s in samples),
                "medianMutations":median(sum(s["mutations"].values()) for s in samples),
                "blankFrames":sum(len(s["blankFrames"]) for s in samples),
                "longTasks":sum(len(s["longTasks"]) for s in samples),
                "peakLongAnimations":max(s.get("peakLongAnimations",0) for s in samples),
            }
        result.append({"web":web,"motion":motion,"runs":len(runs),"phases":phases})
    return result


def sample(page, session, action, *, frames=True):
    page.evaluate("frames => motionAudit.openPhase(frames)", frames)
    start = counters(session)
    detail = action()
    end = counters(session)
    result = summarize(page.evaluate("motionAudit.closePhase()"))
    result["counters"] = {key:round(end[key] - value, 4) for key, value in start.items() if key in end}
    result["detail"] = detail
    return result


def exercise(browser, web, width, reduced, idle_ms, ticks):
    page, errors = packaged.open_page(browser, web, HOST, width=width, reduced=reduced)
    page.set_default_timeout(5000)
    expect(page.locator(".wp-hero--controls")).to_be_visible()
    page.evaluate(INSTALL, MARKERS)
    page.wait_for_timeout(300)
    session = page.context.new_cdp_session(page)
    session.send("Performance.enable")
    report = {"errors":errors, "phases":{}}
    phases = report["phases"]

    def record(label, action, frames=True):
        result = sample(page, session, action, frames=frames)
        phases[label] = result
        stats = result["frameStats"]
        p95 = f"{stats['p95Ms']}ms" if frames else "n/a"
        print(f"  {label:<23} {sum(result['mutations'].values()):5} mutations  "
              f"p95 {p95}  {len(result['blankFrames'])} blank frames  "
              f"{len(result['longTasks'])} long tasks", flush=True)
        return result["detail"]

    def navigate(ids, hold=220):
        return page.evaluate("([ids,hold]) => motionAudit.navigate(ids,hold)", [ids, hold])

    def idle_media():
        before = page.evaluate("motionAudit.mediaPosition()")
        page.wait_for_timeout(idle_ms)
        after = page.evaluate("motionAudit.mediaPosition()")
        return {"before":before, "after":after, "difference":after-before}

    try:
        report["ownerPreview"] = page.locator('[data-destination="ownerPreview"]').count() > 0
        record("cold-navigation", lambda: navigate(ROUTES))
        record("warm-navigation", lambda: navigate(ROUTES * 2))
        sequence = ROUTES * 3
        rapid = record("rapid-navigation", lambda: page.evaluate(
            "ids => motionAudit.rapid(ids,20)", sequence))
        assert rapid["final"] == "home", rapid
        navigate(["audioMotion"])
        # The local sound check is a native nested disclosure with real content.
        disclosure = page.locator(".wp-local-spatial")
        if not disclosure.is_visible():
            page.locator(".wp-spatial-room > summary").click()
            expect(disclosure).to_be_visible()
            page.wait_for_timeout(300)
        result = record("disclosure-reversal", lambda: page.evaluate(
            "() => motionAudit.disclosure('.wp-local-spatial')"))
        assert not result["finalOpen"], result
        assert result["expandedHeight"] > result["initialHeight"], result
        navigate(["home"])
        record("playing-idle", idle_media, frames=False)
        page.locator(".wp-now-playing").get_by_role("button", name="Pause", exact=True).click()
        expect(page.locator(".wp-now-playing")).to_have_attribute("data-state", "paused")
        page.wait_for_timeout(150)
        paused = record("paused-idle", idle_media, frames=False)
        assert paused["difference"] == 0, paused
        navigate(["pulse"])
        page.evaluate("motionFixture({type:'pulseLibrary',id:'pro',sessions:[],failed:false})")
        page.evaluate("() => motionAudit.tickPulse(1,0)")
        expect(page.locator(".wp-pulse-interval-range")).to_be_visible()
        page.wait_for_timeout(120)
        live = record("pulse-live-ticks", lambda: page.evaluate(
            "n => motionAudit.tickPulse(n,200)", ticks))
        assert live["sameRoot"] and live["current"] == "pulse", live
        navigate(["controls"])
        hidden = record("offscreen-pulse-ticks", lambda: page.evaluate(
            "n => motionAudit.tickPulse(n,200)", ticks))
        assert hidden["sameRoot"] and hidden["current"] == "controls", hidden
        record("static-controls-idle", lambda: page.wait_for_timeout(idle_ms), frames=False)
        assert not errors, errors
    except (AssertionError, Error) as error:
        report["failure"] = str(error)
    finally:
        page.close()
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("web", type=Path, nargs="+", help="Built web directories to compare")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--width", type=int, default=520)
    parser.add_argument("--runs", type=int, default=1)
    parser.add_argument("--idle-ms", type=int, default=2500)
    parser.add_argument("--ticks", type=int, default=10)
    parser.add_argument("--motion", choices=["normal","reduce","both"], default="both")
    args = parser.parse_args()
    if any(not (path / "index.html").is_file() for path in args.web):
        parser.error("Every web directory must contain index.html")
    if min(args.runs, args.idle_ms, args.ticks) < 1:
        parser.error("runs, idle-ms and ticks must be positive")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    motions = ["no-preference","reduce"] if args.motion == "both" else [
        "no-preference" if args.motion == "normal" else "reduce"]
    reports = []
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for iteration in range(args.runs):
            builds = args.web if iteration % 2 == 0 else list(reversed(args.web))
            for motion in motions:
                for web in builds:
                    print(f"{web} | {motion} | run {iteration+1}", flush=True)
                    report = exercise(browser, web.resolve(), args.width, motion, args.idle_ms, args.ticks)
                    report.update({"web":str(web), "motion":motion, "width":args.width, "run":iteration+1})
                    reports.append(report)
                    (output / "report.json").write_text(json.dumps(reports,indent=2),encoding="utf-8")
                    if report.get("failure"):
                        print(report["failure"],file=sys.stderr,flush=True)
        browser.close()
    print(f"Saved {len(reports)} samples to {output / 'report.json'}")
    (output / "comparison.json").write_text(json.dumps(comparison(reports),indent=2),encoding="utf-8")
    return int(any(run.get("failure") or run["errors"] for run in reports))


if __name__ == "__main__":
    sys.exit(main())
