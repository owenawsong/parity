"""Exercise welcome and device recognition against a supplied, isolated Parity web build."""
from pathlib import Path
import runpy
import sys

from playwright.sync_api import expect, sync_playwright


def open_first_run(browser, web, suite, width, height):
    host = suite["MAIN_HOST"].replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
          if (data.type === 'init') {
            window.demo = structuredClone(data);
            data = {...data, devices: [], selected: null, attached: null, state: null, firstRun: true, startup: false};
          }
          receive?.({data: structuredClone(data)});
        }; window.deliver = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          (window.commands ||= []).push(command);
          queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = suite["open_page"](browser, web, host, width=width)
    page.set_viewport_size({"width": width, "height": height})
    return page, errors


def verify(browser, web, suite, width, height):
    page, errors = open_first_run(browser, web, suite, width, height)
    body = page.locator(".wp-body")
    welcome = page.locator(".wp-welcome")
    art = welcome.locator(".wp-welcome__product")
    switch = welcome.get_by_role("switch", name="Start with Windows")
    terms = welcome.get_by_role("button", name="Read the full terms")
    committed = "() => commands.filter(c => ['setStartup','getStarted'].includes(c.type))"

    def fit(count):
        images = art.locator("img")
        expect(images).to_have_count(count)
        images.evaluate_all("images => Promise.all(images.map(image => image.decode()))")
        expect(art.locator("svg, video")).to_have_count(0)
        assert body.evaluate("el => el.scrollHeight <= el.clientHeight + 1 && el.scrollWidth <= el.clientWidth + 1"), width
        fitted = page.evaluate("commands.filter(c => c.type === 'fitHeight').at(-1)?.height")
        assert fitted and 250 <= fitted <= height + 1, (width, height, fitted)

    expect(switch).not_to_be_checked()
    fit(1)
    switch.press("Space")
    expect(switch).to_be_checked()
    terms.press("Enter")
    expect(welcome).not_to_be_visible()
    assert page.evaluate(committed) == []
    page.keyboard.press("Alt+ArrowLeft")
    expect(terms).to_be_focused()
    expect(switch).to_be_checked()
    page.evaluate("deliver({type:'adapter',unsupported:false,desktopOnly:true})")
    expect(welcome).to_contain_text("Connect through Windows Bluetooth.")
    fit(1)
    page.evaluate("deliver({type:'adapter',unsupported:false,desktopOnly:false})")
    page.evaluate("deliver({type:'devices', devices:[demo.devices[1]],attached:null})")
    expect(welcome).to_contain_text("AirPods Max")
    expect(welcome).to_contain_text("Paired in Windows")
    fit(1)
    assert "max" in art.locator("img").get_attribute("src")
    page.evaluate("""deliver({type:'devices', attached:null, devices:[
        {...demo.devices[0], name:'A very long custom name '.repeat(12), model:'AirPods 2', art:'airpods', conn:'notConnected'}
    ]})""")
    fit(2)
    name = welcome.locator(".wp-welcome__description strong")
    # The wrapping engine may insert discretionary hyphens in visible text.
    assert name.get_attribute("title") == "A very long custom name " * 12
    assert name.text_content().replace("\xad", "") == name.get_attribute("title")
    assert art.locator("img").evaluate_all("imgs => imgs.every(img => img.src.includes('airpods2-'))")
    assert page.evaluate(committed) == []
    welcome.get_by_role("button", name="Agree and open Overview").press("Enter")
    expect(body).to_have_attribute("data-page", "home")
    expect(body).to_be_focused()
    assert page.evaluate(committed) == [{"type": "setStartup", "value": True}, {"type": "getStarted"}]
    assert not errors, errors
    page.close()


def verify_pairing(browser, web, suite, width, height):
    page, errors = open_first_run(browser, web, suite, width, height)
    body = page.locator(".wp-body")
    page.get_by_role("button", name="Agree and get started").press("Enter")
    heading = page.get_by_role("heading", name="Pair your AirPods")
    expect(heading).to_be_focused()
    expect(body).to_have_attribute("data-page", "empty")
    assert body.evaluate("el => el.scrollWidth <= el.clientWidth + 1"), width

    guide = page.locator(".wp-pair-card")
    chooser = guide.get_by_role("group", name="Pairing control")
    front = chooser.get_by_role("radio", name="Front tap")
    rear = chooser.get_by_role("radio", name="Rear button")
    max_model = chooser.get_by_role("radio", name="AirPods Max")
    page.keyboard.press("Tab")
    expect(front).to_be_focused()
    expect(front).to_be_checked()
    assert front.evaluate("radio => getComputedStyle(radio.nextElementSibling).outlineStyle") == "solid"
    for radio, instruction, model_art in [
        (rear, "Hold the button on the back", "pro2-rear"),
        (max_model, "Hold the listening mode button", "max2-angle"),
    ]:
        page.keyboard.press("ArrowRight")
        expect(radio).to_be_focused()
        expect(radio).to_be_checked()
        expect(guide.get_by_role("list")).to_have_count(1)
        expect(guide.get_by_role("list")).to_contain_text(instruction)
        art = guide.locator(".wp-pair-art img:visible")
        expect(art).to_have_count(1)
        assert model_art in art.get_attribute("src")
        art.evaluate("image => image.decode()")

    add = guide.get_by_role("button", name="Pair in Windows")
    reminder = guide.get_by_role("status")
    expect(reminder).to_be_empty()
    page.keyboard.press("Tab")
    expect(add).to_be_focused()
    page.keyboard.press("Enter")
    expect(add).to_be_focused()
    expect(reminder.locator("p")).to_have_text([
        "After pairing in Windows, return here to finish connecting.",
        "If your AirPods don’t appear, bring them close to this PC and put them in pairing mode again.",
    ])
    assert page.evaluate("commands.filter(c => c.type === 'openAddDevice')") == [{"type": "openAddDevice"}]

    diagnostics = page.get_by_role("button", name="Troubleshooting", exact=True)
    diagnostics.press("Enter")
    expect(body).to_have_attribute("data-page", "advanced")
    page.keyboard.press("Alt+ArrowLeft")
    expect(diagnostics).to_be_focused()
    expect(max_model).to_be_checked()
    page.evaluate("deliver({type:'devices', devices:[{...demo.devices[0], conn:'notConnected'}], attached:null})")
    expect(body).to_have_attribute("data-page", "home")
    expect(body).to_be_focused()
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    suite = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
    web = Path(sys.argv[1]).resolve()
    with sync_playwright() as runner:
        browser = runner.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width, height in [(320, 360), (365, 472), (470, 580), (520, 644), (820, 480)]:
            verify(browser, web, suite, width, height)
            print(f"{width} x {height} welcome passed artwork, sizing, keyboard flow and deferred startup choice.")
        for width, height in [(320, 360), (365, 472), (820, 480)]:
            verify_pairing(browser, web, suite, width, height)
            print(f"{width} x {height} pairing passed focus, model guidance, Windows handoff and Back navigation.")
        browser.close()
