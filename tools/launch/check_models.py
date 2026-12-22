"""Verify the selected-pair browser simulation against the baked hosted preview.

Usage: python tools/launch/check_models.py .build/showcase/Preview
Uses a local HTTP server, Edge, and the actual sandboxed demo. No real Bluetooth,
microphone or audio endpoint is accessed, and external requests are blocked.
"""
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from urllib.parse import urlencode
import argparse

from playwright.sync_api import expect, sync_playwright


EAR = {"earDetection", "micSide"}
PRESS = {"pressSpeed", "holdDuration", "toneVolume"}
THIRD = EAR | PRESS
FOURTH = THIRD | {"personalizedVolume", "sleepDetection"}
ANC = FOURTH | {"listeningMode", "adaptive", "conversationAwareness", "oneBudAnc"}
PRO2 = ANC | {"allowOff", "hearingAid", "mediaAssist"}
MAX1 = {"earDetection", "singleBattery", "listeningMode"} | PRESS

# Independent expectations from Core/Models.cs and the shipped artwork paths.
MODELS = [
    ("pro3", "AirPods Pro 3", PRO2 | {"heartRate"}, True, "pro3"),
    ("pro2", "AirPods Pro 2", PRO2, True, "local-pro2"),
    ("pro1", "AirPods Pro 1", THIRD | {"listeningMode", "oneBudAnc"}, False, "local-pro1"),
    ("airpods5", "AirPods 5", ANC, True, "local-airpods5"),
    ("airpods4-anc", "AirPods 4 (ANC)", ANC, True, "local-airpods4-anc"),
    ("airpods4", "AirPods 4", FOURTH, True, "local-airpods4"),
    ("airpods3", "AirPods 3", THIRD, False, "local-airpods3"),
    ("airpods2", "AirPods 2", EAR, False, "local-airpods2"),
    ("airpods1", "AirPods 1", EAR, False, "local-airpods1"),
    ("max1", "AirPods Max 1", MAX1, False, "local-max-green"),
    ("max2", "AirPods Max 2", MAX1 | {
        "adaptive", "conversationAwareness", "personalizedVolume", "sleepDetection"
    }, True, "local-max-orange"),
]


class Static(SimpleHTTPRequestHandler):
    def copyfile(self, *args):
        try:
            super().copyfile(*args)
        except (ConnectionResetError, ConnectionAbortedError, BrokenPipeError):
            pass  # A new preview can close the previous decoder early.

    def log_message(self, *_args):
        pass


def open_demo(page, origin, params):
    page.goto(origin + "?" + urlencode(params) + "#experience")
    expect(page.locator("#screen.ready")).to_be_visible(timeout=20_000)
    frame = page.frames[1]
    assert frame.locator("html").get_attribute("data-theme") == "dark"
    return frame


def verify_pair(page, origin, definition, query=None, finish=None):
    model, name, caps, stereo_mic, art = definition
    params = {"model": model, "demo": "home"} if query is None else query
    if finish:
        params["finish"] = finish
    frame = open_demo(page, origin, params)
    if params.get("demo") == "tray":
        expect(frame.locator("html")).to_have_attribute("data-presentation", "tray")
        page.locator("[data-tab=home]").click()
        expect(frame.locator("html")).to_have_attribute("data-presentation", "full")
    expect(frame.locator('.wp-body')).to_have_attribute("data-page", "home")
    frame.evaluate("""async () => {
      const paint = () => new Promise(resolve => requestAnimationFrame(resolve));
      await paint(); await paint();
      const finite = document.getAnimations().filter(a =>
        Number.isFinite(a.effect?.getComputedTiming().endTime));
      await Promise.allSettled(finite.map(a => a.finished));
    }""")
    single = "singleBattery" in caps
    parts = ["max"] if single else ["left", "right", "case"]
    expected_batteries = {"max": "78%", "left": "78%", "right": "64%", "case": "92%"}

    def check_art():
        images = frame.locator(".wp-battery__art:visible")
        expect(images).to_have_count(len(parts))
        for part in parts:
            card = frame.locator(f".wp-battery[data-part='{part}']:visible")
            expect(card).to_have_count(1)
            expect(card.locator(".wp-battery__pct")).to_have_text(expected_batteries[part])
            image = card.locator("img.wp-battery__art")
            assert image.evaluate("(img) => img.complete && img.naturalWidth > 0"), (
                model, part, "art failed to decode"
            )
            filename = "headphone" if part == "max" else part
            assert image.get_attribute("src").endswith(f"/{art}-{filename}.webp"), (
                model, part, image.get_attribute("src")
            )

    check_art()
    modes = frame.locator("label.wp-seg__item:visible > input[name='nc']")
    expected_modes = set()
    if "listeningMode" in caps:
        expected_modes |= {"transparency", "noiseCancellation"}
        if "adaptive" in caps:
            expected_modes.add("adaptive")
        if "allowOff" not in caps:
            expected_modes.add("off")
    assert set(modes.evaluate_all("(items) => items.map(x => x.value)")) == expected_modes, model
    if expected_modes:
        expected_mode = "adaptive" if "adaptive" in caps else "transparency"
        expect(frame.locator(f"input[name='nc'][value='{expected_mode}']")).to_be_checked()
        # The selected model should also accept a supported UI command.
        frame.locator("label.wp-seg__item:visible:has(input[name='nc'][value='noiseCancellation'])").click()
        expect(frame.locator("input[name='nc'][value='noiseCancellation']")).to_be_checked()

    # The tray uses the same selected pair and artwork. This also verifies that
    # switching presentations doesn't rebuild the chosen-device host.
    page.locator("[data-tab=tray]").click()
    expect(frame.locator("html")).to_have_attribute("data-presentation", "tray")
    check_art()
    page.locator("[data-tab=home]").click()
    expect(frame.locator("html")).to_have_attribute("data-presentation", "full")

    # Read the host's public simulator protocol after all UI checks. Replacing
    # the message listener ends this fixture, so the next check loads a fresh page.
    initial = frame.evaluate("""async () => {
      const host = window.pairsidePreviewHost;
      return new Promise(resolve => {
        host.addEventListener('message', ({ data }) => {
          if (data.type === 'init') resolve(data);
        });
        host.postMessage({type: 'ready'});
      });
    }""")
    device = next(entry for entry in initial["devices"] if entry["id"] == initial["attached"])
    assert device["model"] == name, (model, device)
    assert set(device["caps"]) == caps, (model, device["caps"])
    assert device["stereoMicSupported"] is stereo_mic
    assert set(initial["state"]["caps"]) == caps
    assert (initial["state"]["onboardEq"] is not None) == (model == "pro3")
    assert len(initial["devices"]) == (2 if model == "pro3" else 1)
    if finish:
        assert initial["maxFinishes"]["pro"] == finish
    if expected_modes:
        assert initial["state"]["listeningMode"] == "noiseCancellation"
    if model != "pro3" and "adaptive" not in caps:
        # Even when a caller bypasses the hidden control, this simulation must
        # keep the model's supported listening mode.
        after = frame.evaluate("""async connectionId => {
          const host = window.pairsidePreviewHost;
          return new Promise(resolve => {
            host.addEventListener('message', ({ data }) => {
              if (data.type === 'init') resolve(data);
            });
            host.postMessage({type: 'setListeningMode', id: 'pro', connectionId, mode: 'adaptive'});
            host.postMessage({type: 'ready'});
          });
        }""", initial["state"]["connectionId"])
        assert after["state"]["listeningMode"] == initial["state"]["listeningMode"]
    print(f"PASS {model} {finish or ''} | batteries {parts} | listening {sorted(expected_modes)}")


def check_reconnect(page, origin, model, finish=None, *, expect_frames=False):
    """Require decoded frames from the selected pair during a demo reconnect."""
    params = {"model": model, "demo": "home"}
    if finish:
        params["finish"] = finish
    frame = open_demo(page, origin, params)
    art = "max-" + finish if finish else model
    # The standalone build creates Blob URLs inside the opaque sandbox.
    # Map each playing element back to its asset name before leaving Overview.
    frame.evaluate("""() => {
      window.shownClips = [];
      document.addEventListener('playing', e => {
        const v = e.target;
        if (!v.matches('.wp-hero__visual :is(video,canvas[data-phase])') || !v.videoHeight) return;
        const name = Object.keys(window.__art).find(k =>
          window.__art[k] === v.getAttribute('src') || v.currentSrc?.endsWith('/'+k));
        if (name) window.shownClips.push(name);
      }, true);
    }""")
    action = frame.locator('.wp-hero__actions button:visible')
    # The hero button moves between states. Wait until the action itself
    # settles so a transition doesn't carry it away during a pointer click.
    def press_action():
        action.evaluate("""async el => {
          const tick=()=>new Promise(r=>requestAnimationFrame(r));
          await tick(); await tick();
          const transitions=[el, el.parentElement, el.closest('.wp-hero')].filter(Boolean)
            .flatMap(node=>node.getAnimations()).filter(a=>Number.isFinite(a.effect.getComputedTiming().endTime));
          await Promise.allSettled(transitions.map(a=>a.finished));
        }""")
        action.click()
    expect(action).to_have_text("Disconnect")
    press_action()
    expect(action).to_have_text("Connect")
    press_action()
    expected = ["local-" + art + "-intro.webm"]
    if not model.startswith("max"):
        expected.append("local-" + art + "-success.webm")
    expect(action).to_have_text("Disconnect", timeout=9_000)
    shown = frame.evaluate("() => window.shownClips")
    assert set(expected).issubset(shown), (model, expected, shown)
    if expect_frames:
        assert frame.locator('.wp-hero__visual canvas[data-phase=intro]').count(), model
        if not model.startswith('max'):
            assert frame.locator('.wp-hero__visual canvas[data-phase=success]').count(), model
    expect(frame.locator(".wp-battery__art:visible")).to_have_count(1 if model.startswith("max") else 3)
    print("PASS reconnect", model, finish or "", shown, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("preview", type=Path, help="built preview directory or its web subdirectory")
    parser.add_argument("--engine", choices=["edge", "firefox", "webkit"], default="edge")
    parser.add_argument("--frames", action="store_true", help="Require the image sequence for reconnects")
    parser.add_argument("--motion-only", action="store_true", help="Only test the model-specific connection transitions")
    args = parser.parse_args()
    root = args.preview.resolve()
    if (root / "web" / "ui.js").is_file():
        root = root / "web"
    assert (root / "ui.js").is_file() and (root / "index.html").is_file(), root
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(Static, directory=str(root))) as server:
        Thread(target=server.serve_forever, daemon=True).start()
        origin = f"http://127.0.0.1:{server.server_port}/"
        with sync_playwright() as p:
            browser = (p.chromium.launch(channel="msedge", args=["--mute-audio", "--disable-background-networking"])
                       if args.engine == "edge" else getattr(p,args.engine).launch())
            context = browser.new_context(viewport={"width": 1440, "height": 1000})
            if args.frames:
                context.add_init_script("HTMLMediaElement.prototype.canPlayType=()=>''")
            context.route("**/*", lambda route: route.continue_() if route.request.url.startswith(origin)
                          else route.abort())
            page = context.new_page()
            errors = []
            page.on("pageerror", lambda error: errors.append(str(error)))
            if not args.motion_only:
                for model in MODELS:
                    finish = {"max1": "green", "max2": "orange"}.get(model[0])
                    verify_pair(page, origin, model, finish=finish)
                verify_pair(page, origin, MODELS[-2], query={"model": "max1", "demo": "tray"}, finish="green")
                # Existing links omit a model. Invalid selection should be harmless.
                verify_pair(page, origin, MODELS[0], query={"demo": "home"})
                verify_pair(page, origin, MODELS[0], query={"model": "invalid", "demo": "home"})
            for model in MODELS:
                check_reconnect(page, origin, model[0], {"max1": "green", "max2": "orange"}.get(model[0]),
                                expect_frames=args.frames)
            if (root.parent / "motion").is_dir():
                local = browser.new_context(viewport={"width": 1440, "height": 1000})
                if args.frames:
                    local.add_init_script("HTMLMediaElement.prototype.canPlayType=()=>''")
                local.route("https://**/*", lambda route: route.abort())
                tab = local.new_page()
                tab.on("pageerror", lambda error: errors.append(str(error)))
                source = (root.parent / "index.html").as_uri()
                check_reconnect(tab, source, "pro2", expect_frames=args.frames)
                check_reconnect(tab, source, "max1", "green", expect_frames=args.frames)
                local.close()
            assert not errors, errors
            browser.close()
        server.shutdown()


if __name__ == "__main__":
    main()
