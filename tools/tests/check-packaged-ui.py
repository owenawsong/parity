"""Exercise the UI extracted from Parity Setup using a simulated Bluetooth host."""

import hashlib
import json
from pathlib import Path
import re
import sys
import time
from urllib.parse import unquote, urlsplit
from zipfile import ZipFile

if "--media-only" not in sys.argv:
    from playwright.sync_api import expect, sync_playwright


ROOT = Path(__file__).resolve().parents[2]
ORIGIN = "https://app.pairside"
LOCALE = json.loads((ROOT / "src/WPods/locales/en-US.json").read_text(encoding="utf-8"))
MAIN_HOST = (ROOT / "ui/preview/host.js").read_text(encoding="utf-8")
POPUP_HOST = (ROOT / "ui/preview/popup-host.js").read_text(encoding="utf-8")
OFF = ("transparency", "off", "noiseCancellation")
ADAPTIVE = ("transparency", "adaptive", "noiseCancellation")
ADAPTIVE_OFF = ("transparency", "off", "adaptive", "noiseCancellation")
MODELS = (
    ("AirPods 1", "airpods", ()),
    ("AirPods 2", "airpods", ()),
    ("AirPods 3", "airpods3", ()),
    ("AirPods 4", "airpods4", ()),
    ("AirPods 4 (ANC)", "airpods4", ADAPTIVE_OFF),
    ("AirPods 5", "airpods4", ADAPTIVE_OFF),
    ("AirPods Pro 1", "pro", OFF),
    ("AirPods Pro 2", "pro", ADAPTIVE),
    ("AirPods Pro 3", "pro", ADAPTIVE),
    ("AirPods Max 1", "max", OFF),
    ("AirPods Max 2", "max", ADAPTIVE_OFF),
)


def verify_artwork(web, pack):
    with ZipFile(pack) as archive:
        manifest = json.loads(archive.read("manifest.json"))
        media = {name for name in archive.namelist() if name != "manifest.json"}
        for model, art, _ in MODELS:
            parts = ("headphone",) if art == "max" else ("left", "right", "case")
            assert all(manifest["hardware"][model][part] in media for part in parts), model
            assert manifest["popups"][model]["standard"]["video"] in media, model
        for file in media:
            with (web / file).open("rb") as installed, archive.open(file) as original:
                assert hashlib.file_digest(installed, "sha256").digest() == hashlib.file_digest(original, "sha256").digest(), file
    print(f"Setup bundled {len(media)} files matching the Owner Preview artwork pack byte for byte.")
    return manifest


def packaged_artwork(stage):
    inventory = json.loads((stage / "parity-installed.json").read_text(encoding="utf-8-sig"))
    files = {entry["path"].replace("\\", "/"): entry["sha256"].lower() for entry in inventory["files"]}
    expected = set()

    def media(filename):
        key = f"web/{filename}"
        expected.add(key)
        assert (stage / key).stat().st_size, f"Empty bundled artwork: {key}"
        assert key in files, f"Missing bundled artwork in package manifest: {key}"
        with (stage / key).open("rb") as asset:
            assert hashlib.file_digest(asset, "sha256").hexdigest() == files[key], f"Bundled artwork hash mismatch: {key}"
        return filename

    hardware, popups, waiting = {}, {}, {}
    for model, art, _ in MODELS:
        identifier = model.lower().replace("airpods pro ", "pro").replace("airpods max ", "max").replace(" (anc)", "-anc").replace(" ", "")
        prefix = "pro3" if model == "AirPods Pro 3" else f"local-{identifier}"
        parts = ("headphone",) if art == "max" else ("left", "right", "case")
        hardware[model] = {part: media(f"{prefix}-{part}.webp") for part in parts}
        popup = "pro3-popup" if model == "AirPods Pro 3" else f"{identifier}-standard"
        popups[model] = {"standard": {"video": media(f"{popup}.webm"), "poster": media(f"{popup}.webp")}}
        if art != "max" and model != "AirPods 1":
            case = "pro3-case-charging" if prefix == "pro3" else f"{prefix}-caseCharging"
            charge = "pro3-popup-charging" if prefix == "pro3" else f"{identifier}-charging"
            hardware[model]["caseCharging"] = media(f"{case}.webp")
            popups[model]["charging"] = {"video": media(f"{charge}.webm"), "poster": media(f"{charge}.webp")}
        waiting[model] = {"intro": media(f"local-{identifier}-intro.webm"),
                          "poster": media(f"local-{identifier}-poster.webp"),
                          "loop": media(f"local-{identifier}-loop.webm")}
        if art != "max":
            media(f"local-{identifier}-success.webm")
    for finish in ("blue", "green", "midnight", "orange", "pink", "purple", "sky-blue", "space-gray"):
        for suffix in ("headphone.webp", "poster.webp", "intro.webm", "loop.webm"):
            media(f"local-max-{finish}-{suffix}")
        for extension in ("webm", "webp"):
            media(f"max-{finish}-standard.{extension}")
    # The only other images are esbuild's hashed imports of the pairing guide.
    for key in files:
        if not key.startswith("web/") or not key.lower().endswith((".webp", ".webm")) or key in expected:
            continue
        guide = re.fullmatch(r"web/([a-z0-9-]+)-[A-Z0-9]{8}\.webp", key)
        assert guide, f"Unexpected device artwork: {key}"
        source = ROOT / "ui/src/assets/guide" / f"{guide[1]}.webp"
        assert source.is_file() and (stage / key).read_bytes() == source.read_bytes(), f"Unknown guide image: {key}"
    print(f"Verified {len(expected)} catalog files, including charging variants and Max finishes.")
    return {"hardware": hardware, "waiting": waiting, "popups": popups}


def art_files(hardware, model, parts):
    return [hardware[model][part] for part in parts]


def open_page(browser, web, host, filename="index.html", width=520, reduced="reduce", scale=1, height=644):
    page = browser.new_page(viewport={"width": width, "height": height}, reduced_motion=reduced, device_scale_factor=scale)
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))

    def serve(route):
        path = web / unquote(urlsplit(route.request.url).path.lstrip("/"))
        if path.is_file() and path.is_relative_to(web):
            route.fulfill(path=path)
        else:
            errors.append(f"Missing packaged resource {path.name}")
            route.abort()

    page.route(f"{ORIGIN}/**", serve)
    page.add_init_script(script=f"const previewLocales = {json.dumps({'en-US': LOCALE})};\n{host}")
    page.goto(f"{ORIGIN}/{filename}")
    return page, errors


def expect_images(images, expected_files):
    expect(images).to_have_count(len(expected_files))
    for index, name in enumerate(expected_files):
        expect(images.nth(index)).to_have_attribute("src", re.compile(rf"(?:^|/){re.escape(name)}$"))
    images.evaluate_all("images => Promise.all(images.map(image => image.decode()))")


def overview(browser, web, hardware):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send;""",
    )
    page, errors = open_page(browser, web, host)
    page.wait_for_function("window.initialSnapshot?.state")
    initial = page.evaluate("initialSnapshot")

    def send(snapshot):
        page.evaluate("snapshot => window.fixture(snapshot)", snapshot)

    send({**initial, "devices": [], "state": None})
    expect(page.get_by_role("heading", name="Pair your AirPods")).to_be_visible()
    expect(page.get_by_role("button", name="Pair in Windows")).to_be_visible()
    base = initial["devices"][0]
    send({**initial, "devices": [{**base, "conn": "notConnected"}], "state": None, "attached": None, "desktopOnly": True})
    expect(page.get_by_text("Choose your AirPods as the output in Windows Sound settings.")).to_be_visible()
    expect(page.get_by_role("button", name="Open Sound settings", exact=True)).to_be_visible()
    expect(page.get_by_role("button", name="Connect", exact=True)).to_be_hidden()
    for model, art, modes in MODELS:
        parts = ("headphone",) if art == "max" else ("left", "right", "case")
        batteries = dict.fromkeys(("left", "right", "case", "headphone"))
        batteries.update({part: {"pct": 70 + i, "charging": False} for i, part in enumerate(parts)})
        caps = (["listeningMode"] if modes else []) + (["adaptive"] if "adaptive" in modes else [])
        caps += (["singleBattery"] if art == "max" else []) + (["allowOff"] if modes == ADAPTIVE else [])
        if art != "max":
            caps.append("micSide")
        tracking = model in ("AirPods Pro 3", "AirPods Max 2")
        if tracking:
            caps.append("sleepDetection")
        device = {**base, "name": model, "model": model, "art": art, "caps": caps, "batteries": batteries,
                  "conn": "connected", "stereoMicSupported": model not in ("AirPods Pro 1", "AirPods Max 1"),
                  "saved": {**base["saved"], "allowOff": False, "listeningMode": "transparency"}}
        state = {**initial["state"], "caps": caps, "listeningMode": "transparency", "allowOff": False,
                 "ready": True, "checking": False, "battery": batteries}
        send({**initial, "devices": [device], "state": state})
        hero = page.locator(".wp-hero--controls")
        expect(hero).to_be_visible()
        expect_images(hero.locator("img.wp-battery__art:visible"), art_files(hardware, model, parts))
        labels = page.locator(".wp-home__listening:visible label:visible input[name=nc]")
        actual = labels.evaluate_all("fields => fields.map(field => field.value)")
        assert tuple(actual) == modes, (model, actual, modes)
        if art != "max":
            case = hero.locator('[data-part="case"]:visible')
            expect(case).to_be_visible()
            expect(case.locator(".wp-battery__pct")).to_have_text("72%")
        if modes == ADAPTIVE:
            send({"type": "settings", "settings": {"allowOff": True}})
            expect(page.locator("label:visible:has(input[name=nc][value=off])")).to_be_visible()
        if model in ("AirPods Pro 1", "AirPods Pro 3", "AirPods Max 1"):
            check_model_pages(page, tracking=tracking, mic_side=art != "max")
        send({**initial, "devices": [{**device, "conn": "notConnected"}], "state": None, "attached": None})
        offline = page.locator(".wp-hero--offline")
        expect(offline.get_by_role("button", name="Connect", exact=True)).to_be_visible()
        expect(page.locator(".wp-recovery")).to_be_hidden()
        if art == "max":
            expect_images(offline.locator(".wp-offline-poster img:visible"), art_files(hardware, model, parts))
        else:
            expect_images(offline.locator(".wp-offline-buds img:visible"), art_files(hardware, model, ("left", "right")))
        expect(page.locator(".wp-overview-dashboard")).to_be_hidden()
        expect(page.locator(".wp-activity")).to_be_hidden()
    assert not errors, errors
    page.close()


def check_model_pages(page, *, tracking, mic_side):
    page.locator('[data-destination="audioMotion"]').click()
    room = page.locator(".wp-room__body")
    expect(room).to_be_visible()
    mode = room.get_by_role("radio", name="Head tracked")
    if tracking:
        expect(mode).to_be_enabled()
        expect(room.get_by_role("status")).to_contain_text("Fixed or Head tracked")
    else:
        expect(mode).to_be_hidden()
        expect(room.get_by_role("status")).to_contain_text("Choose Fixed to spatialize")
    page.locator('[data-destination="micSetup"]').click()
    expect(page.get_by_role("heading", name="Microphone", exact=True)).to_be_visible()
    options = page.locator(".wp-mic-options")
    if mic_side:
        expect(options.get_by_role("combobox", name="Microphone side")).to_be_visible()
    else:
        expect(options).to_be_hidden()
    page.locator('[data-destination="home"]').click()


def unidentified_artwork(browser, web, hardware, waiting):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
          if (data.type === 'init') window.artInitial = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.artFixture = send;""",
    )
    page, errors = open_page(browser, web, host)
    page.wait_for_function("() => window.artInitial?.state")
    initial = page.evaluate("window.artInitial")
    pair = {**initial["devices"][0], "model": "AirPods", "art": "airpods", "caps": [],
            "conn": "notConnected", "batteries": None}

    def show(**device):
        page.evaluate("message => artFixture(message)", {
            **initial, "devices": [{**pair, **device}], "state": None, "attached": None,
            "desktopOnly": True,
        })

    hero = page.locator(".wp-hero")
    buds = hero.locator(".wp-offline-buds img:visible")
    show(name="AirPods")
    expect_images(buds, art_files(hardware, "AirPods 1", ("left", "right")))
    show(name="Sam’s AirPods Pro")
    expect_images(buds, art_files(hardware, "AirPods Pro 2", ("left", "right")))
    expect(page.locator(".wp-home__listening")).to_be_hidden()
    show(name="Sam’s AirPods Max")
    expect_images(hero.locator(".wp-offline-poster img:visible"), art_files(hardware, "AirPods Max 1", ("headphone",)))
    show(name="My earbuds", artModel="AirPods 3")
    expect_images(buds, art_files(hardware, "AirPods 3", ("left", "right")))
    show(name="AirPods Pro 3", model="AirPods 4", art="airpods4")
    expect_images(buds, art_files(hardware, "AirPods 4", ("left", "right")))
    show(name="Sam’s AirPods Pro 3", conn="elsewhere")
    expect_images(hero.locator(".wp-hero__visual img.wp-hero__art:visible"), art_files(hardware, "AirPods Pro 3", ("case",)))
    pro3 = {"name": "Sam’s AirPods Pro 3", "model": "AirPods Pro 3", "art": "pro"}
    show(**pro3, conn="notConnected")
    poster = waiting["AirPods Pro 3"]["poster"]
    show(**pro3, conn="elsewhere", caseOpen=True)
    expect_images(hero.locator(".wp-hero__visual img.wp-hero__art:visible"), [poster])
    page.get_by_role("button", name="Settings", exact=True).click()
    expect_images(page.locator(".wp-settings-product img:visible"), art_files(hardware, "AirPods Pro 3", ("right",)))
    assert not errors, errors
    page.close()

    popup_host = POPUP_HOST.replace(
        "const send = (message) => receive?.({ data: structuredClone(message) });",
        "const send = (message) => receive?.({ data: structuredClone(message) }); window.artOffer = send;",
    )
    page, errors = open_page(browser, web, popup_host, "popup.html", width=330)
    page.evaluate("offer => { artOffer({type:'offers', offers:[offer]}); artOffer({type:'visibility', visible:true}); }", {
        "id": pair["id"], "name": "Sam’s AirPods Pro", "art": "airpods", "state": "offer",
        "batteries": dict.fromkeys(("left", "right", "case", "headphone")),
    })
    expect_images(page.locator(".wp-popup__artwork img:visible"), art_files(hardware, "AirPods Pro 2", ("left", "right", "case")))
    assert not errors, errors
    page.close()


def nearby(browser, web, popups):
    page, errors = open_page(browser, web, POPUP_HOST, "popup.html", width=330, reduced="no-preference")
    connect = page.get_by_role("button", name="Connect", exact=True)
    for model, art, _ in MODELS:
        page.evaluate("message => window.postMessage(message, '*')",
                      {"latchwavePopup": True, "model": model, "art": art, "simulate": True})
        expect(connect).to_be_visible()
        video = page.locator(".wp-popup__artwork video")
        for variant, scene in popups[model].items():
            if variant == "charging":
                page.evaluate("window.postMessage({latchwavePopup:true, charging:true}, '*')")
            expect(video).to_have_attribute("src", f"./{scene['video']}")
            expect_images(page.locator(".wp-popup__artwork img"), [scene["poster"]])
            page.wait_for_function("""() => {
              const video = document.querySelector('.wp-popup__artwork video');
              return video && video.currentTime > 0 && !video.hidden;
            }""")
        connect.click()
        expect(page.locator('.wp-popup__offer[data-state="connecting"]')).to_be_visible()
        expect(page.get_by_role("button", name="Cancel", exact=True)).to_be_visible()
        expect(page.locator('.wp-popup__offer[data-state="connected"]')).to_be_visible()
        page.get_by_role("button", name="Close", exact=True).click()
        expect(connect).to_be_hidden()
    assert not errors, errors
    page.close()


def overview_motion_handoff(browser, web, opening_file):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
          if (data.type === 'init') window.motionInitial = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.motionFixture = send;""",
    ) + """
        const playOriginal = HTMLMediaElement.prototype.play;
        const requestFrame = HTMLVideoElement.prototype.requestVideoFrameCallback;
        const openingFrames = [];
        let openingReleased = false;
        window.delayedOpening = null;
        HTMLVideoElement.prototype.requestVideoFrameCallback = function (callback) {
          if (this.src.includes('local-pro3-intro') && !openingReleased) {
            openingFrames.push([this, callback]);
            return 0;
          }
          return requestFrame.call(this, callback);
        };
        HTMLMediaElement.prototype.play = function () {
          if (this.src.includes('local-pro3-intro') && !window.delayedOpening) {
            window.delayedOpening = this;
            return Promise.resolve();
          }
          return playOriginal.call(this);
        };
        window.resumeOpening = () => {
          openingReleased = true;
          for (const [video, callback] of openingFrames) requestFrame.call(video, callback);
          return playOriginal.call(window.delayedOpening);
        };
    """.replace("local-pro3-intro", opening_file)
    page, errors = open_page(browser, web, host, reduced="no-preference", width=530)
    page.wait_for_function("window.motionInitial?.state")
    initial = page.evaluate("motionInitial")
    pair = initial["devices"][0]
    id = pair["id"]

    def devices(conn, **extra):
        page.evaluate("msg => motionFixture(msg)", {
            "type": "devices", "attached": id if conn == "connected" else None,
            "devices": [{**pair, "conn": conn, **extra}],
        })

    devices("notConnected")
    expect(page.locator(".wp-hero__offline-art")).to_be_visible()
    devices("elsewhere", caseOpen=True)
    stage = page.locator(".wp-hero__visual")
    poster = stage.locator(".wp-hero__art--poster")
    intro = stage.locator("video.wp-connect-wait")
    page.wait_for_function("() => window.delayedOpening !== null")
    expect(poster).to_be_visible()
    assert poster.evaluate("img => img.complete && img.naturalWidth > 0 && getComputedStyle(img).visibility === 'visible'")
    expect(intro).to_be_hidden()
    page.evaluate("resumeOpening()")
    expect(intro).to_be_visible()
    expect(poster).to_be_hidden()
    rotation = stage.locator(".wp-connect-turn")
    expect(rotation).to_be_visible(timeout=3500)
    assert rotation.evaluate("""canvas => {
        const { data } = canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height);
        return data.some((value, i) => i % 4 === 3 && value > 96);
    }""")

    # Preserve the same visual stage when Windows moves between discovery and
    # Bluetooth attachment, including a lid packet that immediately reverses.
    position = stage.bounding_box()
    devices("notConnected", caseOpen=False)
    page.evaluate("() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))")
    expect(rotation).to_be_visible()
    devices("elsewhere", caseOpen=True)
    expect(rotation).to_be_visible()
    devices("connecting", connectCancelable=False)
    expect(page.get_by_text("Connecting…", exact=True)).to_be_visible()
    expect(page.get_by_role("button", name="Cancel", exact=True)).to_be_hidden()
    expect(rotation).to_be_visible()
    assert abs(position["y"] - stage.bounding_box()["y"]) <= 2
    devices("connecting", connectCancelable=True)
    expect(page.get_by_role("button", name="Cancel", exact=True)).to_be_visible()
    devices("connected")
    page.evaluate("state => motionFixture({type:'state', state})", initial["state"])
    expect(page.locator(".wp-connect-motion")).to_be_visible()
    expect(page.locator(".wp-hero--controls .wp-battery__art:visible")).to_have_count(3)
    assert not errors, errors
    page.close()


def overview_registration(browser, web):
    for width in (375, 400, 460, 520, 560, 900):
        page, errors = open_page(browser, web, MAIN_HOST, width=width)
        nav = page.locator(".wp-destinations")
        expect(nav).to_have_css("flex-direction", "row" if width < 460 else "column")
        assert nav.evaluate("e => e.scrollWidth <= e.clientWidth"), width
        if width < 460:
            expect(nav.get_by_role("button", name="Settings", exact=True).locator("svg")).to_be_visible()
        pane = page.locator(".wp-body").bounding_box()
        anchors = []
        action_edges = []
        for scenario, action, stage in (
            ("pro", "Disconnect", "controls"), ("nearby", "Connect", "discovery"),
            ("disconnected", "Connect", "offline"), ("failed", "Retry controls", "offline"),
        ):
            page.evaluate("scenario => window.postMessage({pairsidePreview: true, scenario}, '*')", scenario)
            hero = page.locator(f".wp-hero--{stage}")
            button = hero.get_by_role("button", name=action, exact=True)
            expect(button).to_be_visible()
            page.evaluate("""async () => {
                await document.fonts.ready;
                await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
            }""")
            title = hero.locator(".wp-devswitch__name:visible").bounding_box()
            anchors.append((title["x"], title["y"]))
            area = button.bounding_box()
            assert 0 <= area["x"] and area["x"] + area["width"] <= width, (scenario, width, area)
            action_edges.append((area["x"] + area["width"], area["y"]))
            if scenario == "pro":
                hardware = hero.locator(".wp-hero__visual").bounding_box()
                listening = page.locator(".wp-home__listening").bounding_box()
                assert listening["y"] >= hardware["y"] + hardware["height"], (width, hardware, listening)
                markers = page.locator(".wp-mode-balance__track > i")
                expect(markers).to_have_count(2)
                for index, pattern in enumerate(("dotted", "solid")):
                    shape = markers.nth(index).evaluate("""marker => {
                        const style = getComputedStyle(marker);
                        return [style.width, style.height, style.borderTopStyle, style.borderTopLeftRadius];
                    }""")
                    assert shape == ["13px", "13px", pattern, "50%"], (width, shape)
                if width == 560:
                    slider = page.locator(".wp-mode-balance__input")
                    before = int(slider.input_value())
                    slider.press("ArrowRight")
                    expect(slider).to_have_value(str(before + 1))
                player = page.locator(".wp-now-playing")
                pause = player.get_by_role("button", name="Pause", exact=True)
                expect(pause).to_be_enabled()
                pause.click(trial=True)
                expect(player.get_by_text("Low Tide", exact=True)).to_be_visible()
            if scenario == "nearby":
                visual = hero.locator(".wp-hero__visual").bounding_box()
                charge = hero.locator(".wp-nearby-levels").bounding_box()
                assert charge["y"] >= visual["y"] + visual["height"] + 12, (width, visual, charge)
            if scenario == "failed":
                recovery = page.locator(".wp-recovery")
                expect(hero.get_by_role("status")).to_have_text("AirPods controls couldn’t connect.")
                expect(hero.get_by_role("status")).to_be_visible()
                expect(recovery.get_by_role("heading", name="Check the connection")).to_be_visible()
                expect(recovery.locator("details").first).not_to_have_attribute("open", "")
                art = hero.locator(".wp-hero__offline-art").bounding_box()
                support = recovery.bounding_box()
                assert support["y"] >= art["y"] + art["height"], (width, art, support)
            if scenario in ("nearby", "disconnected"):
                artwork = hero.locator(".wp-hero__visual" if scenario == "nearby" else ".wp-hero__offline-art").bounding_box()
                assert abs(artwork["x"] + artwork["width"] / 2 - (pane["x"] + pane["width"] / 2)) <= 2, (width, scenario, artwork)
                assert abs(artwork["y"] + artwork["height"] / 2 - (pane["y"] + pane["height"] / 2)) <= 30, (width, scenario, artwork)
        assert all(abs(x - anchors[0][0]) <= 1 and abs(y - anchors[0][1]) <= 1 for x, y in anchors), (width, anchors)
        assert all(abs(x - action_edges[0][0]) <= 2 and abs(y - action_edges[0][1]) <= 2
                   for x, y in action_edges), (width, action_edges)
        assert not errors, errors
        page.close()


def mode_continuity(browser, web):
    """The player and artwork must survive rapid updates, including at fractional scale."""
    for scale, motion in ((1, "no-preference"), (1.25, "no-preference"), (1.5, "reduce")):
        page, errors = open_page(browser, web, MAIN_HOST, reduced=motion, scale=scale)
        expect(page.locator(".wp-now-playing")).to_be_visible()
        feedback = page.evaluate("""async () => {
            const frame = () => new Promise(resolve => requestAnimationFrame(resolve));
            const player = document.querySelector('.wp-now-playing');
            const pictures = [...document.querySelectorAll('.wp-hero--controls img.wp-battery__art')]
                .filter(img => img.getClientRects().length);
            if (pictures.length !== 3) throw Error('Expected three visible device images');
            await Promise.all(pictures.map(p => p.decode()));
            await document.fonts.ready;
            await new Promise(resolve => setTimeout(resolve, 500));
            const initial = player.getBoundingClientRect();
            const thumb = document.querySelector('.wp-home__listening .wp-seg__thumb');
            const samples = [];
            for (let step = 0; step < 30; step++) {
                const mode = ['transparency','noiseCancellation','adaptive'][step%3];
                const input = document.querySelector('input[name=nc][value='+mode+']');
                const start = performance.now();
                input.click();
                await frame();
                const rect = player.getBoundingClientRect();
                if (!input.checked || thumb.hidden || !thumb.getClientRects().length)
                    throw Error('Selection missing at frame '+step);
                if (!player.isConnected || Math.abs(initial.top - rect.top) > 1 || Math.abs(initial.height - rect.height) > 1)
                    throw Error('Player jumped at frame '+step);
                if (pictures.some(p => !p.isConnected || !p.naturalWidth || !p.getClientRects().length))
                    throw Error('Artwork disappeared at frame '+step);
                samples.push(performance.now() - start);
                await frame();
            }
            return samples.sort((a,b)=>a-b);
        }""")
        print(f"Mode continuity at {scale:g}x ({motion}), 30 changes, simulated click to next frame p95 {feedback[28]:.1f} ms.", flush=True)
        assert not errors, errors
        page.close()


def quick_controls(browser, web):
    """Exercise the compact native viewport, including delayed presentation changes."""
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
            if (data.type === 'init') window.snapshot = structuredClone(data);
            receive?.({data: structuredClone(data)});
        };
        window.inject = send;
        window.commands = [];""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { commands.push(command); queueMicrotask(() => onCommand(command)); },",
    )
    page, errors = open_page(browser, web, host, width=344)
    page.set_default_timeout(5000)
    title = page.locator(".wp-devswitch:visible")
    menu = page.locator("#wp-device-menu")
    rows = page.locator(".wp-tray-features [role=switch]:visible")
    player = page.locator(".wp-now-playing")
    expect(title).to_have_count(1)
    page.evaluate("inject({type:'presentation',mode:'tray'})")
    expect(rows).to_have_count(1)
    expect(rows.first).to_have_accessible_name("Conversation awareness")
    expect(player).to_be_visible()
    level = page.get_by_role("slider", name="Output volume")
    mute = page.locator(".wp-tray-volume button")
    spatial = page.locator(".wp-tray-spatial")
    expect(level).to_have_value("42")
    expect(spatial.get_by_role("radio", name="Stereo")).to_be_checked()
    # Exercise the real content-sized flyout. A taller test window masks whitespace
    # and regressions that push volume or the last toggle below the taskbar.
    page.wait_for_function("commands.some(c => c.type === 'fitCompactHeight')")
    page.wait_for_timeout(250)
    height = page.evaluate("commands.findLast(c => c.type === 'fitCompactHeight').height")
    # The default keeps the old 58px artwork without the former 533px panel.
    assert 400 <= height <= 495, height
    page.set_viewport_size({"width": 344, "height": height})
    expect(level).to_be_in_viewport(ratio=1)
    readings = page.locator(".wp-batteries--art .wp-battery:visible")
    expect(readings).to_have_count(3)
    for reading in readings.all():
        meter = reading.locator(".wp-battery__meter").bounding_box()
        pct = reading.locator(".wp-battery__pct").bounding_box()
        art = reading.locator(".wp-battery__art").bounding_box()
        label = reading.locator(".wp-battery__label").bounding_box()
        assert art["height"] == 58, art
        assert art["y"] + art["height"] <= meter["y"]
        assert meter["width"] >= 18 and meter["y"] + meter["height"] <= pct["y"]
        assert pct["y"] + pct["height"] <= label["y"]
        centers = [box["x"] + box["width"]/2 for box in (art, meter, pct, label)]
        assert max(centers) - min(centers) <= 1, centers
    expect(page.locator(".wp-batteries--art .wp-battery__pct:visible")).to_have_count(3)
    page.wait_for_function("""() => {
        const b = document.querySelector('.wp-body');
        return b.scrollWidth <= b.clientWidth && b.scrollHeight <= b.clientHeight + 1;
    }""")
    # The device stack clips its children when it folds. Adaptive feedback must
    # stay inside it, clear of the battery labels, without resizing the tray.
    balance = page.locator(".wp-mode-balance__input")
    feedback = page.locator(".wp-listening-heading .wp-balance-feedback")
    balance.press("ArrowRight")
    expect(feedback).to_have_css("opacity", "1")
    expect(feedback).to_have_text("More cancellation")
    expect(feedback).to_be_in_viewport(ratio=1)
    assert feedback.evaluate("""el => {
        const row = el.closest('.wp-home__listening').getBoundingClientRect();
        const rect = el.getBoundingClientRect();
        return rect.top >= row.top && rect.bottom <= row.bottom && el.scrollWidth <= el.clientWidth;
    }""")
    balance.press("ArrowLeft")
    balance.blur()
    expect(feedback).to_have_css("opacity", "0")
    assert page.evaluate("commands.findLast(c=>c.type==='fitCompactHeight').height") == height
    # Layout changes stay in the compact window, commit immediately, and return
    # focus to the customize button when the editor is dismissed.
    customize = page.get_by_role("button", name="Customize quick controls")
    editor = page.locator(".wp-quick-editor")
    customize.click()
    expect(editor.get_by_role("heading")).to_be_focused()
    expect(customize).to_have_attribute("aria-expanded", "true")
    expect(player).to_be_hidden()
    page.wait_for_function("height => commands.findLast(c=>c.type==='fitCompactHeight').height > height", arg=height)
    editor_height = page.evaluate("commands.findLast(c=>c.type==='fitCompactHeight').height")
    page.set_viewport_size({"width": 344, "height": editor_height})
    options = editor.get_by_role("switch")
    expect(options).to_have_count(6)
    layout = editor.get_by_role("radio", name="Compact")
    expect(editor.get_by_role("radio", name="Full size")).to_be_checked()
    layout.click()
    expect(page.locator(".wp-battery__art:visible").first).to_have_css("height", "41px")
    assert page.evaluate("commands.findLast(c=>c.type==='setTrayArtwork')?.value") is False
    for reading in readings.all():
        art = reading.locator(".wp-battery__art").bounding_box()
        pct = reading.locator(".wp-battery__pct").bounding_box()
        assert art["x"] + art["width"] < pct["x"]
    personalized_volume = editor.get_by_role("switch", name="Personalized Volume")
    expect(personalized_volume).not_to_be_checked()
    personalized_volume.press("Space")
    page.wait_for_function("commands.some(c=>c.type==='setQuickControls'&&c.value===59)")
    page.keyboard.press("Escape")
    expect(editor).to_be_hidden()
    expect(customize).to_be_focused()
    expect(rows).to_have_count(2)
    customize.press("Space")
    expect(layout).to_be_checked()
    expect(personalized_volume).to_be_checked()
    reset_layout = editor.get_by_role("button", name="Reset", exact=True)
    reset_layout.click()
    expect(editor.get_by_role("radio", name="Full size")).to_be_checked()
    assert page.evaluate("commands.findLast(c=>c.type==='setTrayArtwork')?.value") is True
    expect(page.locator(".wp-battery__art:visible").first).to_have_css("height", "58px")
    expect(reset_layout).to_be_focused()
    expect(personalized_volume).not_to_be_checked()
    expect(reset_layout).to_have_attribute("aria-disabled", "true")
    editor.get_by_role("button", name="Done", exact=True).click()
    expect(customize).to_be_focused()
    expect(rows).to_have_count(1)
    page.set_viewport_size({"width": 344, "height": height})
    expect(level).to_be_in_viewport(ratio=1)
    mute.click()
    expect(mute).to_have_accessible_name("Unmute AirPods")
    level.press("ArrowRight")
    expect(level).to_have_value("43")
    expect(mute).to_have_accessible_name("Unmute AirPods")
    assert page.evaluate("commands.filter(c=>c.type==='setOutputVolume').at(-1).value") == 43
    mute.click()
    expect(mute).to_have_accessible_name("Mute AirPods")
    # A route change during a gesture must not move the new Windows output.
    level.dispatch_event("pointerdown")
    page.evaluate("inject({type:'outputRoute',id:'pro',otherOutput:null,defaultOutput:{name:'New pair route',onPair:true,volumeToken:876,volume:18,muted:false}})")
    expect(level).to_have_value("18")
    level.evaluate("s=>{s.value=83;s.dispatchEvent(new Event('input'));}")
    level.dispatch_event("pointerup")
    expect(level).to_have_value("18")
    assert page.evaluate("commands.filter(c=>c.type==='setOutputVolume').length") == 1
    # Keep the thumb steady through a long press, even if the endpoint rounds
    # 41 to 40. After release, follow Windows again on the same volume token.
    level.dispatch_event("pointerdown")
    level.evaluate("s=>{s.value=41;s.dispatchEvent(new Event('input'));}")
    page.evaluate("inject({type:'outputRoute',id:'pro',otherOutput:null,defaultOutput:{name:'New pair route',onPair:true,volumeToken:876,volume:40,muted:false}})")
    page.wait_for_timeout(750)
    expect(level).to_have_value("41")
    level.dispatch_event("pointerup")
    expect(level).to_have_value("40")
    page.evaluate("inject({type:'outputRoute',id:'pro',otherOutput:null,defaultOutput:{name:'New pair route',onPair:true,volumeToken:876,volume:55,muted:false}})")
    expect(level).to_have_value("55")
    page.evaluate("inject({type:'outputRoute',id:'pro',otherOutput:'Speakers',defaultOutput:{name:'Speakers',onPair:false}})")
    expect(level).to_be_hidden()
    page.set_viewport_size({"width": 344, "height": 644})
    spatial.get_by_role("radio", name="Fixed").press("Space")
    assert page.evaluate("commands.filter(c=>c.type==='spotifySpatialMode').at(-1).name") == "fixed"
    page.evaluate("inject({type:'spotifySpatial',id:'pro',mode:'tracked',status:'playing',source:'windowsMix'})")
    spatial.get_by_role("button", name="Recenter").click()
    assert page.evaluate("commands.filter(c=>c.type==='spotifySpatialCenter').at(-1).id") == "pro"
    spatial.get_by_role("button", name="Recenter").focus()
    page.evaluate("inject({type:'spotifySpatial',id:'pro',mode:'fixed',status:'playing',source:'windowsMix'})")
    expect(spatial.get_by_role("radio", name="Fixed")).to_be_focused()
    expect(player.locator(".wp-media-time")).to_be_hidden()
    page.locator(".wp-now-playing__play").focus()
    page.evaluate("inject({type:'nowPlaying',media:null})")
    expect(title).to_be_focused()
    # A pointer press is scoped to a specific Bluetooth session, including reconnects of the same pair.
    rows.first.dispatch_event("pointerdown")
    page.evaluate("inject({type:'state',state:{...snapshot.state,connectionId:99,conversationAwareness:true}})")
    expect(rows.first).to_be_checked()
    rows.first.evaluate("el=>el.click()")
    assert not page.evaluate("commands.some(c=>c.type==='setToggle')")
    rows.first.press("Space")
    command = page.evaluate("commands.filter(c=>c.type==='setToggle').at(-1)")
    assert command["id"] == "pro" and command["connectionId"] == 99 and not command["value"]
    title.press("ArrowDown")
    page.keyboard.press("End")
    page.keyboard.press("Enter")
    expect(title).to_have_text("AirPods Max")
    expect(rows).to_have_count(0)
    expect(player).to_be_hidden()
    title.click()
    expect(menu).to_be_visible()
    action = page.locator(".wp-hero__actions button").bounding_box()
    assert menu.bounding_box()["y"] >= action["y"] + action["height"]
    page.evaluate("inject({type:'visibility',visible:false})")
    expect(menu).to_be_hidden()
    page.evaluate("inject({type:'visibility',visible:true})")
    expect(menu).to_be_hidden()
    customize.click()
    expect(editor).to_be_visible()
    page.evaluate("inject({type:'visibility',visible:false})")
    expect(editor).to_be_hidden()
    page.evaluate("inject({type:'visibility',visible:true})")
    expect(editor).to_be_hidden()
    title.click()
    page.keyboard.press("Home")
    page.keyboard.press("Enter")
    expect(title).to_have_text("AirPods Pro")
    page.keyboard.press("Control+,")
    expect(page.locator(".wp-body")).to_have_attribute("data-page", "appearance")
    assert page.evaluate("commands.some(c=>c.type==='openFullWindow')")
    page.set_viewport_size({"width": 512, "height": 610})
    page.evaluate("inject({type:'presentation',mode:'full'})")
    prefs = page.locator("[aria-labelledby^=quickShortcut]")
    expect(prefs).to_have_count(6)
    expect(prefs.last).to_be_in_viewport()
    expect(prefs.nth(2)).not_to_be_checked()
    prefs.nth(2).click()
    assert page.evaluate("commands.filter(c=>c.type==='setQuickControls').at(-1).value") == 59
    for index in (0, 1, 2, 4, 5):
        prefs.nth(index).click()
        expect(prefs.nth(index)).not_to_be_checked()
    assert page.evaluate("commands.filter(c=>c.type==='setQuickControls').at(-1).value") == 0
    assert page.evaluate("commands.filter(c=>c.type==='setToggle').length") == 1
    page.get_by_role("button", name="Open tray").click()
    assert page.evaluate("commands.at(-1).type") == "openCompactWindow"
    page.set_viewport_size({"width": 344, "height": 632})
    page.evaluate("inject({type:'presentation',mode:'tray'})")
    expect(title).to_be_visible()
    expect(rows).to_have_count(0)
    expect(player).to_be_hidden()
    expect(spatial).to_be_hidden()
    expect(level).to_be_hidden()
    page.evaluate("inject({type:'prefs',quickControls:15})")
    expect(rows).to_have_count(3)
    page.evaluate("window.postMessage({pairsidePreview:true,scenario:'max'},'*')")
    expect(title).to_have_text("AirPods Max")
    page.evaluate("inject({type:'prefs',quickControls:15})")
    expect(rows).to_have_count(1)
    expect(rows.first).to_have_accessible_name("Ear detection")
    page.keyboard.press("Control+,")
    page.set_viewport_size({"width": 512, "height": 610})
    page.evaluate("inject({type:'presentation',mode:'full'})")
    for attempt in range(2):
        page.get_by_role("button", name="Set a shortcut").click()
        field = page.locator('.wp-shortcuts button[aria-label*="Quick controls"]:visible').first
        expect(field).to_be_focused()
        expect(field).to_be_in_viewport()
        if not attempt:
            page.locator(".wp-shortcut-filter").click()
            expect(field).to_be_hidden()
            page.locator(".wp-content-back").click()
    assert not errors, errors
    page.close()
    print("Quick controls passed device changes, stale input, focus, supported controls and tray layout preferences.")


def quick_controls_suspension(browser, web):
    """Editing suspends hidden live panels and cancels pending hardware input."""
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
            if (data.type === 'init') window.snapshot = structuredClone(data);
            if (data.type === 'nowPlaying' && data.media) window.media = structuredClone(data.media);
            receive?.({data: structuredClone(data)});
        };
        window.inject = send;
        window.commands = [];""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { commands.push(command); queueMicrotask(() => onCommand(command)); },",
    )
    page, errors = open_page(browser, web, host, width=344)
    page.evaluate("inject({type:'presentation',mode:'tray'})")
    page.wait_for_function("window.media && window.snapshot")
    page.evaluate("""() => {
        window.paused = {...media, playing:false,
            wearPause:{deviceId:'pro', state:'paused', untilMs:Date.now()+12000}};
        inject({type:'nowPlaying',media:paused});
    }""")
    remaining = page.locator(".wp-now-playing__remaining")
    track = page.locator(".wp-now-playing__track strong")
    volume = page.locator(".wp-tray-volume input")
    mute = page.locator(".wp-tray-volume button")
    customize = page.get_by_role("button", name="Customize quick controls")
    editor = page.locator(".wp-quick-editor")
    expect(remaining).to_be_visible()
    expect(volume).to_have_value("42")
    # A second slider input is throttled. Entering the editor before it is
    # sent cancels that write, even if moving focus would normally flush it.
    page.evaluate("""() => {
        const slider = document.querySelector('.wp-tray-volume input');
        const button = document.querySelector('.wp-tray-volume button');
        slider.focus();
        slider.dispatchEvent(new PointerEvent('pointerdown'));
        slider.value = '45'; slider.dispatchEvent(new Event('input'));
        slider.value = '83'; slider.dispatchEvent(new Event('input'));
        button.dispatchEvent(new PointerEvent('pointerdown'));
        const customize = document.querySelector('.wp-quickbar [aria-expanded]');
        // Native button activation first moves focus, then dispatches click.
        customize.focus();
        customize.click();
    }""")
    expect(editor.get_by_role("heading")).to_be_focused()
    expect(page.locator(".wp-overview-dashboard")).to_have_attribute("hidden", "")
    expect(page.locator(".wp-tray-volume")).to_have_attribute("hidden", "")
    expect(page.locator(".wp-tray-features")).to_have_attribute("hidden", "")
    frozen = remaining.text_content()
    old_track = track.text_content()
    page.locator(".wp-now-playing__play").evaluate("button=>button.click()")
    page.wait_for_timeout(1150)
    assert remaining.text_content() == frozen
    assert page.evaluate("commands.filter(c=>c.type==='setOutputVolume').map(c=>c.value)") == [45]
    assert not page.evaluate("commands.some(c=>c.type==='mediaCommand')")
    # Host updates are still accepted, but the dormant panels are not painted.
    page.evaluate("""() => {
        inject({type:'nowPlaying',media:{...paused,title:'Updated while editing'}});
        inject({type:'outputRoute',id:'pro',otherOutput:null,defaultOutput:{name:'AirPods Pro',onPair:true,
            volumeToken:snapshot.state.connectionId,volume:52,muted:false}});
    }""")
    page.wait_for_timeout(100)
    assert track.text_content() == old_track
    page.keyboard.press("Escape")
    expect(customize).to_be_focused()
    expect(editor).to_be_hidden()
    expect(track).to_have_text("Updated while editing")
    expect(volume).to_have_value("52")
    assert int(remaining.text_content().rstrip('s')) < int(frozen.rstrip('s'))
    # Neither a delayed slider event nor a mute release from the previous
    # interaction can apply to the restored panel. New keyboard input works.
    volume.evaluate("slider=>{slider.value='83';slider.dispatchEvent(new Event('input'));slider.dispatchEvent(new PointerEvent('pointerup'))}")
    mute.evaluate("button=>button.click()")
    expect(volume).to_have_value("52")
    assert not page.evaluate("commands.some(c=>c.type==='setOutputMute')")
    assert page.evaluate("commands.filter(c=>c.type==='setOutputVolume').map(c=>c.value)") == [45]
    volume.press("ArrowRight")
    expect(volume).to_have_value("53")
    assert page.evaluate("commands.filter(c=>c.type==='setOutputVolume').map(c=>c.value)") == [45, 53]
    assert not errors, errors
    page.close()
    print("Quick controls editing suspends live panels and restores current state without stale input.")


def everyday_playback(browser, web, screenshots=None):
    """Exercise the user-visible handoffs with deterministic, pair-specific host events."""
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
            if (data.type === 'nowPlaying' && data.media && !window.original) window.original = structuredClone(data.media);
            receive?.({data: structuredClone(data)});
        }; window.inject = send;""",
    )
    for width in (375, 520, 900):
        page, errors = open_page(browser, web, host, width=width)
        page.set_default_timeout(5500)

        def capture(name):
            assert page.locator('.wp-body').evaluate("e=>e.scrollWidth<=e.clientWidth"), (name, width)
            if screenshots:
                page.screenshot(path=screenshots / f"{name}-{width}.png", animations="disabled")

        card = page.locator(".wp-now-playing")
        expect(card).to_be_visible()
        baseline = card.bounding_box()
        page.clock.install()
        page.evaluate("""() => {
          window.wear = (deviceId, delta, playing=false) => inject({type:'nowPlaying',
            media:{...original,playing,wearPause:{deviceId,state:delta>0?'paused':'expired',untilMs:Date.now()+delta}}});
          wear('pro',12000);
        }""")
        expect(card.get_by_text("Wear to resume")).to_be_visible()
        assert abs(card.bounding_box()["height"]-baseline["height"]) < 1
        capture("resume")
        page.clock.fast_forward(13000)
        expect(card.get_by_text("Auto-resume expired")).to_be_visible()
        expect(card.get_by_role("button", name="Play", exact=True)).to_be_enabled()
        page.evaluate("wear('max', 15000)")
        expect(card.get_by_text("Wear to resume")).to_be_hidden()
        expect(card.get_by_text("Auto-resume expired")).to_be_hidden()
        page.evaluate("wear('pro', 15000, true)")
        expect(card.get_by_role("button", name="Pause", exact=True)).to_be_enabled()
        expect(card.get_by_text("Wear to resume")).to_be_hidden()
        page.locator(".wp-hero button.wp-battery[data-part=left]:visible").click()
        expect(page.locator(".wp-charge-page")).to_be_visible()
        # A paired alert is independent of the one for an individual bud.
        both = page.locator("#history-both")
        expect(both).to_have_value("0")
        both.select_option("80", force=True)
        expect(both).to_have_value("80")
        single = page.locator("#history-alert")
        single.select_option("90", force=True)
        expect(single).to_have_value("90")
        expect(both).to_have_value("80")
        both.select_option("0", force=True)
        expect(single).to_have_value("90")
        single.select_option("0", force=True)
        page.evaluate("""() => {
            const series = start=>Array.from({length:13},(_,i)=>({at:Date.now()-(12-i)*300000,pct:start-i,
              low:start-i,high:start-i,charging:false,chargedAt:null,source:'device'}));
            inject({type:'batteryHistory',id:'pro',part:'left',enabled:true,target:0,bothTarget:0,
              points:series(90),otherBudPoints:series(50).filter((_,i)=>i!==11)});
        }""")
        expect(page.get_by_text('Right likely to reach 10% first')).to_be_visible()
        graph = page.locator('.wp-charge-chart__input')
        expect(graph).to_have_attribute('aria-valuetext', re.compile("Left 78%, Right 38%"))
        expect(graph.locator('.wp-charge-chart__peer')).to_be_visible()
        capture("battery")
        graph.press('ArrowLeft')
        expect(graph).to_have_attribute('aria-valuetext', re.compile("No matching reading"))
        expect(graph.locator('.wp-charge-chart__peer')).to_be_hidden()
        page.clock.fast_forward(610000)
        expect(page.locator(".wp-charge-estimate")).to_be_hidden()
        page.locator('[data-destination=pulse]').click()
        expect(page.get_by_text('Start session',exact=True)).to_be_visible()
        page.evaluate("""() => {
            const last=Date.now(),first=last-120000,points=Array.from({length:121},(_,i)=>({
                time:first+i*1000,bpm:Math.round(73+2*Math.sin(i/3)+3*Math.sin(i/9)+5*Math.cos(i/6))}));
            const bpm=points.map(p=>p.bpm);
            inject({type:'pulseLibrary',id:'pro',sessions:[],failed:false});
            inject({type:'pulseLive',id:'pro',recording:true,automatic:false,windowSeconds:60,
              trace:{first,last,points,count:121,key:1,coveredMs:120000,low:Math.min(...bpm),high:Math.max(...bpm),
              mean:Math.round(bpm.reduce((a,b)=>a+b)/bpm.length)},notice:null});
        }""")
        expect(page.locator('.wp-pulse-interval-range')).to_be_visible()
        expect(page.get_by_text("Whole session",exact=True)).to_be_visible()
        capture("pulse")
        page.evaluate("""() => {
            const first = new Date(2026, 11, 11, 14).getTime();
            inject({type:'pulseLibrary',id:'pro',sessions:[71,76,68,74,70,67,63].map((mean,i)=>({
                key:100+i, first:first-i*3600000,last:first-i*3600000+120000,mean,count:121})),failed:false});
        }""")
        expect(page.locator('.wp-session-comparison')).to_be_hidden()
        page.evaluate("""inject({type:'pulseLive',id:'pro',recording:false,automatic:false,
                      windowSeconds:60,trace:null,notice:null})""")
        chart = page.locator('.wp-session-bars')
        expect(chart.locator('b')).to_have_text(['67','70','74','68','76','71'])
        expect(chart.locator('span')).to_have_text(['09:00','10:00','11:00','12:00','13:00','14:00'])
        chart.get_by_role('button').nth(1).press('Enter')
        expect(page.locator('.wp-session-comparison')).to_be_hidden()
        page.get_by_role('button',name='Back to live').click()
        expect(page.locator('.wp-pulse-history-row[data-session="104"]')).to_be_focused()
        page.locator('[data-destination=windows]').click()
        expect(page.get_by_role('button',name='Battery history',exact=True)).to_be_visible()
        capture("settings")
        page.locator('[data-destination=micSetup]').click()
        expect(page.locator('.wp-mic-audition')).to_be_visible()
        capture("microphone")
        page.locator('[data-destination=home]').click()
        page.evaluate("window.postMessage({pairsidePreview:true,scenario:'failed'},'*')")
        expect(page.locator(".wp-recovery")).to_be_visible()
        capture("recovery")
        assert not errors, errors
        page.close()


def onboard_equalizer(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send; window.eqCommands = [];""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          if (command.type === 'setOnboardEq' || command.type === 'previewOnboardEq') {
            window.eqCommands.push(command);
          } else queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = open_page(browser, web, host)
    page.locator('[data-destination="audioMotion"]').click()
    eq = page.locator(".wp-eq-card")
    bass = eq.get_by_role("slider", name="Bass")
    expect(bass).to_be_enabled()
    initial = page.evaluate("initialSnapshot.state")
    page.clock.install(time=0)
    page.clock.pause_at(1_000)

    def send(**message):
        page.evaluate("message => window.fixture(message)", message)

    def edit(value):
        bass.evaluate("""(slider, value) => {
          slider.valueAsNumber = value;
          slider.dispatchEvent(new Event('input', {bubbles: true}));
        }""", value)

    def settle():
        bass.dispatch_event("change")
        page.clock.run_for(250)

    def commands():
        return page.evaluate("eqCommands")

    for value in (58, 62, 67):
        edit(value)
    page.clock.run_for(120)
    assert not commands()
    page.clock.run_for(60)
    previews = commands()
    assert [(c["type"], c["value"]["low"]) for c in previews] == [("previewOnboardEq", 67)], previews
    settle()
    preview, commit = commands()
    assert commit == {**preview, "type": "setOnboardEq"}
    assert commit["connectionId"] == initial["connectionId"]
    send(type="onboardEqResult", id=commit["id"], request=commit["request"], status="sent")
    page.clock.run_for(32)
    expect(eq.get_by_text("Sent to your AirPods", exact=True)).to_be_visible()
    send(type="settings", id=commit["id"], settings={"onboardEq": commit["value"]})
    page.clock.run_for(32)
    expect(eq.get_by_text("Saved on your AirPods", exact=True)).to_be_visible()

    edit(79)
    page.clock.run_for(180)
    edit(67)
    settle()
    commit = commands()[-1]
    send(type="onboardEqResult", id=commit["id"], request=commit["request"], status="sent")
    page.clock.run_for(32)
    expect(eq.get_by_text("Sent to your AirPods", exact=True)).to_be_visible()

    edit(83)
    bass.dispatch_event("change")
    count = len(commands())
    new_connection = initial["connectionId"] + 1
    send(type="state", state={**initial, "connectionId": new_connection,
                             "onboardEq": {**initial["onboardEq"], "low": 43}})
    send(type="onboardEqResult", id=commit["id"], request=commit["request"], status="failed")
    page.clock.run_for(500)
    assert len(commands()) == count, commands()
    expect(bass).to_have_value("43")
    expect(eq.get_by_text("Read from AirPods", exact=True)).to_be_visible()

    edit(54)
    settle()
    commit = commands()[-1]
    assert commit["connectionId"] == new_connection and commit["value"]["low"] == 54
    send(type="onboardEqResult", id=commit["id"], request=commit["request"], status="failed")
    page.clock.run_for(32)
    retry = eq.get_by_role("button", name="Retry save", exact=True)
    expect(retry).to_be_visible()
    retry.dispatch_event("click")
    retried = commands()[-1]
    assert retried == {**commit, "request": commit["request"] + 1}
    assert not errors, errors
    page.close()


def audio_workspaces(browser, web):
    for width in (400, 520):
        page, errors = open_page(browser, web, MAIN_HOST, width=width)
        navigation = page.locator(".wp-destinations")
        expect(navigation).to_be_visible()
        assert navigation.evaluate("nav => nav.scrollWidth <= nav.clientWidth"), width

        def navigate(route):
            destination = page.locator(f'[data-destination="{route}"]')
            expect(destination.locator("svg")).to_be_visible()
            expect(destination).to_have_accessible_name(re.compile(r"\S"))
            destination.focus()
            destination.press("Enter")
            expect(destination).to_have_attribute("aria-current", "page")
            if width < 460:
                # The compact strip leaves the current page name in the title bar.
                expect(page.locator(".wp-titlebar__title")).to_have_text(destination.get_attribute("aria-label"))
                expect(page.locator(".wp-titlebar__title")).to_be_visible()

        navigate("audioMotion")
        eq = page.locator(".wp-eq-card")
        expect(eq).to_be_visible()
        expect(eq.locator(".wp-sound-band__caption")).to_have_count(3)
        expect(eq.get_by_role("slider", name="Bass")).to_be_enabled()
        room = page.locator(".wp-spatial-room")
        expect(room.locator(".wp-room__output-caption")).to_have_text("AirPods Pro")
        modes = room.get_by_role("radio", name="Head tracked")
        expect(modes).to_be_visible()
        control = room.locator(".wp-room__mode-select").bounding_box()
        assert control["y"] + control["height"] <= 610, (width, control)

        setup = room.locator("details").filter(has=page.locator("#room-immersion-hint")).last
        setup.locator("summary").first.click()
        expect(setup.get_by_role("radio", name="Natural", exact=True)).to_be_checked()
        for choice in ("Spacious", "Subtle", "Natural"):
            option = setup.get_by_role("radio", name=choice, exact=True)
            option.press("Space")
            expect(option).to_be_checked()
            assert setup.evaluate("el => el.scrollWidth <= el.clientWidth + 1"), width

        check = room.locator(".wp-local-spatial")
        check.locator("summary").click()
        if width == 400:
            # Reproduce Edge's stalled calibration before selecting the tour.
            # Leave the real-time graph, buffer playback and clock untouched.
            page.evaluate("""() => {
                const render = OfflineAudioContext.prototype.startRendering;
                OfflineAudioContext.prototype.startRendering = function() {
                    OfflineAudioContext.prototype.startRendering = render;
                    window.calibrationHeld = true;
                    return new Promise(() => {});
                };
            }""")
        check.locator("select").select_option("tour", force=True)
        dial = check.locator(".wp-room-tour__dial")
        expect(dial.locator("span")).to_have_count(8)
        assert "[object" not in dial.inner_text()
        play = check.locator(".wp-spatial__play")
        if width == 400:
            assert page.evaluate("window.calibrationHeld")
            # Hold the first resume even on a fast machine. Cancelling must
            # prevent the old completion from starting or stopping a new tour.
            page.evaluate("""() => {
                const resume = AudioContext.prototype.resume;
                AudioContext.prototype.resume = function() {
                    AudioContext.prototype.resume = resume;
                    return new Promise(resolve => { window.releaseResume = resolve; });
                };
            }""")
            play.click()
            expect(play).to_have_accessible_name("Cancel")
            expect(check.get_by_role("status")).to_have_text("Starting…")
            expect(dial.locator(".is-active")).to_have_count(0)
            assert play.get_attribute("data-playing") is None
            play.click()
            expect(play).to_have_accessible_name("Play")
        for attempt in range(2):
            play.click()
            expect(play).to_have_accessible_name("Stop")
            if width == 400 and attempt == 0:
                page.evaluate("releaseResume()")
            assert dial.locator(".is-active").count() == 1
            assert play.get_attribute("data-playing") == ""
            # Poll every frame so a busy run cannot skip a one-second step.
            page.wait_for_function("""() => {
                const dial = document.querySelector('.wp-local-spatial .wp-room-tour');
                return dial.querySelector('strong').textContent.replaceAll('\u00ad', '') === 'Front right'
                    && dial.querySelectorAll('.wp-room-tour__dial span')[1].classList.contains('is-active');
            }""", timeout=10500)
            assert check.evaluate("el => el.scrollWidth <= el.clientWidth + 1"), width
            play.click()
            expect(play).to_have_accessible_name("Play")
            expect(dial.locator(".is-active")).to_have_count(0)

        navigate("micSetup")
        card = page.locator(".wp-mic-audition")
        record = card.get_by_role("button", name="Record sample", exact=True)
        expect(record).to_be_enabled()
        page.clock.install()
        idle_size = card.bounding_box()["height"]
        record.click()
        stop = card.get_by_role("button", name="Stop recording")
        expect(stop).to_be_enabled()
        expect(stop).to_have_class(re.compile(r"\bwp-btn--secondary\b"))
        assert abs(card.bounding_box()["height"] - idle_size) <= 1, width
        page.clock.fast_forward(1400)
        stop.click()
        expect(card.get_by_role("button", name="Play sample", exact=True)).to_be_enabled()
        expect(card.get_by_role("button", name="Record again", exact=True)).to_be_enabled()
        expect(card.locator(".wp-mic-sample-summary")).to_have_text("Sample · 0:01")
        assert abs(card.bounding_box()["height"] - idle_size) <= 1, width
        assert card.evaluate("card => card.scrollWidth === card.clientWidth"), width
        assert not errors, errors
        page.close()


def audio_recovery_ux(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        "const send = (data) => receive?.({ data: structuredClone(data) }); window.audioFixture = send;",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          (window.audioCommands ||= []).push(command);
          if (!['usePairOutput', 'recordMicCheck', 'setMicSamplePlayback'].includes(command.type))
            queueMicrotask(() => onCommand(command));
        },""",
    )
    for width in (385, 700):
        page, errors = open_page(browser, web, host, width=width)

        def send(**message):
            page.evaluate("msg => audioFixture(msg)", message)

        page.locator('[data-destination="audioMotion"]').click()
        output = page.locator(".wp-sound-output")
        eq = page.locator("#sound-equalizer")
        expect(output).to_be_hidden()
        send(type="outputRoute", id="pro", otherOutput="Speakers", defaultOutput={"name": "Speakers", "onPair": False})
        action = output.get_by_role("button", name="Use AirPods")
        expect(action).to_be_visible()
        assert output.bounding_box()["y"] < eq.bounding_box()["y"]
        action.click()
        assert page.evaluate("audioCommands.at(-1).type") == "usePairOutput"
        send(type="outputRoute", id="pro", otherOutput="Speakers", action="switching",
             defaultOutput={"name": "Speakers", "onPair": False})
        expect(output.get_by_role("button")).to_be_focused()
        expect(output.get_by_role("button")).to_have_attribute("aria-disabled", "true")
        send(type="outputRoute", id="pro", otherOutput=None, defaultOutput={"name": "AirPods Pro", "onPair": True})
        expect(output).to_be_hidden()
        expect(eq).to_be_focused()

        page.locator('[data-destination="micSetup"]').click()
        page.wait_for_function("() => audioCommands.findLast(c => c.type === 'watchMicSetup')?.value === true")
        watch = page.evaluate("audioCommands.findLast(c => c.type === 'watchMicSetup').request")
        card = page.locator(".wp-mic-audition")
        setup = dict(type="micSetup", watchRequest=watch, input=None, callsInput=None, callsId=None,
                     targetId=None, target=None, settingDefault=False, routeError=None, output="Speakers",
                     defaultInput=False, defaultCalls=False, callsMuted=False, capturedMs=0,
                     fault=None, canMonitor=False, monitoring=None, sources=[])
        send(**setup)
        expect(card.locator(".wp-mic-source__name")).to_contain_text("AirPods input unavailable")
        expect(card.get_by_role("meter")).to_be_hidden()
        record_button = card.get_by_role("button", name="Record sample")
        expect(record_button).to_be_disabled()
        disabled_fill = record_button.evaluate("button => getComputedStyle(button).backgroundColor")
        expect(card.get_by_role("button", name="Open sound settings")).to_be_visible()
        setup.update(targetId="airpods-input", target="AirPods input", callsId="usb-input",
                     callsInput="USB microphone", sampleOutputs=[{"id": "speakers-id", "name": "Speakers"}])
        setup["activeInputs"] = [{"app": "Microsoft Edge", "input": "AirPods input", "onAirPods": True,
                                  "onCallsDefault": False}]
        send(**setup)
        expect(card.locator(".wp-mic-sharing")).to_contain_text("Microsoft Edge")
        send(type="nowPlaying", media=dict(id="preview", trackId="music-one", title="Song", artist="Singer",
             app="Music", artwork=None, playing=True, canPlayPause=True, canNext=True, canPrevious=True))
        pause_music = card.get_by_role("switch", name="Pause music while recording")
        expect(pause_music).not_to_be_checked()
        pause_music.press("Space")
        expect(pause_music).to_be_checked()
        expect(card.get_by_role("meter")).to_be_visible()
        expect(record_button).to_be_enabled()
        expect(record_button).not_to_have_css("background-color", disabled_fill)
        record_button.click()
        recorded = page.evaluate("audioCommands.findLast(c => c.type === 'recordMicCheck')")
        assert recorded["id"] == "airpods-input" and recorded.get("trackId") == "music-one"
        expect(pause_music).to_be_disabled()
        send(type="micCheck", request=recorded["request"], status="ready", endpoint=recorded["id"],
             sample=True, durationMs=1700, envelope=[-24, -20, -27])
        card.get_by_role("combobox", name="Test input").select_option("calls")
        expect(pause_music).to_be_hidden()
        expect(card.locator(".wp-mic-sharing")).to_be_hidden()
        expect(card.get_by_text("Windows call input · USB microphone")).to_be_visible()
        expect(card.get_by_text("Recorded with AirPods Pro")).to_be_visible()
        play = card.get_by_role("button", name="Play sample")
        expect(play).to_be_enabled()
        picker = card.get_by_role("combobox", name="Sample output")
        picker.select_option("speakers-id")
        send(**{**setup, "sampleOutputs": []})
        expect(card.get_by_text("The selected output disconnected.", exact=False)).to_be_visible()
        expect(play).to_be_disabled()
        picker.select_option("")
        expect(play).to_be_enabled()
        play.click()
        assert page.evaluate("audioCommands.at(-1).request") == recorded["request"]
        assert card.evaluate("card => card.scrollWidth === card.clientWidth"), width
        assert not errors, errors
        page.close()


def playback_recovery_ux(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.audioInitial = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.audioFixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { (window.recoveryCommands ||= []).push(command); queueMicrotask(() => onCommand(command)); },",
    )
    page, errors = open_page(browser, web, host, width=390)
    page.wait_for_function("window.audioInitial")

    def send(**message):
        page.evaluate("msg => audioFixture(msg)", message)

    initial = page.evaluate("audioInitial")
    pair = initial["devices"][0]
    id = pair["id"]
    route = dict(type="spotifySpatial", id=id, source="windowsMix", mode="stereo")
    send(type="outputRoute", id=id, otherOutput="Speakers", defaultOutput={"name": "Speakers", "onPair": False})
    row = page.locator(".wp-output-route")
    expect(row.get_by_role("button", name="Use AirPods")).to_be_visible()
    send(**route, status="callPaused", resumeMode="stereo", resumeReason="callPaused", pcEqEnabled=True)
    expect(row.get_by_text("Audio processing paused for a call")).to_be_visible()
    expect(row.get_by_role("button", name="Use AirPods")).to_be_hidden()
    row.get_by_role("button", name="Skip automatic restore").click()
    assert page.evaluate("recoveryCommands.findLast(c => c.type === 'cancelPlaybackRecovery').id") == id
    send(**route, status="idle", pcEqEnabled=False)
    expect(row.get_by_role("button", name="Use AirPods")).to_be_visible()
    send(type="outputRoute", id=id, otherOutput=None, defaultOutput={"name": "AirPods", "onPair": True})
    expect(row).to_be_hidden()

    send(type="devices", devices=[{**pair, "conn": "reconnecting"}], attached=None)
    send(**route, status="reconnectingAudio", resumeMode="tracked", resumeReason="reconnectingAudio")
    expect(row.get_by_text("Restoring AirPods playback")).to_be_visible()
    assert row.evaluate("el => el.scrollWidth <= el.clientWidth")
    page.locator('[data-destination="audioMotion"]').click()
    room = page.locator(".wp-spatial-room")
    expect(room.get_by_text("Parity will try to restore playback processing when your AirPods’ output returns.")).to_be_visible()
    room.get_by_role("button", name="Skip automatic restore").click()
    assert page.evaluate("recoveryCommands.filter(c => c.type === 'cancelPlaybackRecovery').length") == 2
    send(type="devices", devices=[pair], attached=id)
    send(type="state", state=initial["state"])
    send(**route, status="starting", startingMode="stereo", pcEqEnabled=True)
    room.get_by_role("button", name="Cancel", exact=True).click()
    assert page.evaluate("recoveryCommands.filter(c => c.type === 'cancelPlaybackRecovery').length") == 3
    assert not errors, errors
    page.close()


def playback_follow_ux(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = data => {
          if (data.type === 'init') window.followInitial = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.followFixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { (window.followCommands ||= []).push(command); queueMicrotask(() => onCommand(command)); },",
    )
    page, errors = open_page(browser, web, host, width=390)
    page.wait_for_function("window.followInitial")
    initial = page.evaluate("window.followInitial")
    pair = initial["devices"][0]
    id = pair["id"]
    route = dict(type="spotifySpatial", profileId=id, id=id, source="spotify", mode="stereo", status="idle",
                 apps=[dict(key="spotify", name="Spotify")], rememberedSources=["spotify"])

    def send(**message):
        page.evaluate("value => followFixture(value)", message)

    follow = page.locator(".wp-follow-route")
    expect(follow).to_be_hidden()
    page.keyboard.press("Control+k")
    page.get_by_role("combobox", name="Find a setting").fill("follow playback")
    page.get_by_role("option", name=re.compile("^Audio routing")).click()
    toggle = page.get_by_role("switch", name="Follow playback")
    send(**{**route, "rememberedSources": []})
    expect(toggle).to_be_disabled()
    send(**route, followEnabled=False)
    expect(toggle).to_be_enabled()
    toggle.click()
    assert page.evaluate("followCommands.findLast(c => c.type === 'setPlaybackFollow')") == {
        "type": "setPlaybackFollow", "id": id, "value": True}
    send(**route, followEnabled=True, followState="waiting")
    expect(toggle).to_be_checked()
    page.locator('[data-destination="home"]').click()
    expect(follow.get_by_text("Waiting for a saved app to play")).to_be_visible()
    send(**route, followEnabled=True, followState="active", pcEqEnabled=True)
    expect(follow.get_by_text("Spotify · PC EQ")).to_be_visible()
    send(**route, followEnabled=True, followState="ambiguous")
    expect(follow.get_by_text("Multiple audio sources", exact=False)).to_be_visible()
    follow.get_by_role("button", name="Pause", exact=True).click()
    assert page.evaluate("followCommands.findLast(c => c.type === 'holdPlaybackFollow').value") is True
    send(**route, followEnabled=True, followState="manual")
    follow.get_by_role("button", name="Resume", exact=True).click()
    assert page.evaluate("followCommands.findLast(c => c.type === 'holdPlaybackFollow').value") is False
    send(**route, followEnabled=True, followState="call", resumeMode="stereo", resumeReason="callPaused")
    expect(follow).to_be_hidden()
    expect(page.get_by_text("Audio processing paused for a call")).to_be_visible()
    send(**{**route, "profileId": "00:00:00:00:00:21"}, followEnabled=True, followState="active")
    expect(follow).to_be_hidden()
    assert not errors, errors
    page.close()


def pairing_handoff(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init' && !window.pairInit) window.pairInit = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.pairFixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          (window.pairCommands ||= []).push(command);
          if (!['connect', 'usePairOutput'].includes(command.type)) queueMicrotask(() => onCommand(command));
        },""",
    )
    for desktop_only in (False, True):
        page, errors = open_page(browser, web, host, width=390)

        def send(message):
            page.evaluate("message => pairFixture(message)", message)

        page.wait_for_function("window.pairInit")
        initial = page.evaluate("pairInit")
        original = initial["devices"][0]
        send({**initial, "devices": [], "state": None, "attached": None, "desktopOnly": desktop_only, "firstRun": True})
        welcome = page.locator(".wp-welcome__heading")
        expect(welcome).to_be_visible()
        for restricted in (desktop_only, not desktop_only):
            send({"type": "adapter", "unsupported": False, "desktopOnly": restricted})
            expect(page.get_by_text("See your AirPods’ battery levels", exact=False)).to_be_visible(visible=not restricted)
            expect(page.locator(".wp-welcome__product img")).to_have_attribute("src", re.compile(r"pro3-angle-.*\.webp$"))
            expect(page.get_by_text("Connect through Windows Bluetooth.", exact=False)).to_be_visible(visible=restricted)
        expect(page.get_by_role("button", name="Agree and get started")).to_be_enabled()
        send({**initial, "devices": [], "state": None, "attached": None, "desktopOnly": desktop_only})
        expect(page.get_by_role("heading", name="Pair your AirPods")).to_be_visible()
        for value, still in (("rear", "pro2-rear"), ("max", "max2-angle"), ("front", "pro3-front")):
            page.locator(f'.wp-pair-card label:has(input[value="{value}"])').click()
            picture = page.locator(".wp-pair-art img:visible")
            expect(picture).to_have_count(1)
            expect(picture).to_have_attribute("src", re.compile(rf"{still}-.*\.webp$"))
            picture.evaluate("image => image.decode()")
            expect(page.locator(".wp-pair-art svg")).to_have_count(0)
        page.get_by_role("button", name="Pair in Windows").click()
        expect(page.get_by_text("After pairing in Windows, return here to finish connecting.")).to_be_visible()
        paired = {**original, "conn": "notConnected", "name": "First pair"}
        send({"type": "devices", "devices": [paired], "attached": None})
        expect(page.locator(".wp-hero").get_by_role("status")).to_have_text("Paired in Windows")
        expect(page.get_by_role("heading", name="Pair your AirPods")).to_be_hidden()
        if desktop_only:
            page.locator(".wp-hero").get_by_role("button", name="Open Sound settings", exact=True).click()
            assert page.evaluate("pairCommands.at(-1).type") == "openSoundSettings"
        else:
            page.locator(".wp-hero").get_by_role("button", name="Connect", exact=True).click()
            assert page.evaluate("pairCommands.findLast(c => c.type === 'connect').id") == paired["id"]
            send({"type": "devices", "devices": [{**paired, "conn": "connected"}], "attached": paired["id"]})
            send({"type": "state", "state": initial["state"]})
            send({"type": "outputRoute", "id": paired["id"], "otherOutput": "Speakers",
                  "defaultOutput": {"name": "Speakers", "onPair": False}})
            output = page.locator(".wp-output-route")
            expect(output).to_contain_text("Speakers")
            output.get_by_role("button", name="Use AirPods", exact=True).click()
            assert page.evaluate("pairCommands.findLast(c => c.type === 'usePairOutput').id") == paired["id"]
            send({"type": "outputRoute", "id": paired["id"], "otherOutput": None,
                  "defaultOutput": {"name": "First pair", "onPair": True}})
            expect(output).to_be_hidden()

            page.locator('[data-destination="windows"]').click()
            page.locator(".wp-app-settings").get_by_role("button", name="Pair AirPods", exact=False).click()
            expect(page.get_by_role("heading", name="Pair AirPods")).to_be_visible()
            page.get_by_role("button", name="Pair in Windows").click()
            send({"type": "devices", "devices": [{**paired, "conn": "connected"}], "attached": paired["id"]})
            expect(page.get_by_role("heading", name="Pair AirPods")).to_be_visible()
            added = {**paired, "id": "second-pair", "name": "Second pair"}
            send({"type": "devices", "devices": [{**paired, "conn": "connected"}, added], "attached": paired["id"]})
            expect(page.locator(".wp-hero").get_by_role("status")).to_have_text("Paired in Windows")
            expect(page.locator(".wp-hero").get_by_role("button", name="Second pair")).to_be_visible()
        assert not errors, errors
        page.close()


def navigation_ux(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.uxInitial = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.uxFixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { (window.uxCommands ||= []).push(command); queueMicrotask(() => onCommand(command)); },",
    )
    for width in (375, 520, 900):
        page, errors = open_page(browser, web, host, width=width)
        heading = lambda name: page.get_by_role("heading", name=name, exact=True)
        search = page.get_by_role("combobox", name="Find a setting")
        back = page.locator(".wp-content-back")
        # The static document can finish loading before the first host snapshot
        # is rendered. Only send the shortcut when its destination is available.
        expect(page.locator('[data-destination="audioMotion"]')).to_be_visible()
        page.keyboard.press("Control+2")
        expect(heading("Sound")).to_be_visible()
        page.keyboard.press("Control+k")
        search.fill("transparency")
        expect(page.get_by_role("option", name=re.compile("^Transparency.*Switch mode"))).to_be_visible()
        search.press("Enter")
        page.wait_for_function("uxCommands.some(c => c.type === 'setListeningMode' && c.mode === 'transparency' && c.id === 'pro')")
        expect(heading("Sound")).to_be_visible()
        page.keyboard.press("Control+,")
        expect(heading("Settings")).to_be_visible()
        frame = page.locator(".wp-body")
        frame.evaluate("e => e.scrollTop=e.scrollHeight")
        page.keyboard.press("Control+,")
        expect(frame).to_have_js_property("scrollTop", 0)
        # Reattaching the same device cannot silently redirect a keyboard command.
        page.keyboard.press("Control+k")
        search.fill("noise cancellation")
        expect(page.locator('[role=option][aria-selected=true][data-command]')).to_be_visible()
        page.evaluate("""uxFixture({type:'state',state:{...uxInitial.state,connectionId:uxInitial.state.connectionId+1}})""")
        expect(page.locator('[role=option][aria-selected=true]')).to_have_count(0)
        search.press("Enter")
        expect(search).to_be_visible()
        assert page.evaluate("uxCommands.filter(c=>c.type==='setListeningMode').length") == 1
        search.press("Escape")
        page.locator('[data-destination="controls"]').click()
        expect(heading("Controls")).to_be_visible()
        scroll_frame = page.locator(".wp-body")
        scroll_frame.evaluate("node => node.scrollTop = 120")
        start_scroll = scroll_frame.evaluate("node => node.scrollTop")
        page.keyboard.press("Control+k")
        expect(page.get_by_role("option", name=re.compile("Microphone test", re.I))).to_be_visible()
        search.fill("totally unrelated thing")
        expect(page.get_by_text("No matching settings")).to_be_visible()
        search.fill("audio-routing")
        expect(page.get_by_role("option", name=re.compile("^Audio routing"))).to_be_visible()
        search.press("Enter")
        expect(heading("Sound")).to_be_visible()
        expect(back).to_have_attribute("title", "Back to Controls")
        routing = page.locator(".wp-room__tools").filter(has_text="Audio routing")
        expect(routing).to_have_attribute("open", "")
        expect(routing.locator("summary")).to_be_focused()
        assert page.locator(".wp-titlebar").bounding_box()["y"] >= 0
        page.keyboard.press("Alt+ArrowLeft")
        expect(heading("Controls")).to_be_visible()
        assert abs(scroll_frame.evaluate("node => node.scrollTop") - start_scroll) <= 1
        page.keyboard.press("Escape")
        expect(heading("Controls")).to_be_visible()

        initial = page.evaluate("uxInitial")
        page.evaluate("init => uxFixture(init)", {**initial, "devices": [], "state": None, "attached": None})
        expect(heading("Pair your AirPods")).to_be_visible()
        expect(page.get_by_role("radio", name="Front tap")).to_be_checked()
        page.get_by_role("radio", name="Rear button").click()
        expect(page.get_by_text("Hold the button on the back", exact=True)).to_be_visible()
        page.get_by_role("radio", name="AirPods Max").click()
        expect(page.get_by_text("Hold the listening mode button", exact=True)).to_be_visible()
        page.get_by_role("button", name="Pair in Windows").click()
        assert page.evaluate("uxCommands.at(-1).type") == "openAddDevice"
        page.keyboard.press("Control+k")
        search.fill("troubleshoot")
        search.press("Enter")
        expect(heading("Advanced settings")).to_be_visible()
        expect(heading("Troubleshooting")).to_be_visible()
        expect(page.locator(".wp-pceq")).to_be_hidden()
        back.click()
        expect(heading("Pair your AirPods")).to_be_visible()
        expect(page.get_by_role("radio", name="AirPods Max")).to_be_checked()
        assert page.locator(".wp-body").evaluate("node => node.scrollWidth <= node.clientWidth"), width
        assert not errors, errors
        page.close()


def motion_feedback(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        "const send = (data) => receive?.({ data: structuredClone(data) }); window.fixture = send;",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          (window.commands ||= []).push(command);
          if (!['startHeadMotion', 'stopHeadMotion', 'setMicSamplePlayback'].includes(command.type))
            queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = open_page(browser, web, host)

    def send(**message):
        page.evaluate("message => window.fixture(message)", message)

    page.locator('[data-destination="controls"]').click()
    motions = page.locator(".wp-gesture-remote")
    toggle = motions.get_by_role("switch", name="Gesture shortcuts")
    toggle.click()
    assert page.evaluate("commands.findLast(c => c.type === 'startHeadMotion').name") == "playback"
    gesture = dict(type="headMotion", id="pro", status="ready", samples=20, gesture=None,
                   playback=True, count=0, pitch=0, yaw=0)
    send(**gesture)
    practice = motions.get_by_role("button", name="Practice", exact=True)
    practice.click()
    assert page.evaluate("commands.findLast(c => c.type === 'startHeadMotion').name ?? null") is None
    send(**{**gesture, "practicing": True, "pitch": 16})
    pad = motions.locator(".wp-motion-card__dot")
    expect(pad).to_be_visible()
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, 0, -16)")
    send(**{**gesture, "practicing": True, "pitch": -14})
    expect(pad).to_have_css("transform", "matrix(1, 0, 0, 1, 0, 14)")
    for count, event in ((1, "nod"), (1, None), (1, "nod"), (2, "shake"), (3, "shake")):
        send(**{**gesture, "practicing": True, "gesture": event, "count": count})
        page.wait_for_timeout(35)
    expect(motions.locator(".wp-practice-count")).to_have_text(["1", "2"])
    motions.get_by_role("button", name="Stop practice", exact=True).click()
    send(**gesture)
    expect(toggle).to_be_checked()
    expect(practice).to_be_enabled()
    expect(pad).to_be_hidden()

    page.locator('[data-destination="audioMotion"]').click()
    expect(page.get_by_role("heading", name="Sound", exact=True)).to_be_visible()
    room = page.locator(".wp-room__field")
    room.scroll_into_view_if_needed()
    expect(room).to_be_in_viewport()
    watch = "commands.findLast(c => c.type === 'watchSpotifyRoom')"
    page.wait_for_function(f"{watch}?.id === 'pro' && {watch}.diagramVisible === true")
    route_list_open = page.evaluate(f"{watch}.value")
    page.clock.install()
    send(type="spotifySpatial", id="pro", source="windowsMix", mode="tracked", status="playing")
    page.clock.run_for(40)
    send(type="spotifyPose", id="pro", yaw=179, pitch=0)
    listener = page.locator(".wp-room-listener")
    page.clock.run_for(32)
    expect(listener).to_have_attribute("style", re.compile(r"rotate\(179deg\)"))
    page.clock.run_for(195)
    send(type="spotifyPose", id="pro", yaw=-179, pitch=0)
    page.clock.run_for(36)
    expect(listener).to_have_attribute("style", re.compile(r"rotate\(181deg\)"))
    assert int(listener.evaluate("el => el.style.getPropertyValue('--room-pose-duration')").removesuffix("ms")) >= 140

    page.set_viewport_size({"width": 520, "height": 270})
    page.locator(".wp-body").evaluate("el => el.scrollTop = 0")
    expect(room).not_to_be_in_viewport()
    page.clock.run_for(80)
    assert page.evaluate(f"[{watch}.id, {watch}.diagramVisible, {watch}.value]") == ["pro", False, route_list_open]
    send(type="spotifyPose", id="pro", yaw=-155, pitch=0)
    page.clock.run_for(64)
    expect(listener).to_have_attribute("style", re.compile(r"rotate\(181deg\)"))
    page.set_viewport_size({"width": 520, "height": 644})
    room.scroll_into_view_if_needed()
    expect(room).to_be_in_viewport()
    expect(listener).to_have_attribute("style", re.compile(r"rotate\(205deg\)"))
    assert page.evaluate(f"[{watch}.id, {watch}.diagramVisible, {watch}.value]") == ["pro", True, route_list_open]

    page.locator('[data-destination="micSetup"]').click()
    page.set_viewport_size({"width": 520, "height": 400})
    page.clock.run_for(48)
    expect(page.get_by_role("heading", name="Microphone", exact=True)).to_be_visible()
    assert page.evaluate(f"{watch}.id") is None
    expect(page.locator(".wp-scroll--more")).to_be_visible()
    expect(page.locator(".wp-input-peak-reset")).to_contain_text("dBFS")
    expect(page.locator(".wp-input-peak")).to_be_visible()
    page.locator(".wp-body").evaluate("el => el.scrollTop = el.scrollHeight")
    page.clock.run_for(60)
    expect(page.locator(".wp-scroll--more")).to_have_count(0)
    page.get_by_role("button", name="Record sample", exact=True).click()
    record = page.evaluate("commands.findLast(c => c.type === 'recordMicCheck')")
    watch_id = page.evaluate("commands.findLast(c => c.type === 'watchMicSetup').request")
    send(type="micSignal", watchRequest=watch_id, capturedMs=1100, captureDb=-18)
    page.clock.run_for(32)
    history = page.locator(".wp-mic-history .wp-mic-bars")
    expect(history).to_be_visible()
    assert history.evaluate("row => row.children[4].style.height && !row.children[3].style.height")
    send(type="micCheck", request=record["request"], status="ready", endpoint=record["id"],
         sample=True, durationMs=1000, envelope=[-31, -15, -24])
    expect(history).to_be_hidden()
    envelope = page.locator(".wp-mic-sample .wp-mic-bars:first-child i")
    expect(envelope).to_have_count(3)
    assert envelope.nth(1).bounding_box()["height"] > envelope.nth(0).bounding_box()["height"]
    page.get_by_role("button", name="Play sample", exact=True).click()
    start = page.evaluate("commands.findLast(c => c.type === 'setMicSamplePlayback')")
    playhead = page.locator(".wp-sample-playhead")
    before = playhead.evaluate("el => el.style.transform")
    page.clock.run_for(350)
    expect(page.get_by_text("Preparing audio…", exact=True)).to_be_visible()
    assert playhead.evaluate("el => el.style.transform") == before
    page.locator(".wp-mic-replay").click()
    send(type="micSamplePlayback", request=record["request"], revision=start["value"],
         positionMs=40, playing=True, failed=False)
    expect(page.get_by_text("Preparing audio…", exact=True)).to_be_hidden()
    page.get_by_role("button", name="Play sample", exact=True).click()
    start = page.evaluate("commands.findLast(c => c.type === 'setMicSamplePlayback')")
    page.clock.run_for(200)
    send(type="micSamplePlayback", request=record["request"], revision=start["value"],
         positionMs=80, playing=True, failed=False)
    expect(page.get_by_text("Preparing audio…", exact=True)).to_be_hidden()
    page.clock.run_for(50)
    first_position = playhead.evaluate("el => el.style.transform")
    page.clock.run_for(50)
    second_position = playhead.evaluate("el => el.style.transform")
    assert first_position != second_position, (first_position, second_position)
    page.get_by_role("button", name="Pause sample", exact=True).click()
    paused = playhead.evaluate("el => el.style.transform")
    page.clock.run_for(170)
    assert playhead.evaluate("el => el.style.transform") == paused
    seek = page.get_by_role("slider", name="Sample playback position")
    seek.press("Home")
    seek.press("ArrowRight")
    scrub = page.evaluate("commands.findLast(c => c.type === 'setMicSamplePlayback')")
    assert scrub["name"] == "pause" and scrub["positionMs"] == 100
    expect(seek).to_have_attribute("aria-valuetext", "0.1 seconds")
    assert not errors, errors
    page.close()


def pc_equalizer(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        "const send = (data) => receive?.({ data: structuredClone(data) }); window.emitPcEqFixture = send;",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        "postMessage: command => { (window.eqCommands ||= []).push(command); queueMicrotask(() => onCommand(command)); },",
    )
    page, errors = open_page(browser, web, host, width=520)
    page.locator('[data-destination="audioMotion"]').click()
    panel = page.locator(".wp-pceq")
    expect(panel).to_have_count(0)
    assert not page.evaluate("eqCommands.some(c => c.type === 'readPcEq')")

    def open_advanced():
        page.locator('[data-destination="windows"]').click()
        page.locator(".wp-app-settings").get_by_role("button", name="Advanced settings", exact=False).click()
        expect(panel.locator("summary")).to_be_visible()
        expect(panel).not_to_have_attribute("open", "")

    def open_eq():
        open_advanced()
        panel.locator("summary").click()

    open_advanced()
    assert not page.evaluate("eqCommands.some(c => c.type === 'readPcEq')")
    panel.locator("summary").click()
    expect(panel.get_by_role("slider")).to_have_count(10)
    page.wait_for_function("() => window.eqCommands?.some(c => c.type === 'readPcEq')")
    pair = page.evaluate("eqCommands.find(c => c.type === 'readPcEq').id")
    curve = [0] * 10
    profile = {"type": "pcEq", "id": pair, "enabled": False, "flat": False, "bands": curve, "presets": []}

    def emit(message):
        page.evaluate("value => window.emitPcEqFixture(value)", message)

    emit(profile)
    toggle = panel.get_by_role("button", name="Turn on")
    expect(toggle).to_be_enabled()
    toggle.click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'setPcEqEnabled').value") is True
    profile["enabled"] = True
    emit(profile)
    route = {"type": "spotifySpatial", "source": "windowsMix", "id": pair, "mode": "stereo",
             "status": "waiting", "routed": True, "pcEqEnabled": True, "pcEqPlaying": False}
    emit(route)
    expect(panel.get_by_text("Waiting for audio through the selected playback source.")).to_be_visible()
    expect(panel.locator(".wp-pceq-summary")).to_have_text("On")
    route.update(status="playing", pcEqPlaying=True)
    emit(route)
    expect(panel.locator(".wp-pceq-summary")).to_have_text("Active")

    knob = panel.get_by_role("slider", name="1000 Hz", exact=True)
    knob.evaluate("input => { input.value = 4; input.dispatchEvent(new Event('input')); }")
    page.wait_for_function("() => eqCommands.some(c => c.type === 'previewPcEq' && c.value[5] === 4)")
    knob.evaluate("input => input.dispatchEvent(new Event('change'))")
    command = page.evaluate("eqCommands.findLast(c => c.type === 'savePcEq')")
    assert command["value"] == [0, 0, 0, 0, 0, 4, 0, 0, 0, 0]
    emit({**profile, "bands": command["value"], "request": command["request"]})
    expect(knob).to_have_value("4")
    panel.get_by_role("button", name="Listen flat").click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'comparePcEq').value") is True
    emit({**profile, "bands": command["value"], "flat": True})
    expect(panel.get_by_text("Playing flat for comparison. The curve is saved.")).to_be_visible()
    expect(knob).to_have_value("4")
    panel.get_by_role("button", name="Save preset").click()
    panel.get_by_role("textbox", name="Preset name").fill("Vocal lift")
    panel.get_by_role("button", name="Save", exact=True).click()
    saved = page.evaluate("eqCommands.findLast(c => c.type === 'savePcEqPreset')")
    assert saved["name"] == "Vocal lift" and saved["value"] == command["value"]
    emit({**profile, "bands": saved["value"], "request": saved["request"],
          "presets": [{"name": saved["name"], "bands": saved["value"]}]})
    expect(panel.locator("select option").last).to_have_text("Vocal lift")
    panel.get_by_role("button", name="Turn off", exact=True).click()
    emit({**profile, "bands": saved["value"], "enabled": False})
    emit({**route, "pcEqEnabled": False, "pcEqPlaying": False})
    expect(panel.locator(".wp-pceq-summary")).to_have_text("Off")
    direct = panel.get_by_role("button", name="Return to direct playback")
    expect(direct).to_be_visible()
    expect(panel.get_by_role("button", name="Turn on", exact=True)).to_be_enabled()
    direct.click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'returnToDirectPlayback').id") == pair
    emit({**route, "routed": False, "status": "idle", "pcEqEnabled": False, "pcEqPlaying": False})
    expect(direct).to_be_hidden()

    audio_routing = page.locator(".wp-room__tools").filter(has_text="Audio routing")
    panel.get_by_role("button", name="Change playback source").click()
    expect(audio_routing).to_have_attribute("open", "")
    page.wait_for_function("() => eqCommands.findLast(c => c.type === 'watchSpotifyRoom')?.value === true")
    page.get_by_role("button", name="Back to Advanced settings", exact=True).click()
    expect(panel).to_have_attribute("open", "")
    panel.get_by_role("button", name="Change playback source").click()
    expect(audio_routing).to_have_attribute("open", "")
    picker = audio_routing.locator("select")
    remember = audio_routing.get_by_role("switch", name="Remember sound settings")
    apps = [{"key": "spotify", "name": "Spotify"}, {"key": "appleMusic", "name": "Apple Music"}]
    source = {**route, "source": "spotify", "status": "idle", "routed": False, "profileId": pair,
              "apps": apps, "rememberedSources": []}
    emit(source)
    expect(picker).to_have_value("spotify")
    expect(remember).not_to_be_checked()
    remember.click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'rememberAppSound')") == {
        "type": "rememberAppSound", "id": pair, "name": "spotify", "value": True}
    emit({**source, "rememberedSources": ["spotify"]})
    emit({**profile, "scope": "spotify"})
    expect(remember).to_be_checked()
    expect(picker.locator('option[value="spotify"]')).to_have_text("Spotify · Saved")
    open_eq()
    expect(panel.get_by_text("Editing the saved curve for Spotify")).to_be_visible()

    panel.get_by_role("button", name="Import or share a curve").click()
    share_code = panel.get_by_role("textbox", name="Parity curve code")
    expect(share_code).to_have_value("parity-eq:v1:0,0,0,0,0,0,0,0,0,0")
    share_code.fill("parity-eq:v1:99,0,0,0,0,0,0,0,0,0")
    panel.get_by_role("button", name="Apply code").click()
    expect(panel.get_by_text("Paste a Parity curve code", exact=False)).to_be_visible()
    expect(knob).to_have_value("0")
    share_code.fill("parity-eq:v1:0,0,0,0,0,-4,0,0,0,0")
    panel.get_by_role("button", name="Apply code").click()
    expect(knob).to_have_value("-4")
    imported = page.evaluate("eqCommands.findLast(c => c.type === 'savePcEq')")
    assert imported["code"] == "spotify" and imported["value"][5] == -4
    assert page.evaluate("eqCommands.findLast(c => c.type === 'setPcEqEnabled').value") is False
    emit({**profile, "scope": "spotify", "bands": imported["value"], "request": imported["request"]})

    knob.evaluate("input => { input.value = 1; input.dispatchEvent(new Event('input')); }")
    panel.get_by_role("button", name="Change playback source").click()
    expect(audio_routing).to_have_attribute("open", "")
    last_save = page.evaluate("eqCommands.findLast(c => c.type === 'savePcEq')")
    assert last_save["code"] == "spotify" and last_save["value"][5] == 1
    picker.select_option("appleMusic")
    assert page.evaluate("eqCommands.findLast(c => c.type === 'setSpatialPlayer')") == {
        "type": "setSpatialPlayer", "id": pair, "name": "appleMusic"}
    emit({**source, "source": "appleMusic", "rememberedSources": ["spotify"]})
    emit({**profile, "enabled": False})
    expect(remember).not_to_be_checked()
    open_eq()
    expect(panel.get_by_text("Editing the saved curve for Spotify")).to_be_hidden()
    expect(knob).to_have_value("0")
    panel.get_by_role("button", name="Change playback source").click()
    expect(audio_routing).to_have_attribute("open", "")
    picker.select_option("spotify")
    emit({**source, "rememberedSources": ["spotify"]})
    emit({**profile, "scope": "spotify", "bands": last_save["value"]})
    expect(remember).to_be_checked()
    open_eq()
    expect(knob).to_have_value("1")
    panel.get_by_role("button", name="Change playback source").click()
    expect(audio_routing).to_have_attribute("open", "")
    emit({**source, "id": None, "rememberedSources": ["spotify"], "savedMode": "fixed", "savedEqualizer": True})
    recall = audio_routing.get_by_role("button", name="Apply saved settings")
    expect(recall).to_be_enabled()
    recall.click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'recallAppSound')") == {
        "type": "recallAppSound", "id": pair, "name": "spotify"}
    emit({**source, "rememberedSources": ["spotify"], "savedMode": "fixed", "savedEqualizer": True,
          "mode": "fixed", "status": "waiting", "routed": True, "pcEqEnabled": True})
    expect(recall).to_be_hidden()
    remember.click()
    assert page.evaluate("eqCommands.findLast(c => c.type === 'rememberAppSound').value") is False
    emit(source)
    emit(profile)
    expect(remember).not_to_be_checked()
    audio_routing.locator("summary").click()
    page.wait_for_function("() => eqCommands.findLast(c => c.type === 'watchSpotifyRoom')?.value === false")
    open_eq()
    expect(knob).to_have_value("0")
    assert not errors, errors
    page.close()


def docked_batteries(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send;""",
    )
    page, errors = open_page(browser, web, host, width=430)
    page.wait_for_function("window.initialSnapshot?.state")
    page.clock.install()
    pair = page.evaluate("initialSnapshot.devices[0]")
    seen_at = page.evaluate("Date.now()")
    case_report = {"pct": 81, "charging": False, "source": "case", "seenAt": seen_at}
    left_bud = {"pct": 94, "charging": True}
    right_bud = {"pct": 93, "charging": True}

    def report(left, right, conn="elsewhere"):
        device = {**pair, "conn": conn, "batteries": None, "caseBroadcast": case_report,
                  "caseBuds": {"left": left, "right": right, "seenAt": seen_at}}
        page.evaluate("message => window.fixture(message)",
                      {"type": "devices", "devices": [device], "attached": None})

    levels = page.locator(".wp-nearby-levels")
    report(left_bud, right_bud, "notConnected")
    page.clock.fast_forward(450)
    expect(levels).to_be_hidden()
    expect(page.locator(".wp-hero").get_by_role("button", name="Connect", exact=True)).to_be_visible()
    report(left_bud, right_bud)
    expect(levels.get_by_text("94%", exact=True)).to_be_visible()
    expect(levels.get_by_text("93%", exact=True)).to_be_visible()
    expect(levels.get_by_text("81%", exact=True)).to_be_visible()
    expect(page.get_by_role("button", name="Disconnect", exact=True)).to_have_count(0)
    report(left_bud, None)
    expect(levels.get_by_text("93%", exact=True)).to_be_hidden()
    expect(levels.get_by_text("94%", exact=True)).to_be_visible()
    report(left_bud, right_bud, "notConnected")
    expect(levels.get_by_text("94%", exact=True)).to_be_visible()
    page.clock.fast_forward(450)
    expect(levels).to_be_hidden()
    report(left_bud, right_bud)
    page.clock.fast_forward(46_000)
    expect(levels.get_by_text("94%", exact=True)).to_be_hidden()
    expect(levels.get_by_text("93%", exact=True)).to_be_hidden()
    expect(levels.get_by_text("Live from case")).to_be_hidden()
    expect(levels.get_by_text(re.compile("^Seen "))).to_be_visible()
    assert not errors, errors
    page.close()


def device_information(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send;""",
    )
    page, errors = open_page(browser, web, host, width=430)
    page.wait_for_function("window.initialSnapshot?.state")
    initial = page.evaluate("initialSnapshot")
    pair = {**initial["devices"][0], "modelNumber": "A3063",
            "firmwareBuild": "91.3431046004000000.29", "firmwareLive": True}

    def devices(device, attached):
        page.evaluate("message => window.fixture(message)",
                      {"type": "devices", "devices": [device], "attached": attached})

    devices(pair, pair["id"])
    page.get_by_role("button", name="Settings", exact=True).click()
    info = page.locator(".wp-device-information")
    expect(info).to_be_visible()
    expect(info.get_by_text("A3063", exact=True)).to_be_hidden()
    info.locator("summary").press("Enter")
    expect(info.get_by_text("A3063", exact=True)).to_be_visible()
    expect(info.get_by_text("Firmware build", exact=True)).to_be_visible()
    expect(info.get_by_text(pair["firmwareBuild"], exact=True)).to_be_visible()
    devices({**pair, "conn": "disconnected", "firmwareLive": False}, None)
    expect(info.get_by_text("Last reported firmware", exact=True)).to_be_visible()
    expect(info.get_by_text(pair["firmwareBuild"], exact=True)).to_be_visible()
    second = {**initial["devices"][1], "modelNumber": "A2096", "conn": "disconnected"}
    devices(second, None)
    expect(info).not_to_have_attribute("open", "")
    info.locator("summary").press("Enter")
    expect(info.get_by_text("A2096", exact=True)).to_be_visible()
    expect(info.get_by_text("Connect to check", exact=True)).to_be_visible()
    expect(info.get_by_text(pair["firmwareBuild"], exact=True)).to_have_count(0)
    assert not errors, errors
    page.close()


def listening_mode_reconnect(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          if (command.type === 'setListeningMode') window.modeRequest = command;
          else queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = open_page(browser, web, host)
    page.wait_for_function("window.initialSnapshot?.state")
    initial = page.evaluate("initialSnapshot")
    original = initial["state"]
    old_connection = original["connectionId"]
    pair = initial["attached"]

    def send(**message):
        page.evaluate("message => window.fixture(message)", message)

    def option(mode):
        return page.locator(f'input[name=nc][value={mode}]')

    def select(mode):
        page.locator(f'label:has(input[name=nc][value={mode}])').click()
        return page.evaluate("modeRequest")

    first = select("transparency")
    send(type="state", state=original)
    expect(option("transparency")).to_be_checked()

    # A rapid same-pair reconnect can arrive as one ready snapshot with no detached update.
    new_connection = old_connection + 1
    send(type="state", state={**original, "connectionId": new_connection, "listeningMode": "noiseCancellation"})
    expect(option("noiseCancellation")).to_be_checked()
    assert first["connectionId"] == old_connection
    send(type="listeningMode", id=pair, connectionId=old_connection, listeningMode="transparency")
    expect(option("noiseCancellation")).to_be_checked()

    newest = select("adaptive")
    assert newest["connectionId"] == new_connection
    send(type="listeningMode", id=pair, connectionId=old_connection, request=first["request"],
         listeningMode="transparency")
    expect(option("adaptive")).to_be_checked()
    send(type="listeningMode", id=pair, connectionId=new_connection, request=newest["request"],
         listeningMode="noiseCancellation")
    expect(option("noiseCancellation")).to_be_checked()
    assert not errors, errors
    page.close()


def adaptive_strength_reconnect(browser, web):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send; window.strengthRequests = [];""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          if (command.type === 'setAdaptiveStrength') window.strengthRequests.push(command);
          else queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = open_page(browser, web, host)
    page.wait_for_function("window.initialSnapshot?.state")
    initial = page.evaluate("initialSnapshot")
    original = initial["state"]
    old_connection = original["connectionId"]
    pair = initial["attached"]
    strength = page.locator("#adaptiveStrength")
    expect(strength).to_be_enabled()

    def send(**message):
        page.evaluate("message => window.fixture(message)", message)

    def begin_drag(value):
        strength.evaluate("""(input, value) => {
          input.dispatchEvent(new PointerEvent('pointerdown', {bubbles: true, isPrimary: true, pointerId: 1}));
          input.valueAsNumber = value;
          input.dispatchEvent(new Event('input', {bubbles: true}));
        }""", value)

    def release_drag(value):
        strength.evaluate("""(input, value) => {
          input.valueAsNumber = value;
          input.dispatchEvent(new PointerEvent('pointerup', {bubbles: true, isPrimary: true, pointerId: 1}));
          input.dispatchEvent(new Event('change', {bubbles: true}));
        }""", value)

    begin_drag(77)
    feedback = page.locator(".wp-listening-heading .wp-balance-feedback")
    expect(feedback).to_have_css("opacity", "1")
    assert page.evaluate("strengthRequests.length") == 0
    release_drag(77)
    expect(feedback).to_have_css("opacity", "0")
    first = page.evaluate("strengthRequests[0]")
    assert first["value"] == 77
    send(type="state", state=original)
    expect(strength).to_have_value("77")

    # This pair reconnects in Adaptive mode and reports a different strength.
    new_connection = old_connection + 1
    send(type="state", state={**original, "connectionId": new_connection, "adaptiveStrength": 24})
    expect(strength).to_have_value("24")
    assert first["connectionId"] == old_connection
    send(type="settings", id=pair, connectionId=old_connection, settings={"adaptiveStrength": 77})
    send(type="adaptiveStrengthResult", id=pair, connectionId=old_connection, request=first["request"], status="unconfirmed")
    expect(strength).to_have_value("24")

    begin_drag(82)
    next_connection = new_connection + 1
    send(type="state", state={**original, "connectionId": next_connection, "adaptiveStrength": 35})
    expect(strength).to_have_value("35")
    release_drag(82)
    expect(strength).to_have_value("35")
    assert page.evaluate("strengthRequests.length") == 1

    strength.press("ArrowRight")
    newest = page.evaluate("strengthRequests.at(-1)")
    assert newest["connectionId"] == next_connection and newest["value"] == 36, newest
    send(type="adaptiveStrengthResult", id=pair, connectionId=old_connection, request=newest["request"], status="failed")
    expect(strength).to_have_value("36")
    send(type="settings", id=pair, connectionId=next_connection, settings={"adaptiveStrength": 36})
    send(type="adaptiveStrengthResult", id=pair, connectionId=next_connection, request=newest["request"], status="confirmed")
    expect(strength).to_have_value("36")
    assert not errors, errors
    page.close()


def device_switch(browser, web, hardware):
    host = MAIN_HOST.replace(
        "const send = (data) => receive?.({ data: structuredClone(data) });",
        """const send = (data) => {
          if (data.type === 'init') window.initialSnapshot = structuredClone(data);
          if (data.type === 'micSetup') window.lastMicSetup = structuredClone(data);
          receive?.({data: structuredClone(data)});
        }; window.fixture = send;""",
    ).replace(
        "postMessage: (command) => queueMicrotask(() => onCommand(command)),",
        """postMessage: command => {
          (window.commands ||= []).push(command);
          if (command.type === 'setListeningMode' || (window.deferMic && command.type === 'watchMicSetup') ||
              (window.deferConnectionCheck && command.type === 'readConnectionCheck') ||
              (window.deferConnect && ['connect', 'cancel', 'disconnect'].includes(command.type))) return;
          queueMicrotask(() => onCommand(command));
        },""",
    )
    page, errors = open_page(browser, web, host)
    page.wait_for_function("window.initialSnapshot?.state")
    initial = page.evaluate("initialSnapshot")
    pro = initial["devices"][0]
    base_state = initial["state"]
    max_caps = ["listeningMode", "singleBattery"]
    max_pair = {**initial["devices"][1], "name": "Max test pair", "model": "AirPods Max 1", "conn": "connected",
                "caps": max_caps, "stereoMicSupported": False}

    def send(**message):
        page.evaluate("message => window.fixture(message)", message)

    def attach(device, state):
        send(type="devices", devices=[device], attached=device["id"])
        send(type="state", state=state)

    # Mode reports from an earlier click or a different set of earbuds cannot move the control.
    page.locator('label:has(input[name=nc][value=transparency])').click()
    page.locator('label:has(input[name=nc][value=noiseCancellation])').click()
    requests = page.evaluate("commands.filter(command => command.type === 'setListeningMode')")
    assert len(requests) == 2, requests
    send(type="listeningMode", id=pro["id"], connectionId=base_state["connectionId"],
         request=requests[0]["request"], listeningMode="transparency")
    expect(page.locator('input[name=nc][value=noiseCancellation]')).to_be_checked()
    send(type="listeningMode", id=pro["id"], connectionId=base_state["connectionId"],
         request=requests[1]["request"], listeningMode="noiseCancellation")
    send(type="listeningMode", id=max_pair["id"], connectionId=base_state["connectionId"], listeningMode="transparency")
    expect(page.locator('input[name=nc][value=noiseCancellation]')).to_be_checked()
    send(type="settings", id=max_pair["id"], settings={"allowOff": True})
    expect(page.locator('label:has(input[name=nc][value=off])')).to_be_hidden()

    # An already-linked second pair is selectable. The Cancel button stays a
    # cancel even after the control channel opens but before it becomes ready.
    page.evaluate("window.deferConnect = true")
    send(type="devices", devices=[pro, {**max_pair, "conn": "available"}], attached=pro["id"])
    page.locator("button.wp-devswitch").click()
    page.get_by_role("menuitemradio", name="Max test pair Available on this PC").click()
    page.get_by_role("button", name="Open controls", exact=True).click()
    assert page.evaluate("commands.findLast(c => c.type === 'connect').id") == max_pair["id"]
    send(type="devices", devices=[pro, {**max_pair, "conn": "connecting"}], attached=pro["id"])
    cancel = page.get_by_role("button", name="Cancel", exact=True)
    expect(cancel).to_be_visible()
    send(type="devices", devices=[{**pro, "conn": "available"}, max_pair], attached=max_pair["id"])
    send(type="state", state={**base_state, "caps": max_caps, "ready": False, "checking": True})
    cancel.click()
    assert page.evaluate("commands.findLast(c => c.type === 'cancel').id") == max_pair["id"]
    assert not page.evaluate("commands.some(c => c.type === 'disconnect')")
    attach(pro, base_state)

    page.keyboard.press("Control+k")
    search = page.locator(".wp-find input")
    search.fill("voice enhancemen")
    expect(page.locator(".wp-find__option").first).to_contain_text("Microphone")
    page.locator(".wp-find__option").first.evaluate("row => window.firstSearchRow = row")
    search.fill("voice enhancement")
    assert page.locator(".wp-find__option").first.evaluate("row => row === window.firstSearchRow")
    attach(max_pair, {**base_state, "caps": max_caps, "listeningMode": "transparency"})
    expect(search).to_have_value("voice enhancement")
    expect(page.locator(".wp-find__option")).to_have_count(0)
    search.press("Escape")

    attach(pro, base_state)
    page.locator('[data-destination="micSetup"]').click()
    record = page.get_by_role("button", name="Record sample", exact=True)
    expect(record).to_be_enabled()
    old_route = page.evaluate("lastMicSetup")
    page.evaluate("window.deferMic = true")
    attach(max_pair, {**base_state, "caps": max_caps, "listeningMode": "transparency"})
    page.wait_for_function("old => commands.some(c => c.type === 'watchMicSetup' && c.value && c.request > old)",
                           arg=old_route["watchRequest"])
    expect(record).to_be_disabled()
    send(**old_route)
    expect(record).to_be_disabled()
    expect(page.locator("#micSelectedInput")).to_have_text("Max test pair")
    new_request = page.evaluate("commands.findLast(c => c.type === 'watchMicSetup' && c.value).request")
    send(**{**old_route, "watchRequest": new_request, "targetId": "max-mic", "target": "Max test pair"})
    expect(record).to_be_enabled()

    page.locator('[data-destination="home"]').click()
    send(type="devices", devices=[{**pro, "conn": "attachFailed"}, max_pair], attached=max_pair["id"])
    page.locator("button.wp-devswitch").click()
    page.get_by_role("menuitemradio", name=re.compile(re.escape(pro["name"]))).click()
    failed = page.locator(".wp-hero--offline")
    expect(failed.get_by_role("status")).to_have_text("AirPods controls couldn’t connect.")
    expect_images(failed.locator(".wp-offline-buds img:visible"), art_files(hardware, "AirPods Pro 3", ("left", "right")))
    failed.get_by_role("button", name="Retry controls").click()
    assert page.evaluate("commands.findLast(c => c.type === 'connect').id") == pro["id"]
    assert not page.evaluate("commands.some(c => c.type === 'disconnect' || c.type === 'reconnect')")
    expect(page.locator(".wp-overview-dashboard")).to_be_hidden()
    expect(page.locator(".wp-activity")).to_be_hidden()

    page.evaluate("window.deferConnectionCheck = true")
    recovery = page.locator(".wp-recovery")
    assert not page.evaluate("commands.some(c => c.type === 'readConnectionCheck')")
    recovery.get_by_text("Troubleshooting", exact=True).click()
    check = recovery.locator(".wp-connection-check")
    expect(check.get_by_role("button", name="Checking…")).to_be_disabled()
    # The button starts disabled, even before the browser delivers 'toggle'.
    # Wait for the outbound request itself before sending the deferred reply.
    until = time.monotonic() + 4
    while not (requests := page.evaluate("commands.filter(c => c.type === 'readConnectionCheck')")):
        assert time.monotonic() < until, "Opening Troubleshooting did not request a check"
        page.wait_for_timeout(20)
    assert len(requests) == 1, requests
    request = requests[0]
    assert request["id"] == pro["id"], request
    send(type="connectionCheck", request=request["request"], service="running", serviceVersion="",
         connected=False, knownEndpoints=True, playback="Speakers", callInput=None, callOutput=None)
    expect(check.get_by_role("heading", name="AirPods controls are disconnected")).to_be_visible()
    check.get_by_text("Connection details", exact=True).click()
    expect(check.locator("dd").nth(1)).to_have_text("Disconnected")
    expect(check.get_by_role("button", name="Check again")).to_be_enabled()
    page.clock.install()
    check.get_by_role("button", name="Check again").click()
    page.clock.fast_forward(5200)
    expect(check.get_by_text("The check took too long. Try again.")).to_be_visible()
    expect(check.get_by_text("Speakers", exact=True)).to_be_visible()
    expect(check.locator(".wp-check-refresh time")).to_contain_text("Last checked")
    expect(check.get_by_role("button", name="Check again")).to_be_enabled()
    check.get_by_role("button", name="Check again").click()
    newest = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck')")
    now = int(time.time() * 1000)
    result = dict(type="connectionCheck", request=newest["request"], service="running", serviceVersion="",
                  connected=False, knownEndpoints=True, playback="Windows speakers", callInput=None, callOutput=None,
                  events=[
                      {"kind": "motionMissing", "time": now - 1000, "ageSeconds": 1, "count": 3},
                      {"kind": "controlsReady", "time": now - 3000, "ageSeconds": 3, "count": 1},
                      {"kind": "micOff", "time": now - 4000, "ageSeconds": 4, "count": 1},
                      {"kind": "micStop", "time": now - 4263, "ageSeconds": 4, "count": 1},
                  ])
    send(**result)
    send(**{**result, "request": request["request"], "connected": True, "playback": "Previous output"})
    expect(check.locator("dd").nth(1)).to_have_text("Disconnected")
    expect(check.get_by_text("Windows speakers", exact=True)).to_be_visible()
    expect(check.get_by_text("The check took too long. Try again.")).to_be_hidden()
    recent = check.locator(".wp-connection-events")
    recent.locator("summary").click()
    expect(recent.locator("li").first).to_contain_text("No motion data arrived · 3 times")
    expect(recent.locator("time")).to_have_count(4)
    expect(recent.locator("li").nth(2)).to_contain_text("Mic stop acknowledged in 263 ms")
    recovery.get_by_role("button", name="Connection report").click()
    report = page.locator(".wp-report")
    page.wait_for_function("id => commands.findLast(c => c.type === 'readConnectionCheck')?.request > id", arg=newest["request"])
    report_request = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck').request")
    send(**{**result, "request": report_request})
    expect(report).to_have_attribute("open", "")
    expect(report.locator("textarea")).to_have_value(re.compile(r"1s before check · No motion data arrived · 3 times"))
    assert pro["name"] not in report.locator("textarea").input_value()
    advanced = page.locator(".wp-advanced-page .wp-connection-check")
    feed = page.locator(".wp-advanced-page .wp-device-api")
    feed.locator("summary").click()
    send(type="deviceFeed", enabled=False, unavailable=False)
    expect(feed.locator(".wp-api-example")).to_be_hidden()
    feed.locator("input").check()
    assert page.evaluate("commands.findLast(c=>c.type==='setDeviceFeed').value") is True
    send(type="deviceFeed", enabled=True, unavailable=False)
    expect(feed.get_by_text("Parity.Device.v1", exact=True)).to_be_visible()
    feed.locator("input").uncheck()
    send(type="deviceFeed", enabled=False, unavailable=False)
    expect(feed.locator(".wp-api-example")).to_be_hidden()
    feed.locator("summary").click()
    textarea = report.locator("textarea")
    queue_row = advanced.locator("dl > div").filter(has_text="Last playback through Parity")
    send(type="spatialPlaybackSummary", id=pro["id"], summary=None)
    expect(queue_row).to_contain_text("No playback session has finished")
    expect(textarea).to_have_value(re.compile("No playback session has finished"))
    send(type="spatialPlaybackSummary", id=pro["id"], summary={"shortGaps": 0, "discardedFrames": 0})
    expect(queue_row).to_contain_text("No short gaps or discarded frames detected")
    expect(textarea).to_have_value(re.compile("No short gaps or discarded frames detected"))
    send(type="spatialPlaybackSummary", id=max_pair["id"], summary={"shortGaps": 7, "discardedFrames": 99})
    send(type="spatialPlaybackSummary", id=pro["id"], summary={"shortGaps": 1, "discardedFrames": 48})
    expect(textarea).to_have_value(re.compile("1 queue gap of 100 ms or less · 48 audio frames discarded"))
    expect(queue_row).to_contain_text("1 queue gap of 100 ms or less")
    saved_report = textarea.input_value()
    advanced.get_by_role("button", name="Check again").click()
    expect(textarea).to_have_value(saved_report)
    page.clock.fast_forward(5200)
    expect(advanced.get_by_text("The check took too long. Try again.")).to_be_visible()
    expect(textarea).to_have_value(saved_report)

    def checked(**overrides):
        advanced.get_by_role("button", name="Check again").click()
        seq = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck').request")
        send(**{**result, "request": seq, "connected": True, "events": [], **overrides})

    # Presence and friendly names are separate. A support report reveals neither
    # the headset name nor the names of someone's Windows audio endpoints.
    checked(serviceProvider="Parity", serviceVersion="0.33.0.0", windowsBuild=26100, adapter="0BDA:0852",
            stereoRestart={"stage": "Media", "ageSeconds": 4, "elapsedMs": 137}, callInputKind="stereo")
    expect(advanced.get_by_text("Windows sent audio after 137 ms", exact=True)).to_be_visible()
    expect(advanced.get_by_text("0BDA:0852", exact=True)).to_be_visible()
    expect(textarea).to_have_value(re.compile(r"After mic stop: Media at \+137 ms"))
    diagnostics = textarea.input_value()
    assert "Parity 0.33.0.0" in diagnostics and "USB adapter: 0BDA:0852" in diagnostics and "Windows build: 26100" in diagnostics
    assert "Call mic route: AirPods stereo mic" in diagnostics and pro["id"] not in diagnostics
    checked(serviceProvider="WPods", serviceVersion="0.4.5", adapter="USB\\VID_1234&PID_9012\\PRIVATE",
            stereoRestart={"stage": "Media", "ageSeconds": 4, "elapsedMs": 137})
    expect(advanced.get_by_text("After mic use", exact=True)).to_be_hidden()
    expect(textarea).to_have_value(re.compile("WPods 0.4.5"))
    assert "PRIVATE" not in textarea.input_value() and "After mic stop" not in textarea.input_value()
    checked(serviceProvider="Parity", serviceVersion="OWNER", adapter="0BDA:0852\\SERIAL",
            stereoRestart={"stage": "PRIVATE", "ageSeconds": 2, "elapsedMs": 25})
    expect(advanced.get_by_text("USB adapter", exact=True)).to_be_hidden()
    assert not any(s in textarea.input_value() for s in ("PRIVATE", "OWNER", "SERIAL"))
    checked(playback=None, callInput=None, callMuted=True, callOutput="Private office headset",
            endpoints={"playback": True, "callInput": True, "callOutput": True})
    expect(advanced.get_by_role("heading", name="The default call microphone is muted")).to_be_visible()
    expect(advanced.get_by_text("Unnamed audio device · muted", exact=True)).to_be_visible()
    expect(textarea).to_have_value(re.compile(r"Default call input: muted\nDefault call output: available"))
    assert "Private office headset" not in textarea.input_value()
    page.evaluate("""Object.defineProperty(navigator, 'clipboard', { configurable: true, value: {
        writeText: async text => { window.copiedReport = text; }
    } })""")
    report.get_by_role("button", name="Copy report").click()
    expect(report.get_by_role("status")).to_have_text("Copied")
    report.get_by_role("button", name="Open GitHub").click()
    assert page.evaluate("commands.at(-1)") == {"type": "openIssueForm"}
    assert page.evaluate("window.copiedReport") == textarea.input_value()
    assert "48 audio frames discarded" in page.evaluate("window.copiedReport")
    page.evaluate("() => { navigator.clipboard.writeText = async () => { throw Error('Unavailable'); }; }")
    report.get_by_role("button", name="Copy report").click()
    expect(textarea).to_be_focused()
    expect(report.get_by_role("status")).to_have_text("Press Ctrl+C to copy.")
    assert textarea.evaluate("e => e.selectionStart === 0 && e.selectionEnd === e.value.length")

    checked(playback=None, endpoints={"playback": False, "callInput": False, "callOutput": False})
    expect(advanced.get_by_role("heading", name="Default playback device unavailable")).to_be_visible()
    advanced.get_by_role("button", name="Open Sound settings").click()
    assert page.evaluate("commands.at(-1).type") == "openSoundSettings"
    checked(playback=None, knownEndpoints=False)
    expect(advanced.get_by_text("Parity couldn’t identify the default Windows playback device.")).to_be_visible()
    checked(playback=None, knownEndpoints=True)  # An older host could omit the name of an active output.
    expect(textarea).to_have_value(re.compile(r"Default playback device: unknown"))
    checked(endpoints={"playback": True, "callInput": False, "callOutput": False})
    expect(advanced.get_by_role("heading", name="AirPods controls are connected")).to_be_visible()
    expect(advanced.get_by_text("Windows playback is set to Windows speakers.")).to_be_visible()
    checked(virtualDefaultOutsideParity=True)
    expect(advanced.get_by_role("heading", name="Windows is using virtual speakers")).to_be_visible()
    checked(connected=False, service="appOnly")
    advanced.get_by_role("button", name="Open Bluetooth settings").click()
    assert page.evaluate("commands.at(-1).type") == "openBluetoothSettings"

    previous = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck').request")
    attach(max_pair, {**base_state, "caps": max_caps})
    expect(advanced.get_by_role("heading", name="Checking the connection…")).to_be_visible()
    changed_pair = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck')")
    assert changed_pair["id"] == max_pair["id"] and changed_pair["request"] > previous
    expect(textarea).to_have_value(re.compile("7 queue gaps of 100 ms or less · 99 audio frames discarded"))
    send(type="spatialPlaybackSummary", id=pro["id"], summary={"shortGaps": 45, "discardedFrames": 678})
    assert "678 audio frames" not in textarea.input_value()
    send(**{**result, "request": previous})
    expect(textarea).to_have_value(re.compile(r"no completed check"))
    expect(advanced.locator(".wp-check-refresh time")).to_be_hidden()
    page.clock.fast_forward(5200)
    expect(advanced.get_by_role("heading", name="No check result yet")).to_be_visible()
    send(**{**result, "request": changed_pair["request"], "connected": True, "playback": "Second pair output"})
    expect(advanced.get_by_text("Windows playback is set to Second pair output.")).to_be_visible()
    # Distinguish link health from audible playback, without identifying a device by its name.
    send(type="outputRoute", id=max_pair["id"], otherOutput="Monitor", defaultOutput={"name": "Monitor", "onPair": False})
    checked(playback="Monitor", playbackOnPair=False, endpoints={"playback": True, "callInput": False, "callOutput": False})
    expect(advanced.get_by_role("heading", name="Windows is playing through another output")).to_be_visible()
    use_pair = advanced.get_by_role("button", name="Use AirPods for playback")
    expect(use_pair).to_be_visible()
    assert "Monitor" not in textarea.input_value()
    before_switch = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck').request")
    send(type="outputRoute", id=max_pair["id"], otherOutput=None,
         defaultOutput={"name": "Current device", "onPair": True, "silence": "muted"})
    expect(use_pair).to_be_hidden()
    expect(advanced.get_by_role("button", name="Checking…")).to_be_disabled()
    after_switch = page.evaluate("commands.findLast(c => c.type === 'readConnectionCheck').request")
    assert after_switch > before_switch
    send(**{**result, "request": after_switch, "connected": True, "playbackOnPair": True, "playbackSilence": "muted"})
    expect(advanced.get_by_role("heading", name="Playback is muted")).to_be_visible()
    checked(playbackOnPair=True, playbackSilence="zeroVolume")
    expect(advanced.get_by_role("heading", name="Volume is at 0%")).to_be_visible()
    assert "yes (0% volume)" in textarea.input_value()
    send(type="devices", devices=[{**pro, "conn": "attachFailed"}], attached=None)
    expect(advanced.get_by_role("heading", name="Checking the connection…")).to_be_visible()
    page.locator(".wp-content-back").click()
    troubleshoot = recovery.locator(".wp-connection-disclosure > summary")
    expect(troubleshoot).to_be_focused()
    expect(recovery.locator("details").first).not_to_have_attribute("open", "")
    troubleshoot.press("Enter")
    expect(check.get_by_role("button", name="Checking…")).to_be_disabled()
    attach(pro, base_state)
    expect(recovery).to_be_hidden()
    expect(page.get_by_role("button", name="Disconnect", exact=True)).to_be_visible()
    # The title can receive focus while the new connection is still initializing.
    expect(page.locator(".wp-hero :is(.wp-devswitch, .wp-hero__actions button):focus")).to_have_count(1)
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit("Pass the desktop directory extracted by Parity Setup --verify-package and optionally --media-only, --bundled or a reference artwork ZIP.")
    stage = Path(sys.argv[1]).resolve()
    if not (stage / "parity-installed.json").is_file():
        raise SystemExit("Expected a desktop directory extracted by Setup.")
    web = stage / "web"
    mode = sys.argv[2] if len(sys.argv) == 3 else None
    artwork = packaged_artwork(stage)
    if mode == "--media-only":
        sys.exit(0)
    if mode and mode != "--bundled":
        verify_artwork(web, Path(mode))
    hardware = artwork["hardware"]
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        overview(browser, web, hardware)
        unidentified_artwork(browser, web, hardware, artwork["waiting"])
        nearby(browser, web, artwork["popups"])
        overview_motion_handoff(browser, web, artwork["waiting"]["AirPods Pro 3"]["intro"])
        overview_registration(browser, stage / "web")
        everyday_playback(browser, web)
        quick_controls(browser, web)
        quick_controls_suspension(browser, web)
        mode_continuity(browser, web)
        onboard_equalizer(browser, stage / "web")
        audio_workspaces(browser, stage / "web")
        audio_recovery_ux(browser, stage / "web")
        playback_recovery_ux(browser, stage / "web")
        playback_follow_ux(browser, stage / "web")
        navigation_ux(browser, stage / "web")
        pairing_handoff(browser, stage / "web")
        motion_feedback(browser, stage / "web")
        pc_equalizer(browser, stage / "web")
        docked_batteries(browser, stage / "web")
        device_information(browser, stage / "web")
        listening_mode_reconnect(browser, stage / "web")
        adaptive_strength_reconnect(browser, stage / "web")
        device_switch(browser, web, hardware)
    print(f"Packaged UI passed first run, offline recovery, battery artwork, listening modes, and Nearby for {len(MODELS)} model profiles.")
