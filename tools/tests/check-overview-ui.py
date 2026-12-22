"""Exercise Overview's control handshake and seek preview with a simulated host."""

from pathlib import Path
import runpy
import sys

from playwright.sync_api import expect, sync_playwright


suite = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
host = suite["MAIN_HOST"].replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    "const send = window.inject = data => receive?.({ data: structuredClone(data) });",
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        (window.commands ||= []).push(command);
        if (command.type === 'readConnectionCheck') {
            queueMicrotask(() => inject({type:'connectionCheck', request:command.request, service:'running',
                serviceVersion:'', connected:false, knownEndpoints:true, playback:'Speakers'}));
            return;
        }
        queueMicrotask(() => onCommand(command));
    },""",
)


def overview(browser, web, width, motion):
    page, errors = suite["open_page"](browser, web, host, width=width, reduced=motion)
    hero = page.locator(".wp-hero")
    player = page.locator(".wp-now-playing")
    recovery = page.locator(".wp-recovery")
    spinner = hero.locator(".wp-status .wp-spinner")
    stage = hero.locator(".wp-hero__visual")
    poster = stage.locator(".wp-hero__art--poster")
    turn = stage.locator(".wp-connect-turn")
    lift = stage.locator("video.wp-connect-motion")
    expect(player).to_be_visible()
    page.evaluate("inject({type:'prefs', hideOverviewPlayer:true})")
    expect(player).to_be_hidden()
    page.evaluate("inject({type:'presentation', mode:'tray'})")
    expect(player).to_be_visible()
    page.evaluate("inject({type:'prefs', quickControls:49})")
    expect(player).to_be_hidden()
    page.evaluate("inject({type:'presentation', mode:'full'})")
    expect(player).to_be_hidden()
    page.evaluate("inject({type:'prefs', hideOverviewPlayer:false})")
    expect(player).to_be_visible()
    player.locator(".wp-now-playing__play").focus()

    # A Bluetooth link precedes the initial settings response. Only a live
    # check should show the spinner or keep the case rotating.
    page.evaluate("inject({type:'checking', ready:false, checking:true})")
    expect(spinner).to_be_visible()
    expect(player).to_be_hidden()
    expect(recovery).to_be_hidden()
    expect(hero.locator("button.wp-devswitch")).to_be_focused()
    if motion == "no-preference":
        expect(turn).to_be_visible()
    page.evaluate("inject({type:'checking', ready:false, checking:false})")
    expect(recovery).to_be_visible()
    expect(spinner).to_be_hidden()
    expect(hero.get_by_role("status")).to_have_text("AirPods controls couldn’t connect.")
    expect(poster).to_be_visible()
    expect(turn).to_be_hidden()
    expect(stage.locator("video.wp-connect-wait")).to_be_hidden()
    expect(page.locator(".wp-hero--controls")).to_have_count(0)
    expect(hero.get_by_role("button", name="Disconnect", exact=True)).to_be_visible()
    assert page.locator(".wp-body").evaluate("e => e.scrollWidth <= e.clientWidth")
    hero.locator("button.wp-devswitch").press("ArrowDown")
    expect(page.locator('[role="menuitemradio"][aria-checked="true"]')).to_contain_text("AirPods controls couldn’t connect.")
    page.keyboard.press("Escape")
    recovery.get_by_role("button", name="Bluetooth settings").click()
    recovery.get_by_role("button", name="Sound settings").click()
    assert page.evaluate("commands.some(c => c.type === 'openBluetoothSettings')")
    assert page.evaluate("commands.some(c => c.type === 'openSoundSettings')")
    assert not page.evaluate("commands.some(c => c.type === 'readConnectionCheck')")
    refresh = recovery.locator(".wp-check-refresh button")
    last_check = recovery.locator(".wp-check-refresh time")
    expect(refresh).to_be_disabled()
    recovery.get_by_text("Troubleshooting", exact=True).click()
    expect(last_check).to_contain_text("Last checked")
    expect(recovery.get_by_role("button", name="Check again")).to_be_enabled()
    assert page.evaluate("commands.filter(c => c.type === 'readConnectionCheck').length") == 1
    recovery.get_by_text("Troubleshooting", exact=True).click()
    expect(refresh).to_be_disabled()
    assert last_check.evaluate("el => el.hidden")
    recovery.get_by_text("Troubleshooting", exact=True).click()
    expect(last_check).to_be_visible()
    expect(refresh).to_be_enabled()
    assert page.evaluate("commands.filter(c => c.type === 'readConnectionCheck').length") == 2

    # An answer can still arrive after the check window or during the reveal.
    page.evaluate("inject({type:'checking', ready:true, checking:false})")
    expect(recovery).to_be_hidden()
    if motion == "no-preference":
        expect(lift).to_be_visible()
        page.evaluate("inject({type:'checking', ready:false, checking:false})")
        expect(recovery).to_be_visible()
        expect(lift).to_be_hidden()
        expect(poster).to_be_visible()
        expect(turn).to_be_hidden()
        page.evaluate("inject({type:'checking', ready:true, checking:false})")
        expect(lift).to_be_visible()
    expect(player).to_be_visible()
    expect(lift).to_be_hidden()
    expect(hero.locator(".wp-battery__art:visible")).to_have_count(3)

    # A hover is a preview. Only committing the position may change playback.
    slider = player.locator(".wp-media-time input")
    preview = player.locator(".wp-media-time__preview")
    expect(slider).to_be_enabled()
    box = slider.bounding_box()
    target = {"x": box["width"] * .6, "y": box["height"] / 2}
    slider.hover(position=target)
    expect(preview).to_be_visible()
    expect(preview).to_have_text("2:02")
    assert not page.evaluate("commands.some(c => c.type === 'seekMedia')")
    slider.click(position=target)
    expect(preview).to_be_hidden()
    assert page.evaluate("commands.filter(c => c.type === 'seekMedia').length") == 1
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Pass a generated web directory with the artwork catalog.")
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width, motion in ((375, "reduce"), (520, "no-preference"), (900, "reduce")):
            overview(browser, Path(sys.argv[1]).resolve(), width, motion)
    print("Overview passed controls recovery, delayed readiness, interrupted reveal and seek preview.")
