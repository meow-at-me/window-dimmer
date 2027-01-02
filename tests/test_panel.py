"""Optional browser-level checks for the bundled UI, using an in-memory host."""
from pathlib import Path

from playwright.sync_api import expect, sync_playwright


PAGE = (Path(__file__).resolve().parents[1] / "ui" / "dist" / "index.html").as_uri()
BRIDGE = """
const state = window.state = {
  windows: [
    {id:1, app:"Chrome", title:"Research notes.pdf", level:60},
    {id:2, app:"Chrome", title:"A very long second window title ".repeat(6), level:100},
    {id:3, app:"KakaoTalk", title:"Design team", level:40},
    {id:4, app:"Media Player", title:"Track", level:80, icon:"data:image/png;base64,iVBORw0KGgo="},
  ], count:3, theme:"Light", dark:false, paused:false, settings:false, warning:"",
  wheel:"Alt + Shift", keys:"Ctrl + Alt", indicator:true, login:false,
}
window.chrome ??= {}
window.chrome.webview = {
  addEventListener(_, handler) { this.reply = () => handler({data:structuredClone(state)}) },
  postMessage({action, value, id, option}) {
    if (action === "settings") state.settings = true
    if (action === "back") state.settings = false
    if (action === "pause") state.paused = !state.paused
    if (action === "level") state.windows.find(w => w.id === id).level = value
    if (action === "theme") { state.theme = option; state.dark = option === "Dark" }
    if (action === "indicator") state.indicator = !!value
    if (action === "keys" || action === "wheel") state[action] = option
    if (action === "reset") state.windows.forEach(w => { w.level = 100 })
    this.reply()
  }
}
"""


def test_panel():
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", headless=True)
        page = browser.new_page(viewport={"width": 410, "height": 432})
        errors = []
        page.on("pageerror", lambda error: errors.append(str(error)))
        page.add_init_script(BRIDGE)
        page.goto(PAGE, wait_until="networkidle")
        sliders = page.get_by_role("slider")
        expect(sliders).to_have_count(4)
        expect(page.get_by_role("slider", name="Media Player — Track")).to_have_attribute("aria-valuenow", "80")
        expect(page.locator("li").last.locator("svg.lucide-app-window")).to_have_count(1)
        expect(sliders.first).to_have_attribute("aria-valuenow", "60")
        track = page.locator('[data-slot="slider-track"]').first.bounding_box()
        assert track["height"] == 4 and sliders.first.bounding_box()["width"] == 14
        assert page.locator('[data-slot="slider"]').first.bounding_box()["height"] == 24
        page.mouse.click(track["x"] + track["width"] * .5, track["y"] + 2)
        expect(sliders.first).to_have_attribute("aria-valuenow", "80")
        expect(sliders.nth(1)).to_have_attribute("aria-valuenow", "100")
        sliders.first.press("ArrowLeft")
        expect(sliders.first).to_have_attribute("aria-valuenow", "75")
        # A separate shortcut changes the level while the keyboard focus stays on the thumb.
        page.evaluate("state.windows[0].level = 120; window.chrome.webview.reply()")
        expect(sliders.first).to_have_attribute("aria-valuenow", "120")
        page.get_by_role("button", name="Reset Chrome").first.click()
        expect(sliders.first).to_have_attribute("aria-valuenow", "100")
        page.get_by_role("button", name="Pause dimming").click()
        expect(page.locator('[data-slot="slider"][data-disabled]')).to_have_count(4)
        page.get_by_role("button", name="Resume dimming").click()
        page.get_by_role("button", name="Settings").click()
        page.set_viewport_size({"width": 410, "height": 548})
        page.get_by_role("tab", name="Dark").click()
        expect(page.locator("html")).to_have_class("dark")
        page.get_by_role("switch", name="Show brightness indicator").click()
        expect(page.get_by_role("switch", name="Show brightness indicator")).not_to_be_checked()
        page.get_by_role("tablist", name="Mouse wheel").get_by_role("tab", name="Off").click()
        page.keyboard.press("Escape")
        expect(sliders).to_have_count(4)
        page.get_by_role("button", name="Reset all").click()
        expect(sliders.last).to_have_attribute("aria-valuenow", "100")
        page.evaluate("state.windows = []; window.chrome.webview.reply()")
        expect(sliders).to_have_count(0)
        expect(page.get_by_text("Open a window to adjust its brightness.")).to_be_visible()
        page.evaluate("""state.windows = Array.from({length:80},(_,i)=>({
            id:i+11,app:'Excel',title:'<b>Budget</b> • 한글 📊'.repeat(20),level:80}))
            window.chrome.webview.reply()""")
        expect(sliders).to_have_count(80)
        expect(page.locator("li b")).to_have_count(0)
        sliders.last.scroll_into_view_if_needed()
        sliders.last.press("Home")
        expect(sliders.last).to_have_attribute("aria-valuenow", "10")
        sliders.last.press("End")
        expect(sliders.last).to_have_attribute("aria-valuenow", "150")
        page.evaluate("state.windows.reverse(); window.chrome.webview.reply()")
        expect(sliders.first).to_have_attribute("aria-valuenow", "150")
        sliders.first.scroll_into_view_if_needed()
        center = sliders.first.bounding_box()
        page.mouse.move(center["x"] + 5, center["y"] + 5)
        page.mouse.down()
        page.mouse.move(center["x"] - 120, center["y"] + 5)
        page.evaluate("state.windows.shift(); window.chrome.webview.reply()")
        page.mouse.up()
        expect(sliders).to_have_count(79)
        expect(sliders.first).to_have_attribute("aria-valuenow", "80")
        page.evaluate("""state.warning='Both input methods are unavailable. Use the sliders.'
            state.wheel='Off'; state.keys='Off'; window.chrome.webview.reply()""")
        expect(page.get_by_role("alert")).to_be_visible()
        expect(page.locator("footer")).not_to_contain_text("Scroll")
        for width in [345, 410, 550]:
            page.set_viewport_size({"width": width, "height": 390})
            assert not page.evaluate("document.body.scrollWidth > window.innerWidth")
        assert not errors, errors
        browser.close()
        print("PASS shadcn controls, pointer, keyboard, resets, pause, themes and narrow layout")


if __name__ == "__main__":
    test_panel()
