"""Audit the packaged desktop web UI with the simulated host (no hardware).

Example:
  python tools/tests/check-window-layout.py .build/web --output .build/layout
Use --widths 320 375, --themes dark, or --motion both for targeted iteration.
Screenshots show the top and, where scrollable, the end of every audited pane.
The JSON report is suitable for diffing findings across builds. --fail-on-issues
returns a failing exit code for observed layout/accessibility issues.
"""

import argparse
import importlib.util
import itertools
import json
from pathlib import Path
import re
import sys

from playwright.sync_api import Error, expect, sync_playwright

SPEC = importlib.util.spec_from_file_location(
    "packaged_ui", Path(__file__).with_name("check-packaged-ui.py")
)
packaged = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(packaged)

HOST = packaged.MAIN_HOST.replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    """const send = data => {
        if (data.type === 'init') window.layoutInitial = structuredClone(data);
        receive?.({data: structuredClone(data)});
    }; window.layoutFixture = send;""",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        (window.layoutCommands ||= []).push(command);
        // The refresh fixture supplies exactly one reply. The default preview
        // host must not race it and win the same request on a faster machine.
        if (command.type === 'readConnectionCheck' && window.supplyCheck) return;
        if (command.type === 'watchHeadphoneLevel' && window.supplyLevels) return;
        queueMicrotask(() => onCommand(command));
    },""",
)

# Measure rendered content and clipping containers, allowing user-scrollable
# regions to reveal their contents. Ignore deliberate ellipsis and visual-only
# clipping (chart marks, masked artwork, switches' hidden native inputs).
LAYOUT = r"""() => {
  const margin = 2;
  const findings = [];
  const root = document.documentElement;
  const frame = document.querySelector('.wp-body');
  const describe = el => {
    const name = el.getAttribute('aria-label') || el.getAttribute('title') || '';
    return el.tagName.toLowerCase() + (el.id ? '#' + el.id : '') +
      Array.from(el.classList).slice(0, 3).map(c => '.' + c).join('') +
      (name ? ' [' + name + ']' : '');
  };
  const visible = el => {
    if (!el.checkVisibility({checkOpacity:true, checkVisibilityCSS:true})) return false;
    if (el.closest('[hidden], [inert], svg, .wp-sr')) return false;
    for (let parent = el.parentElement; parent; parent = parent.parentElement) {
      if (parent.matches('details:not([open])') && !parent.querySelector(':scope > summary')?.contains(el)) return false;
    }
    const s = getComputedStyle(el);
    return s.clipPath !== 'inset(50%)' && s.clip === 'auto';
  };
  const px = value => Math.round(value);
  const size = el => ({
    client: [el.clientWidth, el.clientHeight],
    scroll: [el.scrollWidth, el.scrollHeight],
    overflow: [getComputedStyle(el).overflowX, getComputedStyle(el).overflowY],
  });
  const regions = [root, frame, document.querySelector('.wp-destinations')].filter(Boolean);
  for (const el of regions) {
    if (!visible(el)) continue;
    // Horizontal page scrolling in the shell or its navigation is a layout issue.
    if (el.scrollWidth > el.clientWidth + margin) {
      findings.push({kind:'horizontal-overflow', element:describe(el),
        pixels:el.scrollWidth - el.clientWidth, ...size(el)});
    }
    const overflowY = getComputedStyle(el).overflowY;
    if (el.scrollHeight > el.clientHeight + margin && !['auto','scroll'].includes(overflowY)) {
      findings.push({kind:'vertical-overflow', element:describe(el),
        pixels:el.scrollHeight - el.clientHeight, ...size(el)});
    }
  }
  const clip = (rect, el, isText) => {
    let xScrollable = false, yScrollable = false;
    let left = rect.left, right = rect.right, top = rect.top, bottom = rect.bottom;
    for (let parent = isText ? el : el.parentElement; parent; parent = parent.parentElement) {
      const style = getComputedStyle(parent);
      const box = parent.getBoundingClientRect();
      const xMin = box.left + parent.clientLeft, xMax = xMin + parent.clientWidth;
      const yMin = box.top + parent.clientTop, yMax = yMin + parent.clientHeight;
      // An inner scroller can shift content into view. Its own boundary still
      // has to fit within each outer clipping ancestor.
      if (style.overflowX !== 'visible' && !xScrollable) {
        if (style.overflowX === 'auto' || style.overflowX === 'scroll') {
          if (left + parent.scrollLeft < xMin - margin ||
              right + parent.scrollLeft > xMin + parent.scrollWidth + margin) {
            return {axis:'x', by:describe(parent), pixels:px(Math.max(xMin-left-parent.scrollLeft, right+parent.scrollLeft-xMin-parent.scrollWidth))};
          }
          xScrollable = parent.scrollWidth > parent.clientWidth + margin;
        } else if (left < xMin-margin || right > xMax+margin) {
          if (isText && (style.textOverflow === 'ellipsis' || style.webkitLineClamp !== 'none')) return null;
          return {axis:'x', by:describe(parent), pixels:px(Math.max(xMin-left,right-xMax))};
        }
      }
      if (style.overflowY !== 'visible' && !yScrollable) {
        if (style.overflowY === 'auto' || style.overflowY === 'scroll') {
          if (top + parent.scrollTop < yMin - margin ||
              bottom + parent.scrollTop > yMin + parent.scrollHeight + margin) {
            return {axis:'y', by:describe(parent), pixels:px(Math.max(yMin-top-parent.scrollTop,bottom+parent.scrollTop-yMin-parent.scrollHeight))};
          }
          yScrollable = parent.scrollHeight > parent.clientHeight + margin;
        } else if (top < yMin-margin || bottom > yMax+margin) {
          if (isText && (style.textOverflow === 'ellipsis' || style.webkitLineClamp !== 'none')) return null;
          return {axis:'y', by:describe(parent), pixels:px(Math.max(yMin-top,bottom-yMax))};
        }
      }
    }
    if (!xScrollable && (left < -margin || right > innerWidth+margin)) {
      return {axis:'x', by:'viewport', pixels:px(Math.max(-left,right-innerWidth))};
    }
    if (!yScrollable && (top < -margin || bottom > innerHeight+margin)) {
      return {axis:'y', by:'viewport', pixels:px(Math.max(-top,bottom-innerHeight))};
    }
    return null;
  };
  const controlSelector = 'button, select, textarea, input:not([type=hidden]), a[href], summary,' +
    '[role=button], [role=switch], [role=radio], [role=checkbox], [role=slider], [role=combobox], [role=tab]';
  for (const el of document.querySelectorAll(controlSelector)) {
    if (!visible(el)) continue;
    const rect = el.getBoundingClientRect();
    // Native checkbox/radio controls often have a visually larger label.
    if (rect.width < 3 || rect.height < 3) continue;
    const issue = clip(rect, el, false);
    if (issue) findings.push({kind:'clipped-control', element:describe(el),
      text:el.textContent.trim().replace(/\s+/g,' ').slice(0,100), ...issue});
  }

  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    const el = node.parentElement;
    const text = node.textContent.trim().replace(/\s+/g, ' ');
    if (!text || !el || !visible(el) ||
        el.closest('option, textarea, script, style, svg, [aria-hidden=true]')) continue;
    const range = new Range();
    range.selectNodeContents(node);
    const boxes = Array.from(range.getClientRects()).filter(r => r.width > 2 && r.height > 2);
    for (const box of boxes) {
      const issue = clip(box, el, true);
      if (issue) {
        findings.push({kind:'clipped-text', element:describe(el), text:text.slice(0,100), ...issue});
        break;
      }
    }
  }
  return {regions:Object.fromEntries(regions.map(el => [describe(el), size(el)])), findings};
}"""

NAMED_ROLES = {
    "button", "toggleButton", "checkBox", "checkbox", "radio", "switch",
    "slider", "textBox", "textbox", "comboBox", "combobox", "spinButton",
    "spinbutton", "link", "tab", "DisclosureTriangle", "menuitem",
    "menuitemcheckbox", "menuitemradio", "meter", "searchbox",
}


def accessibility(session):
    """Use Chromium's computed accessibility names, including native labels."""
    issues = []
    nodes = session.send("Accessibility.getFullAXTree")["nodes"]
    for node in nodes:
        role = node.get("role", {}).get("value")
        name = node.get("name", {}).get("value", "")
        if node.get("ignored") or role not in NAMED_ROLES or str(name).strip():
            continue
        backend_id = node.get("backendDOMNodeId")
        if not backend_id:
            continue
        html = session.send("DOM.getOuterHTML", {"backendNodeId": backend_id})["outerHTML"]
        issues.append({
            "kind": "unnamed-control", "role": role,
            "element": re.match(r"<[^>]*>", html).group(0)[:240],
        })
    return issues


def settle(page):
    # Let render scheduling and font metrics settle. Reduced motion is the
    # default, but normal-motion runs also wait for page-entry transitions.
    page.evaluate("""async () => {
        await document.fonts.ready;
        await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    }""")
    if page.evaluate("matchMedia('(prefers-reduced-motion: no-preference)').matches"):
        page.wait_for_timeout(260)


def capture(page, session, folder, label, focus=None):
    pane = page.locator(".wp-body")
    expect(pane).to_be_visible()
    pane.evaluate("el => el.scrollTop = 0")
    settle(page)
    info = page.evaluate(LAYOUT)
    info["findings"].extend(accessibility(session))
    info["headings"] = page.get_by_role("heading").all_text_contents()
    info["disabledControls"] = page.locator(".wp-body :is(:disabled,[aria-disabled=true]):visible").count()
    top = folder / f"{label}.png"
    page.screenshot(path=top, animations="disabled")
    info["screenshots"] = [top.name]
    if focus:
        page.locator(focus).first.evaluate("el => el.scrollIntoView({block:'center',behavior:'instant'})")
        settle(page)
        detail = folder / f"{label}-detail.png"
        page.screenshot(path=detail, animations="disabled")
        info["screenshots"].append(detail.name)
    # Confirm the actual scroll pane can expose its last content; capture it
    # independently from the above-fold screenshot.
    if pane.evaluate("el => el.scrollHeight - el.clientHeight > 8"):
        pane.evaluate("el => el.scrollTop = el.scrollHeight")
        settle(page)
        unreachable = pane.evaluate("el => el.scrollHeight - el.clientHeight - el.scrollTop")
        if unreachable > 2:
            info["findings"].append({
                "kind":"scroll-end-unreachable", "element":"div.wp-body",
                "pixels":round(unreachable),
            })
        bottom = folder / f"{label}-bottom.png"
        page.screenshot(path=bottom, animations="disabled")
        info["screenshots"].append(bottom.name)
        pane.evaluate("el => el.scrollTop = 0")
    return info


def navigate(page, destination):
    nav = page.locator(f'[data-destination="{destination}"]')
    nav.click()
    expect(nav).to_have_attribute("aria-current", "page")


def open_details(page):
    # Re-query after each pass, since one disclosure may expose another.
    for _ in range(4):
        summaries = page.locator(".wp-body details:not([open]) > summary:visible")
        if not summaries.count():
            break
        # Activate only visible native disclosures, as via a normal click.
        for summary in summaries.all()[::-1]:
            if summary.is_visible() and not summary.evaluate("el=>el.parentElement.open"):
                summary.click()
                settle(page)


def subpage(page, name, selector):
    page.get_by_role("button", name=re.compile(name, re.I)).first.click()
    expect(page.locator(selector)).to_be_visible()


def scenario(page, value):
    page.evaluate("value => window.postMessage({pairsidePreview:true,scenario:value}, '*')", value)
    settle(page)


def exercise_connections(page, audit):
    """User-initiated routing, diagnostics and update paths with simulated endpoint data."""
    expect(page.locator(".wp-hero--controls")).to_be_visible()
    navigate(page, "micSetup")
    page.wait_for_function("layoutCommands.some(c => c.type === 'watchMicSetup' && c.value)")
    request = page.evaluate("layoutCommands.findLast(c=>c.type==='watchMicSetup' && c.value).request")
    setup = dict(type="micSetup", watchRequest=request, input="Microphone array", callsInput="AirPods Pro",
                 callsId="buds", targetId="buds", target="AirPods Pro", settingDefault=False,
                 routeError=None, output="AirPods Pro", callsOutput="AirPods Pro", defaultInput=False,
                 defaultCalls=True, callsMuted=False, capturedMs=0, fault=None, canMonitor=False,
                 monitoring=None, sources=[dict(id="pc", name="Microphone array"), dict(id="usb", name="USB microphone")])
    page.evaluate("data => layoutFixture(data)", setup)
    group = page.locator(".wp-call-choice")
    group.locator("summary").click()
    expect(group.locator("select")).to_have_value("pc")
    audit("choose-call-input", ".wp-mic-route-summary")
    group.get_by_role("button", name="Set call mic").click()
    command = page.evaluate("layoutCommands.findLast(c=>c.type==='chooseCallsInput')")
    assert command and command["name"] == "buds" and command["id"] == "pc" and command["request"] == request, command
    setup.update(callsInput="Microphone array", callsId="pc", defaultCalls=False, undoInput="buds")
    page.evaluate("data => layoutFixture(data)", setup)
    undo = page.get_by_role("button", name=re.compile("Switch back to"))
    expect(undo).to_be_visible()
    audit("undo-call-input", ".wp-mic-route-summary")
    setup.update(callsId="usb", callsInput="USB microphone", undoInput=None, routeError="changed")
    page.evaluate("data => layoutFixture(data)", setup)
    expect(undo).to_be_hidden()
    audit("call-input-changed", ".wp-mic-route-summary")
    navigate(page, "windows")
    subpage(page, r"Advanced settings", ".wp-advanced-page")
    page.wait_for_function("layoutCommands.some(c => c.type==='readConnectionCheck')")
    check = page.locator(".wp-connection-check")
    expect(check.locator(".wp-check-details")).to_be_visible()
    details = check.locator(".wp-check-details")
    if not details.evaluate("el=>el.open"):
        details.locator("summary").click()
    page.evaluate("window.supplyCheck = true")
    check.get_by_role("button", name="Check again").click()
    req = page.evaluate("layoutCommands.findLast(c=>c.type==='readConnectionCheck').request")
    report = dict(type="connectionCheck", request=req, service="running", serviceProvider="Parity",
                  serviceVersion="0.33.0.0", adapter="8087:0032", connected=True, playback="AirPods Pro",
                  playbackOnPair=True, knownEndpoints=True, callInput="AirPods Pro", callOutput="AirPods Pro",
                  stereoRestart=dict(stage="Media", ageSeconds=4, elapsedMs=137), callInputKind="stereo",
                  spatialDevice=True, events=[])
    page.evaluate("data => layoutFixture(data)", report)
    expect(check.get_by_text("Windows sent audio after 137 ms")).to_be_visible()
    audit("stereo-restart", ".wp-check-data")
    navigate(page, "windows")
    subpage(page, r"About & legal", ".wp-about__updates")
    page.evaluate("""() => layoutFixture({type:'update',update:{...layoutInitial.update, version:'0.33.0',
       releaseState:'idle',includePreviews:true}})""")
    audit("updates", ".wp-about__updates")
    page.evaluate("""() => layoutFixture({type:'update',update:{...layoutInitial.update,version:'0.33.0',
        includePreviews:true,releaseState:'available',releasePreview:true,releaseVersion:'0.33.1',
        releaseSummary:'Improved stereo recovery after closing the microphone and better support for reconnecting after sleep.'}})""")
    expect(page.get_by_role("button", name="View on GitHub")).to_be_visible()
    audit("new-preview", ".wp-about__updates")


def exercise(page, audit):
    expect(page.locator(".wp-hero--controls")).to_be_visible()
    audit("overview-connected")
    battery = page.locator(".wp-hero button.wp-battery[data-part=left]:visible")
    battery.click()
    expect(page.locator(".wp-charge-page")).to_be_visible()
    audit("battery")
    navigate(page, "home")
    scenario(page, "disconnected")
    expect(page.locator(".wp-hero--offline")).to_be_visible()
    audit("overview-disconnected")
    scenario(page, "failed")
    expect(page.locator(".wp-recovery")).to_be_visible()
    audit("overview-recovery")
    scenario(page, "connected")
    expect(page.locator(".wp-hero--controls")).to_be_visible()
    navigate(page, "audioMotion")
    audit("sound")
    # The preview normally delivers its first signal about 1.25 seconds
    # after subscribing. Check the bottom in BOTH states. Mixing a scroll
    # in the waiting state with a measurement after the chart appeared
    # incorrectly reported the new chart's height as unreachable content.
    page.evaluate("window.supplyLevels = true")
    open_details(page)
    page.wait_for_function("layoutCommands.some(c=>c.type==='watchHeadphoneLevel' && c.value)")
    watch = page.evaluate("layoutCommands.findLast(c=>c.type==='watchHeadphoneLevel' && c.value)")
    packet = dict(type="headphoneLevel", request=watch["request"], id=watch["id"],
                  outputName="Headphones (AirPods Pro)", volumePercent=38, muted=False)
    page.evaluate("data=>layoutFixture(data)", dict(packet, status="waiting"))
    expect(page.locator(".wp-level__waiting")).to_be_visible()
    expect(page.locator(".wp-level__meter")).to_be_hidden()
    audit("sound-waiting")
    page.evaluate("data=>layoutFixture(data)", dict(packet, status="live", stream=1,
                  elapsedMs=250, measuredMs=250, activeMs=250, sampleMs=250,
                  signalDb=-28, averageDb=-28, leftDb=-31, rightDb=-26))
    expect(page.locator(".wp-level__meter")).to_be_visible()
    expect(page.locator(".wp-level__waiting")).to_be_hidden()
    audit("sound-expanded")
    navigate(page, "pulse")
    page.evaluate("layoutFixture({type:'pulseLibrary',id:'pro',sessions:[],failed:false})")
    audit("pulse-empty")
    page.evaluate("""() => {
        const last=Date.now(), first=last-120000;
        const points=Array.from({length:121},(_,i)=>({
            time:first+i*1000,bpm:Math.round(73+2*Math.sin(i/3)+3*Math.sin(i/9)+5*Math.cos(i/6))}));
        const bpm=points.map(p=>p.bpm);
        layoutFixture({type:'pulseLibrary',id:'pro',sessions:[],failed:false});
        layoutFixture({type:'pulseLive',id:'pro',recording:true,automatic:false,windowSeconds:60,
          trace:{first,last,points,count:121,key:1,coveredMs:120000,low:Math.min(...bpm),
            high:Math.max(...bpm),mean:Math.round(bpm.reduce((a,b)=>a+b)/bpm.length)},notice:null});
    }""")
    expect(page.locator(".wp-pulse-interval-range")).to_be_visible()
    audit("pulse-live")
    page.evaluate("""() => {
        const first = new Date(2026, 11, 11, 14).getTime();
        layoutFixture({type:'pulseLive',id:'pro',recording:false,automatic:false,
            windowSeconds:60,trace:null,notice:null});
        layoutFixture({type:'pulseLibrary',id:'pro',sessions:[71,76,68,74,70,67,63].map((mean,i)=>({
            key:100+i,first:first-i*3600000,last:first-i*3600000+120000,mean,count:121})),failed:false});
    }""")
    expect(page.locator(".wp-session-bars button").first).to_be_visible()
    audit("pulse-history")
    open_details(page)
    audit("pulse-expanded")
    navigate(page, "controls")
    audit("controls")
    subpage(page, r"Keyboard shortcuts", ".wp-shortcuts")
    audit("hotkeys")
    navigate(page, "micSetup")
    audit("microphone")
    open_details(page)
    audit("microphone-expanded")
    page.wait_for_function("layoutCommands.some(c => c.type === 'watchMicSetup' && c.value)")
    watch_request = page.evaluate("layoutCommands.findLast(c => c.type === 'watchMicSetup' && c.value).request")
    page.evaluate("""request => layoutFixture({
        type:'micSetup',watchRequest:request,input:null,callsInput:null,callsId:null,
        targetId:null,target:null,settingDefault:false,routeError:null,output:'Speakers',
        defaultInput:false,defaultCalls:false,callsMuted:false,capturedMs:0,fault:null,
        canMonitor:false,monitoring:null,sources:[]
    })""", watch_request)
    expect(page.get_by_role("button", name="Record sample", exact=True)).to_be_disabled()
    audit("microphone-unavailable")
    scenario(page, "disconnected")
    settle(page)
    audit("microphone-disconnected")
    scenario(page, "connected")
    navigate(page, "windows")
    audit("settings")
    open_details(page)
    audit("settings-expanded")
    subpage(page, r"Advanced settings", ".wp-advanced-page")
    audit("advanced")
    open_details(page)
    audit("advanced-expanded")
    navigate(page, "windows")
    subpage(page, r"Appearance", ".wp-appearance-page")
    audit("appearance")
    navigate(page, "home")
    page.evaluate("""() => layoutFixture({...layoutInitial,
      devices:[],state:null,attached:null})""")
    expect(page.get_by_role("heading", name="Pair your AirPods")).to_be_visible()
    audit("unpaired")
    page.evaluate("""() => layoutFixture({...layoutInitial,adapterUnsupported:true})""")
    settle(page)
    audit("unsupported")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("web", type=Path, help="Packaged web directory containing index.html")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--widths", type=int, nargs="+", default=[320, 375, 520, 900])
    parser.add_argument("--height", type=int, default=644)
    parser.add_argument("--themes", nargs="+", choices=["dark", "light"], default=["dark", "light"])
    parser.add_argument("--motion", choices=["reduce", "normal", "both"], default="reduce")
    parser.add_argument("--forced-colors", action="store_true")
    parser.add_argument("--connections", action="store_true", help="Focus on routing, recovery and updates")
    parser.add_argument("--fail-on-issues", action="store_true")
    args = parser.parse_args()
    web = args.web.resolve()
    if not (web / "index.html").is_file():
        parser.error("web must contain index.html")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    report = []
    motions = ["reduce", "no-preference"] if args.motion == "both" else [
        "no-preference" if args.motion == "normal" else "reduce"]
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width, theme, motion in itertools.product(args.widths, args.themes, motions):
            folder = output / f"{width}x{args.height}-{theme}-{motion}"
            folder.mkdir(exist_ok=True)
            page, errors = packaged.open_page(browser, web, HOST, width=width, reduced=motion)
            page.set_default_timeout(4500)
            page.set_viewport_size({"width":width, "height":args.height})
            page.emulate_media(color_scheme=theme, forced_colors="active" if args.forced_colors else "none")
            page.wait_for_function("window.layoutInitial?.state")
            page.evaluate("theme => window.postMessage({pairsidePreview:true,theme}, '*')", theme)
            expect(page.locator("html")).to_have_attribute("data-theme", theme)
            session = page.context.new_cdp_session(page)
            run = {"width":width, "height":args.height, "theme":theme, "motion":motion,
                   "forcedColors":args.forced_colors, "scenes":{}, "errors":errors}
            report.append(run)

            def audit(label, focus=None):
                info = capture(page, session, folder, label, focus)
                run["scenes"][label] = info
                print(f"{folder.name}/{label}: {len(info['findings'])} findings", flush=True)

            try:
                (exercise_connections if args.connections else exercise)(page, audit)
            except (AssertionError, Error) as error:
                run["error"] = str(error)
                page.screenshot(path=folder / "audit-error.png", animations="disabled")
                print(f"{folder.name}: {error}", file=sys.stderr, flush=True)
            finally:
                page.close()
                (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        browser.close()
    findings = sum(len(scene["findings"]) for run in report for scene in run["scenes"].values())
    failed = any(run.get("error") or run["errors"] for run in report)
    print(f"{sum(len(run['scenes']) for run in report)} scenes audited; {findings} findings. {output / 'report.json'}")
    return 1 if failed or args.fail_on_issues and findings else 0


if __name__ == "__main__":
    sys.exit(main())
