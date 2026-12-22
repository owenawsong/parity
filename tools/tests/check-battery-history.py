"""Battery inspector and estimate interactions against the simulated desktop host."""

import re
import runpy
import sys
from pathlib import Path

from playwright.sync_api import expect, sync_playwright


helpers = runpy.run_path(str(Path(__file__).with_name("check-packaged-ui.py")))
host = helpers["MAIN_HOST"].replace(
    "const send = (data) => receive?.({ data: structuredClone(data) });",
    "const send = data => { if (data.type === 'init') window.fixtureDevices = structuredClone(data.devices); "
    "receive?.({data: structuredClone(data)}); }; window.inject = send;",
)
fixture = """() => {
    window.series = (start, count=13, offset=0) => Array.from({length:count}, (_,i)=>({
        at: Date.now() - (count-1-i)*300000 + offset,
        pct:start-i, low:start-i, high:start-i,
        charging:false, chargedAt:null, source:'device'
    }));
    window.historyFixture = (overrides={}) => inject({type:'batteryHistory', id:'pro',
        part:'left', enabled:true, target:0, bothTarget:0,
        points:series(90), otherBudPoints:series(50).filter((_,i)=>i!==11), ...overrides});
    historyFixture();
}"""


def exercise(browser, web, shots, width, theme="dark", forced=False):
    page, errors = helpers["open_page"](browser, web, host, width=width)
    if theme == "light":
        page.evaluate("inject({type:'prefs',theme:'light'})")
    if forced:
        page.emulate_media(forced_colors="active")
    page.clock.install()
    page.locator(".wp-hero button.wp-battery[data-part=left]:visible").click()
    root = page.locator(".wp-charge-page")
    expect(root).to_be_visible()
    alert = page.locator("#history-alert")
    both = page.locator("#history-both")
    expect(alert).to_have_accessible_name("Left earbud")
    expect(both).to_have_accessible_name("Both earbuds")
    alert.select_option("90")
    both.select_option("80")
    expect(alert).to_have_value("90")
    expect(both).to_have_value("80")
    page.locator(".wp-body").evaluate("el => el.scrollTop=0")
    page.evaluate(fixture)

    graph = page.locator(".wp-charge-chart__input")
    estimate = page.locator(".wp-charge-estimate")
    latest = page.locator(".wp-charge-latest")
    navigation = page.locator(".wp-charge-chart__navigation")
    navigation_height = navigation.bounding_box()['height']
    expect(estimate.get_by_text("Right likely to reach 10% first")).to_be_visible()
    expect(estimate.locator(".wp-charge-pair-estimate > strong")).to_be_hidden()
    expect(estimate.locator(".wp-charge-forecast-item > strong")).to_have_text(["4h 45m – 6h 45m", "2h – 2h 45m"])
    expect(estimate.get_by_text("Left earbud")).to_be_visible()
    expect(estimate.get_by_text("Right earbud")).to_be_visible()
    expect(latest).to_be_hidden()
    expect(graph).to_have_attribute("aria-valuetext", re.compile("Left 78%, Right 38%"))
    scale = page.locator(".wp-charge-chart__scale span")
    expect(scale).to_have_text(["100%", "65%", "30%"])
    plot_top = graph.bounding_box()["y"]
    expect(page.locator(".wp-charge-reading-label")).to_have_text("Left earbud · Latest reading")
    assert page.locator(".wp-body").evaluate("el => el.scrollWidth <= el.clientWidth")

    suffix = f"{width}-{theme}" + ("-forced" if forced else "")
    if shots:
        page.screenshot(path=shots / f"battery-{suffix}.png", animations="disabled")

    page.get_by_role("button",name="Previous reading").click()
    expect(latest).to_be_visible()
    assert navigation.bounding_box()['height'] == navigation_height
    expect(graph).to_have_attribute("aria-valuetext", re.compile("No matching reading"))
    expect(graph.locator(".wp-charge-chart__peer")).to_be_hidden()
    expect(page.locator(".wp-charge-compare span").last).to_have_text("Right —")
    assert abs(graph.bounding_box()["y"] - plot_top) <= 1
    expect(page.locator(".wp-charge-reading-label")).to_have_text("Left earbud · Selected reading")
    expect(page.locator(".wp-charge-stepper span")).to_have_text("12 of 13")
    page.get_by_role("button",name="Next reading").click()
    expect(graph).to_be_focused()
    expect(latest).to_be_hidden()
    graph.press("Home")
    expect(page.locator(".wp-charge-stepper span")).to_have_text("1 of 13")
    page.get_by_role("button",name="Back to latest").click()
    expect(graph).to_be_focused()
    expect(latest).to_be_hidden()
    expect(page.locator(".wp-charge-stepper span")).to_have_text("13 of 13")
    expect(latest).to_be_hidden()

    # An overlapping pair still needs its combined uncertainty interval.
    page.evaluate("historyFixture({otherBudPoints:series(88)})")
    expect(estimate.get_by_text("Until either earbud reaches 10%")).to_be_visible()
    expect(estimate.locator(".wp-charge-pair-estimate > strong")).to_be_visible()
    box = graph.bounding_box()
    page.mouse.move(box['x'] + 1, box['y'] + box['height']/2)
    page.mouse.down()
    expect(page.locator(".wp-charge-stepper span")).to_have_text("1 of 13")
    page.mouse.move(box['x'] + box['width'] - 1, box['y'] + box['height']/2)
    page.mouse.up()
    expect(page.locator(".wp-charge-stepper span")).to_have_text("13 of 13")

    # An unmatched companion has an independent estimate, but no pair summary.
    page.evaluate("historyFixture({points:series(90,4), otherBudPoints:series(50,13,-61000)})")
    expect(estimate).to_be_visible()
    expect(estimate.locator(".wp-charge-pair-estimate")).to_be_hidden()
    expect(estimate.get_by_text("No current estimate")).to_be_visible()
    expect(graph).to_have_attribute("aria-valuetext", re.compile("No matching reading"))
    page.evaluate("historyFixture({points:[], otherBudPoints:series(50)})")
    expect(estimate).to_be_visible()
    expect(estimate.get_by_text("No recent report")).to_be_visible()
    expect(graph).to_be_hidden()
    page.evaluate("historyFixture({points:series(90,4), otherBudPoints:series(50,13,-61000)})")
    page.clock.fast_forward(610000)
    expect(estimate).to_be_hidden()
    expect(page.locator(".wp-charge-reading-label")).to_have_text("Left earbud · Last reported")
    expect(page.get_by_text("A newer battery report is needed for an estimate.")).to_be_visible()

    # A separated charge run may be inspected without losing the full-day view.
    page.evaluate("""historyFixture({points:[{...series(80,1)[0], at:Date.now()-8640000}, ...series(90)], otherBudPoints:[]})""")
    expect(page.locator(".wp-charge-compare")).to_be_hidden()
    expect(scale).to_have_text(["100%", "80%", "60%"])
    page.get_by_role("button",name="Zoom to latest readings").click()
    expect(scale).to_have_text(["100%", "85%", "70%"])
    expect(page.locator(".wp-charge-card__top > :last-child")).to_have_text("Latest run")
    expect(graph).to_have_attribute("aria-valuemax", "13")
    page.get_by_role("button",name="Show all readings").click()
    expect(graph).to_have_attribute("aria-valuemax", "14")
    expect(page.locator(".wp-charge-card__top > :last-child")).to_have_text("Last 24 hours")

    if shots and width == 520 and theme == "dark" and not forced:
        page.locator(".wp-charge-alerts").scroll_into_view_if_needed()
        page.screenshot(path=shots / "battery-alerts.png", animations="disabled")

    page.evaluate("historyFixture({points:[], otherBudPoints:[], enabled:false})")
    expect(graph).to_be_hidden()
    expect(page.get_by_text("History is off for this pair")).to_be_visible()
    expect(alert).to_be_visible()
    page.get_by_role("radio",name="Case",exact=True).check()
    expect(alert).to_have_accessible_name("Case")
    expect(both).to_be_hidden()
    page.evaluate("historyFixture({part:'case', points:[], otherBudPoints:null})")
    expect(page.get_by_text("No readings yet")).to_be_visible()
    expect(page.get_by_text("Open the case near your PC with an AirPod inside to check its charge.")).to_be_visible()
    if shots and width == 520 and theme == "dark" and not forced:
        page.locator(".wp-body").evaluate("el => el.scrollTop=0")
        page.screenshot(path=shots / "battery-empty.png", animations="disabled")
    page.evaluate("historyFixture({part:'case', points:[{...series(0,1)[0], source:'saved', charging:null}], otherBudPoints:null})")
    expect(page.locator(".wp-charge-number")).to_have_text("0%")
    expect(page.get_by_text("Last saved case reading")).to_be_visible()
    expect(page.locator(".wp-charge-reading-label")).to_have_text("Case · Last reported")

    page.get_by_role("radio",name="Right",exact=True).check()
    expect(alert).to_have_accessible_name("Right earbud")
    page.evaluate("""() => {
        const charge = n => series(n,7).map((p,i) => ({...p, pct:n+i*5, low:n+i*5, high:n+i*5,
            charging:true, chargedAt:p.at, source:'case'}));
        historyFixture({part:'right', points:charge(40), otherBudPoints:charge(20)});
    }""")
    expect(estimate.get_by_text("Left likely to reach 80% last")).to_be_visible()
    expect(estimate.locator(".wp-charge-pair-estimate > strong")).to_be_hidden()
    expect(estimate.get_by_text("Charging can slow above 80%.")).to_be_visible()
    expect(estimate.locator(".wp-charge-forecast-item").first.get_by_text("Left earbud")).to_be_visible()
    expect(estimate.locator(".wp-charge-forecast-item").last.get_by_text("Right earbud")).to_be_visible()
    if shots and width == 520 and theme == "dark" and not forced:
        page.locator(".wp-body").evaluate("el => el.scrollTop=0")
        page.screenshot(path=shots / "battery-charging.png", animations="disabled")

    # Docked reports can remain current after disconnect; a device-only
    # runtime projection must disappear even with a recent timestamp.
    page.evaluate("inject({type:'devices', devices:fixtureDevices.map(d=>({...d,conn:'notConnected'})), attached:null})")
    expect(estimate.get_by_text("Left likely to reach 80% last")).to_be_visible()
    page.evaluate("historyFixture({part:'right',points:series(75),otherBudPoints:series(60)})")
    expect(estimate).to_be_hidden()
    expect(graph).to_be_visible()
    expect(page.locator(".wp-charge-reading-label")).to_have_text("Right earbud · Last reported")
    expect(alert).to_have_accessible_name("Right earbud")
    if shots and width == 520 and theme == "dark" and not forced:
        page.locator(".wp-body").evaluate("el => el.scrollTop=0")
        page.screenshot(path=shots / "battery-offline.png", animations="disabled")

    page.locator('[data-destination="home"]').click()
    page.evaluate("window.postMessage({pairsidePreview:true,scenario:'max'},'*')")
    page.locator('.wp-hero button.wp-battery[data-part=max]:visible').click()
    expect(root.locator('fieldset.wp-seg')).to_be_hidden()
    expect(alert).to_have_accessible_name("Battery")
    expect(both).to_be_hidden()
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    web = Path(sys.argv[1]).resolve()
    screenshots = Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else None
    if screenshots:
        screenshots.mkdir(parents=True, exist_ok=True)
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", args=["--mute-audio"])
        for width in (375, 520, 900):
            exercise(browser, web, screenshots, width)
        exercise(browser, web, screenshots, 520, "light")
        exercise(browser, web, screenshots, 520, forced=True)
    print("Battery history passed chart selection, pair and individual estimates, freshness, alerts and capability states.")
