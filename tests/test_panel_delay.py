"""Edge checks for delayed level replies. Run after building ui/dist/index.html."""
from playwright.sync_api import expect, sync_playwright

if __package__:
    from .test_panel import BRIDGE, PAGE
else:
    from test_panel import BRIDGE, PAGE


HOST = BRIDGE + r"""
;(() => {
  const bridge = window.chrome.webview, state = window.state
  state.windows = [
    {id:1, app:"First", title:"Sample A", level:95},
    {id:2, app:"Second", title:"Sample B", level:80},
  ]
  state.ack = 0
  let receive, processed = 0
  const commands = [], changes = []
  function push(levels = null) {
    state.count = state.windows.filter(row => row.level !== 100).length
    receive({data:structuredClone({...state, windows:levels === null ? state.windows : null, levels})})
  }
  bridge.addEventListener = (_, handler) => { receive = handler }
  bridge.postMessage = command => {
    if (command.action === "ready") push()
    else if (command.action === "level") commands.push(structuredClone(command))
    else throw Error("Unexpected action " + command.action)
  }
  const view = () => Array.from(document.querySelectorAll("li"), row => [
    row.querySelector('[role="slider"]')?.getAttribute("aria-valuenow"),
    row.querySelector('button[aria-label^="Reset "]')?.textContent,
  ])
  // Retain intermediate DOM changes, including a snap back followed by recovery.
  new MutationObserver(() => changes.push(view())).observe(document, {
    subtree:true, childList:true, characterData:true, attributeFilter:["aria-valuenow"],
  })
  window.delay = {
    commands,
    reply({full = false, reject = false} = {}) {
      const command = commands[processed++]
      if (!command) throw Error("No queued level command")
      if (Number.isSafeInteger(command.seq)) state.ack = command.seq
      const row = state.windows.find(w => w.id === command.id)
      const levels = {}
      if (!reject && row && row.level !== command.value) levels[row.id] = row.level = command.value
      // Rejection and removal can advance ack without changing any level.
      push(full ? null : levels)
    },
    external(value) { state.windows[0].level = value; push({1:value}) },
    remove() { state.windows.shift(); push() },
    async sample() {
      await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))
      return [...changes.splice(0), view()]
    },
  }
})()
"""


def exercise(page, case, errors):
    sliders = page.get_by_role("slider")
    expect(sliders).to_have_count(2)

    def check(stage, *levels, steady=False):
        expected = [[str(n), f"{n}%"] for n in levels]
        samples = page.evaluate("delay.sample()")
        for seen in samples if steady else samples[-1:]:
            if seen != expected:
                errors.append(f"{stage} expected {expected}, saw {seen}")
                break

    def drag(*values):
        thumb = sliders.first.bounding_box()
        track = page.locator('[data-slot="slider-track"]').first.bounding_box()
        y = thumb["y"] + thumb["height"] / 2
        page.mouse.move(thumb["x"] + thumb["width"] / 2, y)
        page.mouse.down()
        for value in values:
            page.mouse.move(track["x"] + track["width"] * (value - 10) / 140, y)
            check(f"held at {value}", value, 80)

    check("initial", 95, 80)
    if case in ("drag", "return"):
        last = 125 if case == "drag" else 95
        drag(105, last)
        page.mouse.up()
        check("released before replies", last, 80, steady=True)
        page.evaluate("delay.reply()" if case == "drag" else "delay.reply({full:true})")
        check("earlier reply", last, 80, steady=True)
        page.evaluate("delay.reply({full:true})" if case == "drag" else "delay.reply()")
        check("final reply", last, 80, steady=True)
        return [(1, 105), (1, last)]
    if case == "arrows":
        sliders.first.press("ArrowRight")
        page.keyboard.press("ArrowRight")
        check("two keys before replies", 105, 80)
        page.evaluate("delay.reply()")
        check("first key reply", 105, 80, steady=True)
        page.evaluate("delay.reply()")
        check("second key reply", 105, 80, steady=True)
        return [(1, 100), (1, 105)]
    if case == "reject":
        drag(125)
        page.mouse.up()
        check("pending", 125, 80, steady=True)
        page.evaluate("delay.reply({reject:true})")
        check("empty delta after rejection", 95, 80)
        return [(1, 125)]
    if case == "external":
        sliders.first.press("ArrowRight")
        page.evaluate("delay.reply()")
        check("accepted", 100, 80)
        page.evaluate("delay.external(120)")
        check("external shortcut", 120, 80)
        page.keyboard.press("ArrowRight")
        page.evaluate("delay.reply()")
        check("next key with focus retained", 125, 80)
        return [(1, 100), (1, 125)]
    if case == "remove":
        drag(105)
        page.evaluate("delay.remove()")
        check("removed while held", 80)
        page.mouse.up()
        page.evaluate("delay.reply()")
        check("late reply to missing row", 80, steady=True)
        return [(1, 105)]
    if case == "two-rows":
        sliders.first.press("ArrowRight")
        sliders.last.press("ArrowRight")
        check("two pending rows", 100, 85)
        page.evaluate("delay.reply({full:true})")
        check("first row acknowledged", 100, 85, steady=True)
        page.evaluate("delay.reply()")
        check("both acknowledged", 100, 85, steady=True)
        return [(1, 100), (2, 85)]
    raise ValueError(case)


def test_panel_delay():
    cases = ("drag", "return", "arrows", "reject", "external", "remove", "two-rows")
    failed = []
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", headless=True)
        for case in cases:
            page = browser.new_page(viewport={"width": 410, "height": 432}, offline=True)
            errors = []
            page.on("pageerror", lambda error: errors.append(str(error)))
            page.add_init_script(HOST)
            messages = []
            try:
                page.goto(PAGE)
                expected = exercise(page, case, errors)
                messages = page.evaluate("delay.commands")
                sent = [(m["id"], m["value"]) for m in messages]
                if sent != expected:
                    errors.append(f"expected commands {expected}, got {sent}")
                # The baseline has no sequence numbers. Validate them whenever supplied.
                if any("seq" in m for m in messages):
                    previous = 0
                    for m in messages:
                        seq = m.get("seq")
                        if type(seq) is not int or not previous < seq < 2**53:
                            errors.append(f"invalid seq {seq} after {previous}")
                            break
                        previous = seq
            except Exception as error:
                errors.append(str(error))
            finally:
                page.close()
            print(f"DELAY {case} {'FAIL' if errors else 'PASS'} commands={messages}")
            if errors:
                failed.append(case)
                for message in errors:
                    print(f"  {message}")
        browser.close()
    print(f"DELAY passed={len(cases) - len(failed)}/{len(cases)} failed={failed}")
    if failed:
        raise AssertionError(f"Delayed response failures in {', '.join(failed)}")


if __name__ == "__main__":
    test_panel_delay()
