"""Check Sound's precision controls, playback settings and monitor against a simulated host."""

import argparse
from pathlib import Path
import runpy
import time

from playwright.sync_api import expect, sync_playwright


helpers = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
# Keep the real preview host's settings echoes. Supply deterministic samples
# ourselves so that the level monitor can receive late packets after a reset.
host = helpers["MAIN_HOST"].replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    """const send = data => {
        if (data.type === 'init') window.soundInitial = structuredClone(data.state);
        receive?.({data: structuredClone(data)});
    };
    window.soundSend = send;
    window.soundCommands = [];""",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        soundCommands.push(structuredClone(command));
        if (command.type !== 'watchHeadphoneLevel') queueMicrotask(() => onCommand(command));
    },""",
)


def check_contrast(eq):
    # Resolve theme colors in the browser and composite any muted ancestor
    # opacity onto the card before comparing foreground/background luminance.
    ratios = eq.evaluate("""card => {
        const ctx = document.createElement('canvas').getContext('2d');
        const luminance = () => {
            const [r,g,b] = Array.from(ctx.getImageData(0,0,1,1).data, byte => {
                const c = byte / 255;
                return c <= .04045 ? c/12.92 : ((c+.055)/1.055)**2.4;
            });
            return .2126*r + .7152*g + .0722*b;
        };
        const ratio = (selector, property) => {
            const node = card.querySelector(selector);
            ctx.globalAlpha = 1;
            ctx.fillStyle = getComputedStyle(card).backgroundColor;
            ctx.fillRect(0,0,1,1);
            const bg = luminance();
            for (let el = node; el !== card; el = el.parentElement)
                ctx.globalAlpha *= Number(getComputedStyle(el).opacity);
            ctx.fillStyle = getComputedStyle(node)[property];
            ctx.fillRect(0,0,1,1);
            const fg = luminance();
            return (Math.max(bg,fg)+.05)/(Math.min(bg,fg)+.05);
        };
        return [ratio('.wp-sound-band label','color'), ratio('.wp-sound-band__value','color'),
                ratio('.wp-sound-scale','color'), ratio('.wp-eq-curve path:last-child','stroke'),
                ratio('.wp-eq-marker','borderTopColor')];
    }""")
    assert min(ratios[:3]) >= 4.5 and min(ratios[3:]) >= 3, ratios


def precision(browser, web, width, theme, rtl):
    page, errors = helpers["open_page"](browser, web, host.replace("theme: 'dark'", f"theme: '{theme}'"), width=width)
    if rtl:
        page.evaluate("document.documentElement.dir = 'rtl'")
    page.locator('[data-destination="audioMotion"]').click()
    eq = page.locator(".wp-eq-card")
    bass = eq.get_by_role("slider", name="Bass")
    raise_bass = eq.get_by_role("button", name="Increase Bass")
    expect(raise_bass).to_be_enabled()
    initial = page.evaluate("soundInitial")
    original = initial["onboardEq"]
    edited = {**original, "low": original["low"] + 3}
    room = page.locator(".wp-spatial-room")
    expect(room).to_have_attribute("open", "")
    start_y = room.bounding_box()["y"]
    page.clock.install(time=0)
    page.clock.pause_at(1000)

    def writes():
        return page.evaluate("soundCommands.filter(c => ['setOnboardEq','previewOnboardEq'].includes(c.type))")

    def saved(*values):
        page.clock.run_for(300)
        commands = writes()
        assert [c["value"] for c in commands] == list(values), commands
        assert all(c["type"] == "setOnboardEq" and c["id"] == "pro"
                   and c["connectionId"] == initial["connectionId"] for c in commands), commands
        requests = [c["request"] for c in commands]
        assert requests == sorted(set(requests)), requests
        assert abs(room.bounding_box()["y"] - start_y) < 1, (width, commands)

    def locked():
        before = writes()
        for slider in eq.get_by_role("slider").all():
            expect(slider).to_be_disabled()
            box = slider.bounding_box()
            page.mouse.click(box["x"] + box["width"] / 2, box["y"] + 15)
        # Press where the step button was. Neither a disabled band nor a
        # hidden stepper may write a new curve or start a delayed preview.
        page.mouse.click(x, y)
        page.clock.run_for(500)
        assert writes() == before

    box = raise_bass.bounding_box()
    assert box["height"] >= 32 and box["width"] >= 24, box
    x, y = box["x"] + box["width"] / 2, box["y"] + box["height"] / 2
    page.mouse.move(x, y)
    page.mouse.down()
    page.clock.run_for(600)
    assert not writes()
    page.mouse.up()
    page.clock.run_for(32)
    expect(bass).to_have_value(str(original["low"] + 1))
    raise_bass.press("Space")
    raise_bass.press("Enter")
    page.clock.run_for(180)
    expect(bass).to_have_value(str(edited["low"]))
    expect(bass).to_have_attribute("aria-valuetext", "+5")
    assert not writes()
    saved(edited)

    # Selecting a curve must send it once so it can be heard. The Original
    # and Recommended views themselves are read-only.
    eq.get_by_role("radio", name="Original").press("Space")
    saved(edited, original)
    locked()
    eq.get_by_role("radio", name="Edited").press("Space")
    saved(edited, original, edited)
    eq.get_by_role("button", name="Keep current").press("Space")
    saved(edited, original, edited)
    expect(bass).to_be_focused()
    eq.get_by_role("radio", name="Recommended").press("Space")
    recommended = {**edited, "enabled": False}
    saved(edited, original, edited, recommended)
    expect(eq.locator(".wp-sound-band__value")).to_have_text(["0", "0", "0"])
    bounds = eq.locator(".wp-eq-curve path").last.evaluate("""path => {
        const {y, height} = path.getBBox();
        return {y, height, d: path.getAttribute('d')};
    }""")
    assert abs(bounds["y"] - 50) < .01 and bounds["height"] < .01, bounds
    check_contrast(eq)
    locked()
    eq.get_by_role("radio", name="Custom").press("Space")
    saved(edited, original, edited, recommended, edited)
    expect(bass).to_have_value(str(edited["low"]))
    bass.press("End")
    page.clock.run_for(32)
    expect(raise_bass).to_be_disabled()
    bass.press("ArrowDown")
    saved(edited, original, edited, recommended, edited, {**edited, "low": 99})
    expect(raise_bass).to_be_enabled()
    raise_bass.press("Space")
    page.clock.run_for(32)
    expect(raise_bass).to_be_disabled()
    expect(bass).to_be_focused()
    page.keyboard.press("ArrowDown")
    page.clock.run_for(300)
    expect(bass).to_have_value("99")

    # A real fader drag, unlike a step button, can preview while held. The
    # release must commit the exact preview, including its request identifier.
    previous = writes()
    box = bass.bounding_box()
    page.mouse.move(box["x"] + box["width"] / 2, box["y"] + 12)
    page.mouse.down()
    page.mouse.move(box["x"] + box["width"] / 2, box["y"] + box["height"] * .7, steps=8)
    page.clock.run_for(120)
    assert writes() == previous
    page.clock.run_for(500)
    preview, = writes()[len(previous):]
    assert preview["type"] == "previewOnboardEq" and preview["id"] == "pro", preview
    assert preview["connectionId"] == initial["connectionId"]
    assert preview["value"] == {**edited, "low": int(bass.input_value())}
    assert preview["value"]["low"] < 50
    page.mouse.up()
    page.clock.run_for(300)
    assert writes() == [*previous, preview, {**preview, "type": "setOnboardEq"}]
    assert not errors, errors
    page.close()


def playback(browser, web, width):
    page, errors = helpers["open_page"](browser, web, host, width=width)
    page.locator('[data-destination="audioMotion"]').click()
    tools = page.locator(".wp-sound-tools")
    behavior = tools.locator("summary").filter(has_text="Playback behavior")
    levels = tools.locator("summary").filter(has_text="Playback levels")
    expect(behavior).to_contain_text("0 of 3 on")
    behavior.press("Enter")
    duck = tools.get_by_role("slider", name="Lower media to")
    expect(duck).to_be_hidden()
    conversation = tools.get_by_role("switch", name="Conversation awareness")
    conversation.press("Space")
    expect(duck).to_have_value("50")
    duck.press("ArrowRight")
    expect(duck).to_have_attribute("aria-valuetext", "55%")
    tools.get_by_role("switch", name="Personalized Volume").press("Space")
    sleep = tools.get_by_role("switch", name="Pause when falling asleep")
    sleep.press("Space")
    expect(sleep).to_be_enabled()
    expect(behavior).to_contain_text("3 of 3 on")
    conversation.press("Space")
    expect(duck).to_be_hidden()
    expect(behavior).to_contain_text("2 of 3 on")
    commands = page.evaluate("soundCommands.filter(c => ['setToggle','setHostSetting'].includes(c.type))")
    assert commands == [
        {"type": "setToggle", "name": "conversationAwareness", "value": True},
        {"type": "setHostSetting", "id": "pro", "name": "duckPercent", "value": 55},
        {"type": "setToggle", "name": "personalizedVolume", "value": True},
        {"type": "setHostSetting", "id": "pro", "name": "sleepPause", "value": True},
        {"type": "setToggle", "name": "conversationAwareness", "value": False},
    ], commands

    states = []

    def watch(*changes):
        states.extend(changes)
        deadline = time.monotonic() + 3
        while True:
            watches = page.evaluate("soundCommands.filter(c => c.type === 'watchHeadphoneLevel')")
            if len(watches) >= len(states) or time.monotonic() >= deadline:
                break
            page.wait_for_timeout(20)
        assert [(c["value"], c["request"]) for c in watches] == states, watches
        assert all(c["id"] == "pro" for c in watches)

    watch()
    expect(tools.locator(".wp-level")).to_have_count(0)
    levels.press("Enter")
    watch((True, 1))
    waiting = tools.locator(".wp-level__waiting")
    panel = tools.locator(".wp-level")
    reset = tools.get_by_role("button", name="Reset session")
    meter = tools.locator(".wp-level__meter")
    source = "Headphones (AirPods Pro)"
    expect(waiting).to_be_visible()
    expect(reset).to_be_hidden()
    expect(meter).to_be_hidden()
    empty = dict(type="headphoneLevel", id="pro", request=1, outputName=source, leftDb=None, rightDb=None)
    for status, hint in [("unsupported", "can’t be measured"), ("waiting", "Play a song"), ("live", "is silent")]:
        packet = {**empty, "status": status}
        if status == "live":
            packet.update(stream=1, sampleMs=125, elapsedMs=125, measuredMs=125, activeMs=0)
        page.evaluate("sample => soundSend(sample)", packet)
        expect(waiting).to_contain_text(hint)
        expect(tools.locator(".wp-level__output")).to_contain_text(source)
        expect(meter).to_be_hidden()
        expect(reset).to_be_hidden()
        assert "—" not in panel.inner_text()
    sample = dict(type="headphoneLevel", id="pro", request=1, status="live", stream=1, elapsedMs=250,
                  sampleMs=250, measuredMs=250, activeMs=250, signalDb=-23, averageDb=-23,
                  leftDb=-34, rightDb=-20, volumePercent=38, muted=True, outputName=source)
    page.evaluate("sample => soundSend(sample)", sample)
    chart = tools.locator(".wp-level__chart")
    chart.scroll_into_view_if_needed()
    expect(tools.locator(".wp-level__value")).to_have_text(["-34", "-20"])
    expect(tools.locator("figcaption")).to_contain_text("High of -20 dBFS(A) · Right")
    expect(tools.locator(".wp-level__output")).to_contain_text("38% volume · Muted")
    expect(waiting).to_be_hidden()
    expect(panel.locator(".wp-level__live")).to_contain_text("dBFS(A)")
    unit = panel.locator(".wp-level__live > div > span")
    unit_x = unit.bounding_box()["x"]
    height = meter.bounding_box()["height"]
    for changes, expected in [
        (dict(signalDb=-119, leftDb=-118, rightDb=-120, elapsedMs=500), "-119"),
        (dict(signalDb=None, leftDb=None, rightDb=None, elapsedMs=750), "No signal"),
        (dict(signalDb=None, leftDb=None, rightDb=None, status="waiting"), "Waiting for playback"),
    ]:
        page.evaluate("sample => soundSend(sample)", {**sample, **changes})
        expect(panel.locator(".wp-level__live")).to_contain_text(expected)
        if changes["signalDb"] is not None:
            assert abs(unit.bounding_box()["x"] - unit_x) < 1, width
        expect(chart).to_be_visible()
        expect(panel.locator("figcaption")).to_contain_text("High of -20 dBFS(A) · Right")
        expect(panel.locator(".wp-level__summary")).to_contain_text("-23 dBFS(A)")
        assert abs(height - meter.bounding_box()["height"]) < 1, (width, expected)
    reset.click()
    watch((False, 1), (True, 2))
    page.evaluate("sample => soundSend(sample)", sample)
    page.evaluate("new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))")
    expect(chart).to_be_hidden()
    expect(meter).to_be_hidden()
    expect(reset).to_be_hidden()
    expect(levels).to_be_focused()
    page.evaluate("soundSend({type:'visibility', visible:false})")
    watch((False, 2))
    page.evaluate("soundSend({type:'visibility', visible:true})")
    watch((True, 3))
    expect(tools.locator(".wp-level__waiting")).to_be_visible()
    levels.press("Space")
    watch((False, 3))
    levels.press("Space")
    watch((True, 4))
    page.locator('[data-destination="home"]').click()
    watch((False, 4))
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("web", type=Path, help="Directory containing the built index.html")
    web = parser.parse_args().web.resolve()
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width, theme, rtl in ((520, "dark", False), (375, "light", True), (900, "light", False)):
            precision(browser, web, width, theme, rtl)
        for width in (375, 520):
            playback(browser, web, width)
        browser.close()
    print("Sound precision, comparison, playback controls and monitor lifecycle passed.")
