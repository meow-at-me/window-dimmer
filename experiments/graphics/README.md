# Brightening experiments

Use a fresh checkout of the same revision on a disposable Windows desktop
for each candidate. Keep the existing UI build and .NET 10 test harness.
Copy the selected file over `src/Lightness.cs` in that checkout only.

| Candidate | Change in `src/Shade.cs` |
| --- | --- |
| `dwm/Lightness.cs` | Keep the existing `_lightness.Align(target, frame)` call. |
| `mag/Lightness.cs` | Use `_lightness.Align(frame)` and insert `if (!visible) _lightness?.Present();` immediately before `_last = frame;`. |

## DWM and DirectComposition

A [DWM thumbnail](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ns-dwmapi-dwm_thumbnail_properties)
controls geometry and opacity. Blending a pixel with itself leaves it unchanged.
This trial requests a 1:1 thumbnail in a cloaked, capture-excluded layered
window owned by Window Dimmer. A [DirectComposition window wrapper](https://learn.microsoft.com/en-us/windows/win32/api/dcomp/nf-dcomp-idcompositiondesktopdevice-createsurfacefromhwnd)
feeds a clamped color matrix in the usual overlay. The proxy is required
because the wrapper expects a layered input. The target retains its own styles.

For channel `c` in 0–255 and host alpha `a = Shade.Alpha(level) / 255`,
the intended output is `(1-a)c + a min(255, 2c)`. Black and white remain
fixed. DWM controls whether the wrapper includes a live thumbnail.
An accepted COM call alone cannot establish this. The trial keeps the proxy
protected even when the synthetic color probe opts out on the output host.
Reject a missing or black thumbnail. Never remove protection to make it pass.

## Magnification

The host is [cloaked](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)
while Shade sets its final position. The magnifier drops its previous source,
rebinds at the new position, paints once and uncloaks without a timer wait.
The normal 33 ms timer runs only while shown. A synchronous paint does not
guarantee that the compositor has received the latest target pixels.

## Compare

After the normal UI build, run `dotnet build tests -c Release` and use
`dotnet run --project tests -c Release --no-build --` with each of the following
argument groups separately. Use the same order for the unmodified baseline.

- `--probe --strict` checks unchanged and alternating samples. At 125%, a
  neutral 128 patch should reach 160, and 96 should reach 120. A first sample
  of 144 before 160 or 136 before 120 is consistent with blending a new
  target pixel with the previous amplified pixel.
- `--restore` checks timing, layer identity, opacity and capture protection.
  Cloaking can leave the visibility flag set. Always compare pixel timing too.
- `--capture --edges --input --focus` checks exclusion, clipping and input.

Neither variant reads or saves frames. These experiments are screening tests,
and need independent pixel, input and capture checks before integration.
