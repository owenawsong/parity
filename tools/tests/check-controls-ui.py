"""Check the Controls and Keyboard shortcuts screens with a simulated host."""

import importlib.util
from pathlib import Path
import re
import sys

from playwright.sync_api import expect, sync_playwright


SPEC = importlib.util.spec_from_file_location(
    "packaged_ui", Path(__file__).with_name("check-packaged-ui.py")
)
packaged_ui = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(packaged_ui)

HOST = packaged_ui.MAIN_HOST.replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    """const send = (data) => {
      if (data.type === 'init') window.controlsInitial = structuredClone(data);
      receive?.({ data: structuredClone(data) });
    }; window.controlsFixture = send;""",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
      (window.controlsCommands ||= []).push(command);
      if (!['startHeadMotion', 'stopHeadMotion', 'alignHeadMotion'].includes(command.type))
        queueMicrotask(() => onCommand(command));
    },""",
)


def send(page, **message):
    page.evaluate("message => controlsFixture(message)", message)


def command(page, name):
    return page.evaluate("name => controlsCommands?.findLast(c => c.type === name)", name)


def controls(browser, web, width):
    page, errors = packaged_ui.open_page(browser, web, HOST, width=width)
    page.wait_for_function("controlsInitial?.state")
    page.locator('[data-destination="controls"]').click()
    stem = page.locator(".wp-gesture-cycle")
    transparency = stem.get_by_role("checkbox", name="Transparency", exact=True)
    adaptive = stem.get_by_role("checkbox", name="Adaptive", exact=True)
    expect(transparency).to_be_checked()
    expect(transparency).to_be_disabled()
    expect(stem.get_by_text("To swap modes, add one first.")).to_be_visible()
    adaptive.click()
    expect(transparency).to_be_enabled()
    expect(stem.get_by_text("Choose 2 or more modes.")).to_be_visible()
    before = page.evaluate("controlsCommands.filter(c => c.type === 'setStemModes').length")
    transparency.evaluate("(node, other) => { node.click(); other.click(); }", adaptive.element_handle())
    assert page.evaluate("controlsCommands.filter(c => c.type === 'setStemModes').length") == before + 1
    expect(adaptive).to_be_disabled()
    assert command(page, "setStemModes")["modes"] == ["noiseCancellation", "adaptive"]
    expect(page.get_by_role("slider", name="Tone volume")).to_be_visible()

    remote = page.locator(".wp-gesture-remote")
    toggle = remote.get_by_role("switch", name="Gesture shortcuts")
    shake = remote.get_by_role("combobox", name="Shake action")
    shake.select_option("previous")
    assert command(page, "setGestureBinding")["value"] == "previous"
    assert command(page, "startHeadMotion") is None
    expect(toggle).not_to_be_checked()
    expect(remote.get_by_text("Turn on to use these actions.")).to_be_visible()
    toggle.press("Space")
    assert command(page, "startHeadMotion")["name"] == "playback"

    motion = dict(type="headMotion", id="pro", status="ready", samples=20,
                  gesture=None, playback=True, count=0, pitch=0, yaw=0)
    send(page, **motion)
    expect(toggle).to_be_checked()
    practice = remote.get_by_role("button", name="Practice", exact=True)
    practice.press("Enter")
    assert command(page, "startHeadMotion").get("name") is None
    expect(toggle).to_be_disabled()
    expect(toggle).to_be_checked()
    expect(remote.get_by_text("Shortcuts pause while you practice.")).to_be_visible()

    send(page, **{**motion, "practicing": True, "status": "calibrating"})
    expect(remote.get_by_text("Look straight ahead and hold still for a moment.")).to_be_visible()
    send(page, **{**motion, "practicing": True, "pitch": 16})
    pad = remote.locator(".wp-motion-card__dot")
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, 0, -16)")
    expect(remote.locator(".wp-gesture-pad")).to_have_attribute("data-target", "nod")
    send(page, **{**motion, "practicing": True, "pitch": -14})
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, 0, 14)")
    send(page, **{**motion, "practicing": True, "yaw": -17})
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, -17, 0)")
    guide = {**motion, "practicing": True, "practiceId": 37}
    send(page, **guide)
    align = remote.get_by_role("button", name="Align motion")
    align.click()
    assert command(page, "alignHeadMotion") == dict(type="alignHeadMotion", id="pro", request=37, name="start")
    for step, label in [("center", "Look straight ahead"), ("lift", "Lift your chin"), ("return", "Look forward again")]:
        send(page, **{**guide, "alignment": step, "pitch": -14, "yaw": 9})
        expect(remote.get_by_text(label, exact=True)).to_be_visible()
        expect(remote.get_by_text("Target", exact=True)).to_be_visible()
        expect(pad).to_have_css("transform", f"matrix(1, 0, 0, 1, 0, {-24 if step == 'lift' else 0})")
        expect(toggle).to_be_disabled()
        assert remote.evaluate("n=>n.scrollWidth<=n.clientWidth")
    send(page, **{**guide, "alignment": "saved", "pitch": 16})
    expect(remote.get_by_text("Direction saved for these AirPods.")).to_be_visible()
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, 0, -16)")
    align.click()
    send(page, **{**guide, "alignment": "center"})
    remote.get_by_role("button", name="Cancel", exact=True).press("Enter")
    assert command(page, "alignHeadMotion")["name"] == "cancel"
    assert command(page, "stopHeadMotion") is None
    send(page, **guide)
    expect(remote.locator(".wp-practice-count")).to_have_text(["0", "0"])
    for count, gesture in [(1, "nod"), (1, None), (1, "nod"), (2, "shake"), (3, "shake")]:
        send(page, **{**motion, "practicing": True, "count": count, "gesture": gesture})
        page.wait_for_timeout(45)
    expect(remote.locator(".wp-practice-count")).to_have_text(["1", "2"])
    expect(remote.get_by_text("Both gestures recognized. Repeat them as often as you like.")).to_be_visible()
    remote.get_by_role("button", name="Stop practice", exact=True).press("Enter")
    assert command(page, "stopHeadMotion") is not None
    send(page, **motion)
    expect(toggle).to_be_checked()
    expect(practice).to_be_enabled()
    expect(pad).to_be_hidden()

    before = page.evaluate("controlsCommands.filter(c => c.type === 'startHeadMotion').length")
    practice.evaluate("node => { node.click(); node.click(); }")
    assert page.evaluate("controlsCommands.filter(c => c.type === 'startHeadMotion').length") == before + 1
    send(page, **{**motion, "playback": False, "practicing": False, "status": "noSignal"})
    expect(remote.get_by_text("No motion data arrived. Wear your AirPods and try again.")).to_be_visible()
    remote.get_by_role("combobox", name="Sensitivity").select_option("high")
    assert command(page, "setGestureSensitivity")["value"] == "high"

    initial = page.evaluate("controlsInitial")
    device = initial["devices"][0]
    send(page, **{**initial, "devices": [{**device, "conn": "notConnected"}],
                  "attached": None, "state": None})
    expect(practice).to_be_disabled()
    expect(adaptive).to_be_disabled()
    expect(page.get_by_text("Connect your AirPods to change their controls.")).to_be_visible()
    assert page.locator(".wp-body").evaluate("node => node.scrollWidth <= node.clientWidth"), width
    assert not errors, errors
    page.close()


def practice_navigation_race(browser, web):
    """One Stop resumes armed shortcuts, a second would turn them off."""
    page, errors = packaged_ui.open_page(browser, web, HOST)
    controls_nav = page.locator('[data-destination="controls"]')
    overview_nav = page.locator('[data-destination="home"]')
    body = page.locator(".wp-body")
    controls_nav.click()
    remote = page.locator(".wp-gesture-remote")
    toggle = remote.get_by_role("switch", name="Gesture shortcuts")
    practice = remote.get_by_role("button", name="Practice", exact=True)
    stop = remote.get_by_role("button", name="Stop practice", exact=True)
    toggle.click()
    motion = dict(type="headMotion", id="pro", status="ready", samples=20,
                  gesture=None, playback=True, practicing=False, count=0, pitch=0, yaw=0)
    send(page, **motion)
    expect(toggle).to_be_checked()
    practice.click()
    send(page, **{**motion, "practicing": True})
    expect(stop).to_be_visible()
    stop.click()
    overview_nav.click()
    expect(body).to_have_attribute("data-page", "home")
    assert page.evaluate("controlsCommands.filter(c => c.type === 'stopHeadMotion').length") == 1

    # Re-enter and leave while the last report still describes practice.
    send(page, **{**motion, "practicing": True})
    controls_nav.click()
    expect(stop).to_have_attribute("aria-disabled", "true")
    overview_nav.click()
    expect(body).to_have_attribute("data-page", "home")
    assert page.evaluate("controlsCommands.filter(c => c.type === 'stopHeadMotion').length") == 1
    send(page, **motion)
    controls_nav.click()
    expect(toggle).to_be_checked()
    expect(toggle).to_be_enabled()
    expect(practice).to_be_enabled()

    # Navigation also stops a pending Start, even if an older playback report
    # reaches the page first. Commands must still arrive in Start/Stop order.
    practice.click()
    send(page, **motion)
    expect(stop).to_be_visible()
    overview_nav.click()
    expect(body).to_have_attribute("data-page", "home")
    assert page.evaluate(
        "controlsCommands.filter(c => ['startHeadMotion','stopHeadMotion'].includes(c.type)).slice(-2).map(c => c.type)"
    ) == ["startHeadMotion", "stopHeadMotion"]
    assert page.evaluate("controlsCommands.filter(c => c.type === 'stopHeadMotion').length") == 2
    send(page, **{**motion, "practicing": True})
    send(page, **motion)
    controls_nav.click()
    expect(toggle).to_be_checked()
    expect(toggle).to_be_enabled()
    expect(practice).to_be_enabled()
    overview_nav.click()
    expect(body).to_have_attribute("data-page", "home")
    assert page.evaluate("controlsCommands.filter(c => c.type === 'stopHeadMotion').length") == 2
    assert not errors, errors
    page.close()


def hotkeys(browser, web):
    page, errors = packaged_ui.open_page(browser, web, HOST, width=375)
    page.locator('[data-destination="controls"]').click()
    page.get_by_role("button", name=re.compile("Keyboard shortcuts")).click()
    field = page.locator('[aria-describedby="hk-connection.on-msg"]')
    field.press("Enter")
    expect(field).to_have_attribute("aria-pressed", "true")
    assert command(page, "recordHotkey")["value"] is True
    field.press("A")
    expect(page.get_by_text("Add Ctrl, Alt or the Windows key", exact=False)).to_be_visible()
    assert command(page, "setHotkey") is None
    field.press("Escape")
    expect(field).to_have_attribute("aria-pressed", "false")
    assert command(page, "recordHotkey")["value"] is False
    field.click()
    field.press("Control+Alt+K")
    expect(field).to_have_attribute("aria-label", "Connection: Connect: Ctrl + Alt + K")
    assert command(page, "setHotkey")["value"] == {"mods": 3, "vk": 75}

    send(page, type="hotkeys", hotkeys={"sounds": True, "items": [
        {"action": "connection.on", "vk": 75, "mods": 3, "char": None,
         "status": "taken", "with": []}
    ]})
    expect(page.get_by_text("Windows or another app already uses this hotkey. Pick another one.")).to_be_visible()
    page.get_by_role("button", name=re.compile("Assigned 1")).click()
    expect(page.locator(".wp-hk:visible")).to_have_count(1)
    search = page.get_by_role("searchbox", name="Search shortcuts")
    search.fill("unrelated")
    expect(page.get_by_text("No matching shortcuts.")).to_be_visible()
    page.get_by_role("button", name="Show all shortcuts").click()
    field.click()
    field.press("Delete")
    expect(field).to_have_attribute("aria-label", "Connection: Connect: No hotkey")
    assert command(page, "setHotkey")["value"] is None
    assert page.locator(".wp-body").evaluate("node => node.scrollWidth <= node.clientWidth")
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Pass a path to the generated web directory.")
    web = Path(sys.argv[1]).resolve()
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width in (375, 520, 900):
            controls(browser, web, width)
        practice_navigation_race(browser, web)
        hotkeys(browser, web)
    print("Controls UI passed stem constraints, gesture practice and shortcut recording.")
