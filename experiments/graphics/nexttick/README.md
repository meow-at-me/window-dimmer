# First background tick on restore

Apply `git apply experiments/graphics/nexttick/restore.patch` to the
unmodified source in a disposable test checkout.

When a hidden magnifier returns at the same bounds, keep the immediate
invalidation and start its existing background dispatcher timer at zero.
The first tick restores the 33 ms interval before requesting a paint.
Pending paints can merge. Input and render work can delay the tick.
Hide, reset and disposal stop the same timer. A new source or changed
bounds start at 33 ms. No extra timer, thread or capture path is added.

Run the baseline and this change in both orders on the same VM. Keep
`--probe --strict` separate from `--observe`. Compare first colors,
regressions, and median and p95 protected restore times. Retain the
stationary redraw, input, focus and capture checks.
