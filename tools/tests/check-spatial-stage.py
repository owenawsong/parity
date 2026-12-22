"""Exercise the Spatial Audio diagram with the packaged UI and simulated host."""

import argparse
import math
from pathlib import Path
import runpy
import time

from playwright.sync_api import expect, sync_playwright


helpers = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
# Keep the preview host's real setSpeakerAngle handler and echo. Supply a
# simulated playback session instead of returning to idle after each change.
host = helpers["MAIN_HOST"].replace(
    "type: 'spotifySpatial', id, source: spatialSource, mode: 'stereo', status, speakerAngle,",
    """type: 'spotifySpatial', id, source: spatialSource, mode: 'stereo', status,
       ...window.stageSession, speakerAngle,""",
).replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    """const send = data => receive?.({data: structuredClone(data)});
       window.stageCommands = [];
       window.stageMessage = send;
       window.reconnect = () => send({type:'state', state:{...state, connectionId:state.connectionId+1}});
       window.setStage = session => { window.stageSession = session; sendSpatial(); };""",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        stageCommands.push(command);
        queueMicrotask(() => onCommand(command));
    },""",
)


def exercise(browser, web, width, rtl):
    page, errors = helpers["open_page"](browser, web, host, width=width)
    if rtl:
        page.evaluate("document.documentElement.dir = 'rtl'")
    page.locator('[data-destination="audioMotion"]').click()
    room = page.locator(".wp-spatial-room")
    dial = room.locator(".wp-room__dial")
    dial.evaluate("""el => el.addEventListener('gotpointercapture', event => {
        window.stagePointer = event.pointerId;
    })""")
    setup = room.locator("details").filter(has=page.locator("#room-immersion-hint"))
    mouse = page.mouse

    def watch(device, visible):
        # IntersectionObserver and the host's message queue run asynchronously.
        deadline = time.monotonic() + 3
        while True:
            last = page.evaluate("stageCommands.findLast(c => c.type === 'watchSpotifyRoom')")
            if last and last["id"] == device and last["diagramVisible"] == visible:
                return
            assert time.monotonic() < deadline, (device, visible, last)
            page.wait_for_timeout(20)

    def commands():
        return page.evaluate("stageCommands.filter(c => c.type === 'setSpeakerAngle').map(c => c.value)")

    def handle(side):
        box = dial.locator(f".wp-room-speaker--{side} .wp-room-hit").bounding_box()
        assert min(box["width"], box["height"]) >= 32, box
        return box["x"] + box["width"] / 2, box["y"] + box["height"] / 2

    def check_spacing(angle):
        name = {20: "narrow", 30: "standard", 55: "wide"}[angle]
        expect(dial).to_have_attribute("aria-valuenow", str(angle * 2))
        expect(dial.locator(".wp-room-angle")).to_have_text(f"{angle * 2}°")
        expect(setup.locator(f'input[name="speakerSpacing"][value="{name}"]')).to_be_checked()
        bounds = dial.bounding_box()
        cx = bounds["x"] + bounds["width"] / 2
        cy = bounds["y"] + bounds["height"] / 2
        for side, sign in (("left", -1), ("right", 1)):
            x, y = handle(side)
            bearing = math.degrees(math.atan2(x - cx, cy - y))
            assert abs(bearing - sign * angle) < 1, (width, rtl, side, angle, bearing)

    def drag(side, distance, release=True):
        x, y = handle(side)
        mouse.move(x, y)
        mouse.down()
        mouse.move(x + distance, y, steps=12)
        if release:
            mouse.up()

    dial.scroll_into_view_if_needed()
    watch("pro", True)
    # Plain Stereo has no virtual front pair. Only an explicit preview may
    # edit spacing while the user is listening in Stereo.
    expect(dial).not_to_have_attribute("role", "slider")
    drag("right", -40)
    assert not commands()
    setup.locator("summary").click()
    expect(room.get_by_role("slider", name="Speaker spacing")).to_be_visible()
    setup.locator('input[value="wide"]').press("Space")
    check_spacing(55)
    setup.locator("summary").click()
    expect(dial).not_to_have_attribute("role", "slider")

    page.evaluate("setStage({mode:'tracked', status:'playing', routed:true})")
    expect(dial).to_have_attribute("role", "slider")
    dial.scroll_into_view_if_needed()
    drag("right", -52)
    check_spacing(20)
    drag("left", -52)
    check_spacing(55)
    assert commands() == [55, 30, 20, 30, 55], commands()
    for key, angle in (("Home", 20), ("ArrowRight", 30), ("End", 55), ("ArrowDown", 30)):
        dial.press(key)
        check_spacing(angle)

    drag("right", 45, release=False)
    check_spacing(55)
    page.keyboard.press("Escape")
    check_spacing(30)
    mouse.up()
    expect(dial).to_be_focused()

    # Host messages update the store immediately, but repaint is scheduled for
    # the next frame. Deliver a late input in the same JS turn as the handoff.
    drag("left", -2, release=False)
    before = commands()
    dial.evaluate("""el => {
        if (!el.hasPointerCapture(stagePointer)) throw Error('Missing drag');
        setStage({...stageSession, source:'spotify'});
        el.dispatchEvent(new PointerEvent('pointermove', {pointerId:stagePointer, clientX:0}));
        el.dispatchEvent(new KeyboardEvent('keydown', {key:'End'}));
    }""")
    expect(room.locator(".wp-room__output-caption")).to_contain_text("Spotify")
    mouse.move(0, 0)
    mouse.up()
    assert commands() == before
    assert set(before) == {20, 30, 55}
    check_spacing(30)

    # A new connection to the same device must not inherit an Escape restore,
    # even if the source and the selected listening mode stayed the same.
    drag("right", 45, release=False)
    check_spacing(55)
    before = commands()
    dial.evaluate("""el => {
        reconnect();
        el.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', cancelable:true}));
    }""")
    mouse.up()
    expect(dial).not_to_have_attribute("data-dragging", "")
    assert commands() == before
    check_spacing(55)

    drag("right", -2, release=False)
    dial.evaluate("""el => {
        if (!el.hasPointerCapture(stagePointer)) throw Error('Missing drag');
        stageMessage({type:'visibility', visible:false});
        el.dispatchEvent(new PointerEvent('pointermove', {pointerId:stagePointer, clientX:0}));
    }""")
    mouse.up()
    watch(None, False)
    assert commands() == before
    page.evaluate("stageMessage({type:'visibility', visible:true})")
    watch("pro", True)
    check_spacing(55)

    page.set_viewport_size({"width": width, "height": 260})
    page.locator(".wp-body").evaluate("el => el.scrollTop = 0")
    watch("pro", False)
    dial.scroll_into_view_if_needed()
    watch("pro", True)
    page.locator('[data-destination="home"]').click()
    watch(None, False)
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("web", type=Path, help="Directory containing the built index.html")
    args = parser.parse_args()
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width, rtl in ((520, False), (375, True)):
            exercise(browser, args.web.resolve(), width, rtl)
        browser.close()
    print("Spatial Audio spacing, profile handoff and visibility checks passed in LTR and RTL.")
