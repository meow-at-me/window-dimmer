# Bounded magnifier reuse

Apply `git apply --ignore-space-change experiments/performance/bounded/boost.patch` in a disposable Windows checkout. Compare it with the same unpatched revision. Keep the renderer, wheel priority and capture policy matched.

The existing one hidden spare gets a 1×1 off-desktop binding during idle preparation. This tests whether the first native source call can move out of the first adjustment. Include preparation time in the results.

After an explicit `Set(target, 100)`, the visible host hides and its redraw timer stops. The old source is replaced immediately. The spare must report the requested off-desktop rectangle, which must miss every monitor. Failed parking discards the spare. Only one child can keep its dimensions for a quick return to the same HWND, process and thread. Its maximum area is 262,144 pixels with each side at most 1,024 pixels. One 32-bit image at that limit is 1 MiB. Actual graphics allocations may differ.

Eligibility lasts 300 ms. An idle timer shrinks the child to 1×1. The next adjustment also checks expiry in case the timer ran late. A target switch, pause or global reset shrinks the spare. The host stays hidden at 1×1. Every new brightening rechecks capture exclusion and binds the selected source before showing. The experiment leaves minimize, input dispatch and periodic repainting unchanged.

## Remote checks

- Compare prepared and cold first calls. The existing `--latency` loop uses global `Reset()`, so its repeat metric is a control. Add explicit 125 → 100 → 125 trials at 0, 80 and 450 ms on a 480×240 fixture. Report reset, reapply, first correct pixel and composition times separately.
- Change content at 100%, then alternate two equal-size windows with distinct markers. Include a larger window, a closed target, failed exclusion and a pause. Verify hidden source bounds, child size, correct first color and no visible layer at 100%. Source readback checks geometry only. A stale texture still disqualifies the variant.
- Measure input during preparation, rapid changes and delayed shrink. Check focus, capture, live text, restore colors, CPU and memory in both run orders. Reject a win that only moves a stall into preparation, cleanup or a different window.
