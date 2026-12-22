"""Check Parity's production shell in muted Edge. Usage: python check-shell-ui.py path/to/web."""

from pathlib import Path
import runpy
import sys

from playwright.sync_api import expect, sync_playwright

helpers = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
host = helpers['MAIN_HOST'].replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    """const send = data => {
       if (data.type === 'init') window.shellInit = structuredClone(data);
       if (data.type === 'nowPlaying') window.shellPlayer = structuredClone(data.media);
       receive?.({data:structuredClone(data)});
    };
    window.shellSend = send;"""
).replace(
    "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
    """postMessage: command => {
        (window.shellCommands ||= []).push(command);
        queueMicrotask(() => onCommand(command));
    },"""
)


def check_shell(browser, web, width):
    page, errors = helpers["open_page"](browser, web, host, width=width)
    frame = page.locator(".wp-body")
    title = page.locator(".wp-titlebar__title")
    rail = page.locator(".wp-destinations")
    search_button = page.locator(".wp-title-search")
    search = page.get_by_role("combobox", name="Find a setting")
    selected = page.locator(".wp-find__option[aria-selected=true]")
    hint = page.locator(".wp-nav-hint")
    dest = lambda name: rail.locator(f'[data-destination="{name}"]')
    expect(dest("home")).to_be_visible()
    expect(search_button).to_have_attribute("aria-keyshortcuts", "Control+K")
    assert 28 <= search_button.bounding_box()["width"] <= 44, (width, "search must stay an icon button")
    assert not search_button.inner_text().strip()
    x = search_button.bounding_box()["x"]

    # Changing pages and moving between the compact and labelled layouts
    # mustn't move the search target or lose the current context.
    for name in ["audioMotion", "controls", "micSetup", "pulse", "windows", "home"]:
        dest(name).click()
        expect(frame).to_have_attribute("data-page", name)
        expect(dest(name)).to_have_attribute("aria-current", "page")
        assert abs(search_button.bounding_box()["x"] - x) < 1, (width, name)
        if width < 460 and name != "home":
            expect(title).to_be_visible()
            expect(title).to_have_text(dest(name).get_attribute("aria-label"))
        else:
            expect(title).to_be_hidden()
        if name != "home":
            expect(frame.get_by_role("heading", level=1)).to_have_count(1)
        assert rail.evaluate("node => node.scrollWidth <= node.clientWidth"), (width, name)
        assert page.locator(".wp-titlebar").evaluate("node => node.scrollWidth <= node.clientWidth"), (width, name)
    page.mouse.move(1, 1)
    dest("home").focus()
    page.keyboard.press("ArrowRight" if width < 460 else "ArrowDown")
    expect(dest("audioMotion")).to_be_focused()
    if width < 760:
        expect(hint).to_be_visible()
        expect(hint).to_contain_text("Ctrl 2")
        b = hint.bounding_box()
        assert b["x"] >= 0 and b["x"] + b["width"] <= width
        page.keyboard.press("Escape")
        expect(hint).to_be_hidden()
    else:
        expect(hint).to_be_hidden()
    page.keyboard.press("End")
    expect(dest("windows")).to_be_focused()
    page.keyboard.press("Enter")
    expect(frame).to_have_attribute("data-page", "windows")
    frame.evaluate("node => node.scrollTop=node.scrollHeight")
    expect(title).to_be_visible()
    expect(title).to_have_text("Settings")
    page.keyboard.press("Control+k")
    expect(search).to_be_focused()
    # Empty input can't silently switch mode. A second shortcut closes it.
    expect(selected).to_have_count(0)
    search.press("Enter")
    expect(search).to_be_focused()
    assert not page.evaluate("shellCommands.some(c=>c.type==='setListeningMode')")
    page.keyboard.press("Control+k")
    expect(search).to_be_hidden()
    page.keyboard.press("Control+k")
    search.fill("ear")
    expect(selected).to_contain_text("Ear detection")
    for noise in ("Heart rate", "Pulse", "Appearance"):
        expect(page.locator(".wp-find__option").filter(has_text=noise)).to_have_count(0)
    page.get_by_role("button", name="Clear search").click()
    expect(search).to_be_focused()
    expect(selected).to_have_count(0)
    search.press("ArrowDown")
    expect(selected).to_have_count(1)
    search.fill("settings")
    expect(selected.locator(".wp-find__name")).to_have_text("Settings")
    search.press("Enter")
    expect(frame).to_have_js_property("scrollTop", 0)
    page.keyboard.press("Control+k")
    search.fill("sound")
    expect(selected.locator(".wp-find__name")).to_have_text("Sound")
    search.press("Enter")
    expect(frame).to_have_attribute("data-page", "audioMotion")
    # Keyboard Back still works when the header is pinned.
    frame.evaluate("node=>node.scrollTop=node.scrollHeight")
    expect(page.locator(".wp-titlebar .wp-back")).to_be_visible()
    expect(frame.locator(".wp-content-back")).to_have_attribute("aria-hidden", "true")
    page.keyboard.press("Alt+ArrowLeft")
    expect(frame).to_have_attribute("data-page", "windows")
    page.keyboard.press("Control+k")
    search.fill("pause")
    expect(selected).to_have_attribute("data-command", "true")
    page.evaluate("shellSend({type:'nowPlaying',media:{...shellPlayer, trackId:'another'}})")
    expect(selected).to_have_count(0)
    search.press("Enter")
    expect(search).to_be_focused()
    assert not page.evaluate("shellCommands.some(c=>c.type==='mediaCommand')")
    search.press("Escape")
    page.keyboard.press("Control+1")
    expect(frame).to_have_attribute("data-page", "home")
    # The icon and shortcut both reach the same preference. This choice
    # belongs to Overview and must not silently edit the user's tray layout.
    search_button.click()
    search.fill("Now Playing on Overview")
    expect(selected.locator(".wp-find__name")).to_have_text("Now Playing on Overview")
    search.press("Enter")
    player_control = page.get_by_role("switch", name="Now Playing on Overview")
    expect(player_control).to_be_checked()
    player_control.click()
    assert page.evaluate("shellCommands.findLast(c=>c.type==='setOverviewPlayer').value") is False
    assert not page.evaluate("shellCommands.some(c=>c.type==='setQuickControls')")
    page.keyboard.press("Control+1")
    expect(frame).to_have_attribute("data-page", "home")
    expect(page.locator(".wp-overview-dashboard")).to_be_hidden()
    # Resizing cannot require the user to navigate away to see the heading.
    page.keyboard.press("Control+2")
    expect(frame).to_have_attribute("data-page", "audioMotion")
    # The rail restores the scrolled Sound position first. Repeat to return
    # to the page heading before testing the compact title breakpoint.
    page.keyboard.press("Control+2")
    expect(frame).to_have_js_property("scrollTop", 0)
    for size in (459, 460, 759, 760, 320):
        page.set_viewport_size({"width":size, "height":644})
        expect(dest("audioMotion")).to_have_attribute("aria-current", "page")
        if size < 460:
            expect(title).to_be_visible()
        else:
            expect(title).to_be_hidden()
        assert rail.evaluate("node => node.scrollWidth <= node.clientWidth"), size
    assert not errors, errors
    page.close()


def browse_settings(browser, web):
    page, errors = helpers["open_page"](browser, web, host, width=520)
    expect(page.locator('[data-destination="audioMotion"]')).to_be_visible()
    # Don't interact with the machine's actual clipboard or license viewer.
    page.evaluate("""Object.defineProperty(navigator, 'clipboard', {value:{
        writeText: async text => { window.testCopy = text; }
    }})""")
    rows = page.locator(".wp-find__option")
    listing = page.locator(".wp-find__results[data-catalog]")
    def browse():
        page.keyboard.press("Control+k")
        page.get_by_role("button", name="Browse all").click()
        expect(listing).to_be_visible()
        expect(listing.locator("[data-command]")).to_have_count(0)

    browse()
    names = rows.locator(".wp-find__name").all_text_contents()
    names = [name.replace("\xad", "") for name in names]
    assert len(names) == len(set(names)), names
    assert {"Playback levels", "Battery history", "Head gestures", "Personalized Volume",
            "About & legal", "Pulse options", "Apple Health history"}.issubset(names)
    assert listing.evaluate("e=>e.scrollWidth<=e.clientWidth")
    for i, name in enumerate(names):
        if i:
            browse()
        row = rows.nth(i)
        assert row.locator(".wp-find__name").text_content().replace("\xad", "") == name
        row.click()
        expect(listing).to_be_hidden()
        # Give a late host reply and two consecutive layouts a chance to
        # move the target. Focus should still be on-screen in the active pane.
        page.evaluate("new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(()=>done()))))")
        focus = page.evaluate("""() => {
          const el=document.activeElement, box=el.getBoundingClientRect();
          const pane=document.querySelector('.wp-body'), bounds=pane.getBoundingClientRect();
          return {visible:pane.contains(el) && el.checkVisibility() &&
                  box.top >= bounds.top-1 && box.top < bounds.bottom-20,
                  class:el.className, top:box.top, page:pane.dataset.page,
                  disclosure:el.localName==='summary' ? el.parentElement.open : null};
        }""")
        assert focus["visible"] and focus["disclosure"] is not False, (name, focus)
        if name == "About & legal":
            page.get_by_role("button", name="Copy version").click()
            copied = page.evaluate("window.testCopy")
            assert copied.startswith("Parity " + page.evaluate("shellInit.update.version"))
            assert "ParityBluetoothService · 0.33.0.0" in copied and "AirPods" not in copied
            expect(page.get_by_text("Parity is a modified version of WPods", exact=False)).to_be_visible()
            expect(page.get_by_text("Parity support", exact=True)).to_be_visible()
            page.get_by_role("button", name="Report a problem on GitHub").click()
            assert page.evaluate("shellCommands.at(-1)") == {"type":"openIssueForm"}
            for button, path in [("License", "license"), ("Third-party notices", "notices")]:
                page.get_by_role("button", name=button, exact=True).click()
                assert page.evaluate("shellCommands.at(-1)") == {"type":"openLegal","name":path}
    # Page entry can subscribe to data, but must never enable a setting,
    # start a recording, change playback or alter the Windows audio route.
    issued = page.evaluate("Array.from(new Set(shellCommands.map(c=>c.type)))")
    assert page.evaluate("shellCommands.filter(c=>c.type==='openIssueForm').length") == 1
    unexpected = [kind for kind in issued if not kind.startswith(("watch","read")) and kind not in ("ready","openLegal","openIssueForm")]
    assert not unexpected, unexpected
    assert not errors, errors
    page.close()
    print(f"{len(names)} catalog destinations checked without changing settings.")


def manual_update(browser, web):
    page, errors = helpers["open_page"](browser, web, host, width=320)
    expect(page.locator('[data-destination="home"]')).to_be_visible()
    page.locator('[data-destination="windows"]').click()
    page.locator(".wp-settings-footer").get_by_role("button", name="Updates", exact=True).click()
    expect(page.locator(".wp-about__updates")).to_be_visible()
    page.locator('[data-destination="home"]').click()
    page.keyboard.press("Control+k")
    page.get_by_role("combobox", name="Find a setting").fill("Updates")
    page.locator(".wp-find__option").filter(has=page.get_by_text("Updates", exact=True)).first.click()
    section = page.locator(".wp-about__updates")
    expect(section).to_be_visible()
    status = section.get_by_role("status")
    check = section.get_by_role("button", name="Check for updates")
    release = section.get_by_role("button", name="View on GitHub")
    channel = section.locator("select")
    def reply(state, **fields):
        page.evaluate("""fields => shellSend({type:'update', update:{...shellInit.update, ...fields}})""",
                      {"releaseState": state, "includePreviews": False, **fields})
    expect(check).to_be_enabled()
    expect(release).to_be_hidden()
    expect(channel).to_have_value("preview")
    assert not page.evaluate("shellCommands.some(c=>c.type==='checkUpdate')")
    channel.select_option("stable", force=True)
    assert page.evaluate("shellCommands.at(-1)") == {"type":"setReleasePreviews","value":False}
    reply("idle", serviceVersion="")
    expect(page.get_by_text("Service for this build", exact=True)).to_be_visible()
    expect(page.get_by_text("ParityBluetoothService", exact=True)).to_be_visible()
    reply("idle", serviceVersion="0.33.0.0")
    expect(page.get_by_text("ParityBluetoothService · 0.33.0.0", exact=True)).to_be_visible()
    expect(channel).to_have_value("stable")
    check.click()
    assert page.evaluate("shellCommands.at(-1).type") == "checkUpdate"
    reply("checking")
    expect(channel).to_be_disabled()
    expect(check).to_be_disabled()
    reply("failed")
    expect(check).to_be_enabled()
    expect(status).to_contain_text("GitHub")
    browse = section.get_by_role("button", name="Browse releases")
    browse.click()
    assert page.evaluate("shellCommands.at(-1)") == {"type": "openReleaseIndex"}
    check.click()
    assert page.evaluate("shellCommands.at(-1).type") == "checkUpdate"
    reply("checking")
    expect(browse).to_be_hidden()
    reply("empty")
    expect(status).to_contain_text("Include previews")
    expect(status).to_contain_text("No recent downloads")
    reply("ahead")
    expect(status).to_contain_text("Keep your installed version")
    expect(release).to_be_hidden()
    reply("current")
    expect(status).to_contain_text("No newer version")
    expect(release).to_be_hidden()
    reply("available", releaseVersion="0.99.0", releasePreview=True, releaseSummary="Improved stereo recovery.", includePreviews=True)
    expect(status).to_contain_text("0.99.0 preview")
    expect(status).to_contain_text("Improved stereo recovery.")
    expect(status).to_contain_text("Parity-0.99.0-Setup-x64.exe")
    expect(release).to_be_enabled()
    assert section.evaluate("e=>e.scrollWidth<=e.clientWidth+1")
    release.click()
    assert page.evaluate("shellCommands.at(-1).type") == "openReleaseNotes"
    channel.select_option("stable", force=True)
    reply("idle")
    expect(status).not_to_contain_text("0.99.0")
    expect(release).to_be_hidden()
    assert not page.evaluate("shellCommands.some(c=>['updateNow','setAutoUpdate'].includes(c.type))")
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    web = Path(sys.argv[1]).resolve()
    with sync_playwright() as pw:
        browser = pw.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width in (320, 520, 900):
            check_shell(browser, web, width)
        browse_settings(browser, web)
        manual_update(browser, web)
        browser.close()
    print("Shell passed responsive layouts, pinned navigation, keyboard controls and search command guards.")
