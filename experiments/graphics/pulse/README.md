# Restore repaint trial

Replace only `src/Lightness.cs` in a disposable Windows test checkout. Keep
`Shade.cs`, `Brightness.cs`, the original harness and the normal UI build.
Use the same restore, strict first-color, capture, input and focus checks
as the baseline.

An immediate paint can run while the restored application is still drawing.
This trial preserves the original first paint and adds up to three asynchronous
invalidations during a warm restore. Each follows a one-shot high-resolution
timer and runs on the existing dispatcher below input priority. Nominal offsets
are 0.5, 2 and 6 ms. Scheduling delays can increase those times. The Windows
timer resolution for other applications is unchanged.

The first two attempts skip a pending source repaint when the window just
below the host has matching bounds. The third asks the magnifier for a new
paint regardless of that flag. [GetUpdateRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getupdaterect)
is a hint only. An application can call BeginPaint before drawing, and GPU
presentation need not invalidate a GDI region. The source receives no
request to update, and no pixels are read into application memory.

Compare both the first incorrect color count and the time until correction.
A shorter interval still fails the first-color requirement if even one stale
or unadjusted sample appears. Also check handle growth after rapid minimization
and reset. Each warm control owns one idle timer handle and has at most one
scheduled wait. The original 33 ms redraw timer is unchanged.
