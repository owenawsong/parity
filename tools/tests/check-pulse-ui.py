"""Check Pulse against a web build using the simulated desktop host."""

from pathlib import Path
import re
import runpy
import sys

from playwright.sync_api import expect, sync_playwright


suite = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
host = suite["MAIN_HOST"].replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    "const send = window.inject = data => receive?.({data: structuredClone(data)});",
).replace(
    "const onCommand = (command) => {",
    "window.commands = []; const onCommand = command => { commands.push(command);",
)


def check_feed(page):
    page.locator("[data-destination=windows]").click()
    page.locator(".wp-app-settings").get_by_role("button", name="Advanced settings").click()
    feed = page.locator(".wp-pulse-feed")
    feed.get_by_text("Local heart-rate feed").click()
    toggle = feed.get_by_role("switch", name="Share live readings on this PC")
    page.evaluate("""() => {
        Object.defineProperty(navigator, 'clipboard', {value: {writeText: async () => { throw Error('denied'); }}});
        window.feed = {type:'pulseFeed', overlay:null, data:null, unavailable:false};
        inject(feed);
    }""")
    expect(toggle).to_be_enabled()
    expect(toggle).not_to_be_checked()
    assert not page.evaluate("commands.some(c => c.type === 'setPulseFeed')")
    toggle.check()
    assert page.evaluate("commands.findLast(c => c.type === 'setPulseFeed').value")
    page.evaluate("inject({...feed, overlay:'test-overlay', data:'test-data'})")
    feed.get_by_role("button", name="Copy OBS URL").click()
    link = feed.locator("input[type=text]")
    expect(link).to_have_value("test-overlay")
    expect(feed.get_by_text("Anyone with the link", exact=False)).to_be_visible()
    rotate = feed.get_by_role("button", name="Replace links")
    rotate.click()
    expect(link).to_have_value("")
    expect(rotate).to_be_disabled()
    rotate.evaluate("button => button.click()")
    assert page.evaluate("commands.filter(c => c.type === 'rotatePulseFeed').length") == 1
    page.evaluate("inject({...feed, overlay:'new-overlay', data:'new-data'})")
    expect(rotate).to_be_enabled()
    expect(feed.get_by_text("Links replaced.", exact=False)).to_be_visible()
    toggle.uncheck()
    assert page.evaluate("commands.findLast(c => c.type === 'setPulseFeed').value") is False
    page.evaluate("inject(feed)")
    expect(feed.get_by_role("button", name="Copy OBS URL")).to_be_hidden()


def exercise(browser, web, width):
    page, errors = suite["open_page"](browser, web, host, width=width)
    page.locator("[data-destination=pulse]").click()
    start = page.get_by_role("button", name="Start session")
    expect(start).to_be_visible()
    page.clock.install()

    def send(**message):
        page.evaluate("message => inject(message)", {"id": "pro", **message})

    def command(name):
        return page.evaluate("name => commands.findLast(c => c.type === name)", name)

    idle = dict(type="pulseLive", automatic=False, recording=False, trace=None, windowSeconds=60, notice=None)
    send(type="pulseLibrary", sessions=[], failed=False)
    send(**idle)
    expect(page.get_by_role("heading", name="Follow your heart rate")).to_be_visible()
    expect(page.get_by_text("Sessions stay on this PC", exact=True)).to_be_visible()
    expect(page.locator(".wp-pulse-history")).to_be_hidden()
    expect(page.locator(".wp-pulse-art img").first).to_have_attribute("src", re.compile("pro3-left"))
    assert start.bounding_box()["height"] >= 36
    send(type="ear", ear={"left": "inCase", "right": "inCase"})
    expect(page.get_by_text("Put in one or both AirPods", exact=False)).to_be_visible()
    send(type="ear", ear={"left": "inEar", "right": "out"})
    expect(page.get_by_text("Keep at least one AirPod", exact=False)).to_be_visible()
    send(**{**idle, "notice": "saveFailed"})
    expect(page.locator(".wp-pulse-local")).to_be_hidden()
    expect(page.get_by_text("Recording stopped because", exact=False)).to_be_visible()
    send(**idle)
    expect(page.locator(".wp-pulse-plot")).to_be_hidden()
    assert not command("startPulse") and not command("setAutomaticPulse")
    start.click()
    assert command("startPulse")["id"] == "pro"
    send(**{**idle, "notice": "unavailable"})
    expect(page.get_by_text("The sensor is unavailable.", exact=False)).to_be_visible()
    expect(start).to_be_enabled()
    start.click()

    # Five-second readings with a real gap between 75s and 105s.
    first = page.evaluate("Date.now()") - 120_000
    points = [dict(time=first + s * 1000, bpm={10: 60, 65: 90}.get(s, 75))
              for s in range(0, 121, 5) if not 75 < s < 105]
    entry = dict(key=101, first=first, last=first + 120_000, mean=75, count=len(points))
    trace = dict(**entry, low=60, high=90, coveredMs=90_000, points=points)
    send(**{**idle, "recording": True, "trace": trace})
    expect(page.locator(".wp-pulse-art")).to_be_hidden()
    scrub = page.get_by_role("slider", name="Inspect heart-rate readings")
    expect(page.locator(".wp-pulse-interval-range")).to_have_text("75–90 BPM in view")
    expect(page.locator(".wp-pulse-latest")).to_be_visible()
    scrub.hover()
    expect(scrub).to_have_attribute("aria-valuetext", re.compile("No reading"))
    page.mouse.move(0, 0)
    scrub.press("ArrowLeft")
    expect(scrub).to_have_attribute("aria-valuetext", "75 BPM · 01:55")
    scrub.press("Escape")
    page.clock.fast_forward(8100)
    expect(page.locator(".wp-pulse-latest")).to_be_hidden()
    expect(page.get_by_text("Waiting for a fresh reading.", exact=False)).to_be_visible()
    page.get_by_role("button", name="End session").click()
    assert command("endPulse")["id"] == "pro"
    send(**idle)

    older = dict(key=100, first=first - 120_000, last=first - 60_000, mean=70, count=13)
    send(type="pulseLibrary", sessions=[entry, older], failed=False)
    bars = page.locator(".wp-session-bar")
    expect(bars.locator("b")).to_have_text(["70", "75"])
    page.get_by_role("combobox", name="Compare sessions by").select_option("time")
    expect(bars.locator("b")).to_have_text(["01:00", "02:00"])
    bars.last.press("Enter")
    detail = command("readPulse")
    assert detail["positionMs"] == entry["key"]
    # The archive marks gaps with a zero immediately before the next real reading.
    saved = points[:-4] + [dict(time=first + 105_000, bpm=0)] + points[-4:]
    send(type="pulseDetail", request=detail["request"], key=101, trace={**trace, "points": saved})
    page.get_by_role("button", name="Show highest reading").click()
    expect(scrub).to_have_attribute("aria-valuetext", "90 BPM · 01:05")
    page.get_by_role("combobox", name="Session zoom").select_option("15")
    zoom = command("readPulseWindow")
    assert (zoom["windowStartMs"], zoom["windowEndMs"]) == (first + 57_500, first + 72_500)
    pan = page.get_by_role("slider", name="Session position")
    pan.press("Home")
    next_step = page.get_by_role("button", name="Next interval")
    previous = page.get_by_role("button", name="Previous interval")
    for event in ("pointercancel", "blur"):
        before = command("readPulseWindow")
        pan.focus()
        pan.evaluate("e => { e.value = '500'; e.dispatchEvent(new Event('input')); }")
        expect(page.locator(".wp-pulse-preview")).to_be_visible()
        pan.dispatch_event(event)
        expect(page.locator(".wp-pulse-preview")).to_be_hidden()
        expect(pan).to_have_value("0")
        assert command("readPulseWindow") == before
    next_step.press("Enter")
    previous.press("Enter")
    expect(pan).to_be_focused()
    expect(previous).to_be_disabled()
    next_step.click()
    window = command("readPulseWindow")
    assert (window["windowStartMs"], window["windowEndMs"]) == (first + 15_000, first + 30_000)
    send(type="pulseWindow", key=101, request=window["request"], points=points[3:7])
    expect(scrub).to_be_visible()
    send(type="pulseWindow", key=101, request=zoom["request"], points=None)
    scrub.press("End")
    expect(scrub).to_have_attribute("aria-valuetext", "75 BPM · 00:30")
    assert page.locator(".wp-body").evaluate("e => e.scrollWidth <= e.clientWidth")
    pan.press("End")
    previous.press("Enter")
    next_step.press("Enter")
    expect(pan).to_be_focused()
    expect(next_step).to_be_disabled()
    send(type="pulseWindow", key=101, request=command("readPulseWindow")["request"], points=None)
    expect(page.get_by_text("This recording could not be read.")).to_be_visible()
    expect(scrub).to_be_hidden()
    page.get_by_role("button", name="Back to live").click()
    expect(page.locator('[data-session="101"]')).to_be_focused()
    if width == 520:
        check_feed(page)
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    if len(sys.argv) != 2 or not (Path(sys.argv[1]) / "index.html").is_file():
        raise SystemExit("Pass the directory containing the built web UI.")
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width in (375, 520, 900):
            exercise(browser, Path(sys.argv[1]).resolve(), width)
        browser.close()
    print("Pulse live, archive and local feed checks passed.")
