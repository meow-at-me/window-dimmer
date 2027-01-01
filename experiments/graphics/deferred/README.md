# Start repaint timers after showing the host

Use the `repaint` suite in a disposable checkout. It copies the pulse
candidate into `src/Lightness.cs` and applies `timer.patch` to that copy.
The only change in `Shade.cs` is a call to `Present()` immediately after
the successful placement of a hidden host.

Compare with `pulse` on the same desktop in both orders. During a warm restore
the normal invalidation still happens in `Align`. The 33 ms timer and the
first high-resolution wait start immediately after the host is shown. This
takes dispatcher timer setup and thread-pool registration out of the interval
before Windows receives the show request. It also moves the three follow-up
requests a little later, so track original and mixed colors separately.

The change adds one Boolean and inexpensive visibility and parent queries.
It adds no handles, paints, waits or worker callbacks relative to `pulse`.
Both variants retain one timer handle per prepared brightening control.
The capture check, clipping, stacking, input flags and brightness curve are
unchanged. Only the UI thread touches the host and child. Stop cancels the
pending start on a failed placement, hide, pause, reset or disposal. The
generation check also rejects a previously queued callback after reuse.

The app still receives out-of-process events asynchronously. A restored
target may have been visible before it was possible to act. The experiment
cannot guarantee atomic presentation. Keep the strict first-color gate and
the independent capture, typing, focus and rapid restore checks.
