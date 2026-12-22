"""Verify the persistent input mixer using the packaged UI's simulated host."""

import importlib.util
from pathlib import Path
import sys

from playwright.sync_api import expect, sync_playwright


SPEC = importlib.util.spec_from_file_location("packaged_ui", Path(__file__).with_name("check-packaged-ui.py"))
packaged_ui = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(packaged_ui)

HOST = packaged_ui.MAIN_HOST.replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    "const send = data => receive?.({data: structuredClone(data)}); window.mixerFixture = send;",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        (window.mixerCommands ||= []).push(command);
        queueMicrotask(() => onCommand(command));
    },""",
)


def device(key, name, on, volume, flow="input", state="active"):
    return dict(id=key, name=name, on=on, volume=volume, flow=flow, state=state)


DEVICES = [
    device("cam", "USB webcam", False, 42),
    device("mic", "Microphone array", True, 34),
    device("line", "Line in", True, 63, state="unplugged"),
    device("desk", "Desk microphone", False, 80, state="disabled"),
    device("speakers", "Speakers (Realtek Audio)", True, 26, flow="output"),
    device("display", "External display", False, 56, flow="output"),
    device("phone", "Handset", False, 33, state="notPresent"),
]


def check_mixer(browser, web, width, theme):
    host = HOST.replace("theme: 'dark'", "theme: 'light'") if theme == "light" else HOST
    page, errors = packaged_ui.open_page(browser, web, host, width=width)
    if theme == "forced":
        page.emulate_media(forced_colors="active")

    def snapshot(devices=DEVICES, enabled=False):
        mixer = dict(devices=devices, enabled=enabled, hideDisconnected=True, hideDisabled=True)
        page.evaluate("mixer => mixerFixture({type:'mixer', mixer})", mixer)

    def commands():
        return page.evaluate("mixerCommands.filter(c => /Mixer|ListenMonitor|recordMicCheck/.test(c.type))")

    page.locator("[data-destination=windows]").click()
    page.get_by_role("button", name="Advanced settings").click()
    page.get_by_role("button", name="Input mixer").click()
    panel = page.locator(".wp-input-mixer")
    expect(panel.get_by_role("button", name="Open sound settings")).to_be_visible()
    master = panel.get_by_role("switch", name="Play mix on AirPods Pro")
    snapshot(enabled=True)
    expect(master).to_be_checked()
    expect(panel.get_by_role("checkbox")).to_have_count(5)
    expect(panel.get_by_role("slider")).to_have_count(3)
    expect(panel.get_by_role("checkbox", name="Line in")).to_be_checked()
    snapshot()
    expect(master).not_to_be_checked()
    assert commands() == []

    camera = panel.get_by_role("checkbox", name="USB webcam")
    camera.click()
    master.press("Space")
    camera.click()
    assert commands() == [
        dict(type="setMixerSource", id="cam", value=True),
        dict(type="setMixerEnabled", value=True),
        dict(type="setMixerSource", id="cam", value=False),
    ]

    # The source identity, keyboard focus and in-progress value survive a
    # device reorder even when Windows still reports the previous saved level.
    level = panel.get_by_role("slider", name="Microphone array volume")
    level.focus()
    snapshot([DEVICES[1], DEVICES[0], *DEVICES[2:]])
    expect(master).not_to_be_checked()
    expect(level).to_be_focused()
    expect(level).to_have_value("34")
    level.press("ArrowRight")
    assert commands()[-2:] == [
        dict(type="previewMixerVolume", id="mic", value=35),
        dict(type="setMixerVolume", id="mic", value=35),
    ]
    level.scroll_into_view_if_needed()
    bounds = level.bounding_box()
    y = bounds["y"] + bounds["height"] / 2
    page.mouse.move(bounds["x"] + bounds["width"] * .35, y)
    page.mouse.down()
    page.mouse.move(bounds["x"] + bounds["width"] * .57, y)
    held = int(level.input_value())
    assert held > 50
    assert commands()[-1] == dict(type="previewMixerVolume", id="mic", value=held)
    snapshot(enabled=True)
    expect(master).to_be_checked()
    expect(level).to_have_value(str(held))
    page.mouse.up()
    assert commands()[-1] == dict(type="setMixerVolume", id="mic", value=held)

    count = len(commands())
    panel.locator("summary").click()
    panel.get_by_role("switch", name="Show disconnected devices").press("Space")
    panel.get_by_role("switch", name="Show disabled devices").press("Space")
    expect(panel.get_by_role("checkbox")).to_have_count(7)
    assert commands()[count:] == [
        dict(type="setMixerFilter", name="disconnected", value=True),
        dict(type="setMixerFilter", name="disabled", value=True),
    ]
    count = len(commands())
    snapshot([DEVICES[3], DEVICES[-1]])
    expect(panel.get_by_role("checkbox")).to_have_count(0)
    expect(panel.get_by_text("No devices are visible.", exact=False)).to_be_visible()
    snapshot([device("x", "Display " + "X" * 130, True, 100, flow="output", state="disabled")])
    expect(panel.get_by_role("checkbox")).to_have_count(1)
    assert panel.evaluate("el => el.scrollWidth <= el.clientWidth")
    page.evaluate("mixerFixture({type:'devices',devices:[],attached:null})")
    snapshot()
    expect(panel.get_by_text("Connect your AirPods to hear the mix.")).to_be_visible()
    assert len(commands()) == count
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Pass a path to the generated web directory.")
    web = Path(sys.argv[1]).resolve()
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for theme in ("dark", "light"):
            for width in (375, 520, 900):
                check_mixer(browser, web, width, theme)
        check_mixer(browser, web, 375, "forced")
    print("Input mixer passed selection, device refresh, volume, filter and layout checks.")
