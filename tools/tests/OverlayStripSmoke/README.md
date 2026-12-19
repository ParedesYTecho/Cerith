# Overlay preview on the Cerith window

Right-click the Cerith tray icon with the widget visible, restored and unpinned.
Choose **Preview overlay on Cerith (sample data, 10 s)**. The menu cannot start
a preview over a hidden, minimized, pinned or unfocused owner. A cancelled
start explains the precondition on the next tray menu. Press **Esc**, change
focus or move the window to dismiss. Focused controls can consume Esc first.
With the second-screen panel open, the first unhandled press dismisses only
the preview. Release Esc and press it again to return to the widget. Compact follows the same order.
Reopening Cerith does not restore the preview.

**PREVIEW · SAMPLE DATA** labels every rendering. The numbers are fixed text,
not telemetry. The narrow design shows displayed FPS and frame time. At a
larger width it adds CPU and RAM. If the narrow plate would clip, nothing
is shown. It never turns on gaming, reads a game, requests foreground access,
persists a setting, subscribes to a metric or sends a sample to the recorder.

The hidden probe rendered both widths at 100% on a synthetic gradient.
These are sample controls, not captures of a running game or the desktop.

![Dark preview, narrow and wide](../../../docs/assets/overlay-preview-dark.png)

![Light preview, narrow and wide](../../../docs/assets/overlay-preview-light.png)

The [tray menu](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-trackpopupmenu#remarks)
still calls `SetForegroundWindow` on its owner before tracking a command,
as it did before this feature. Opening that menu can move focus to Cerith.
The preview checks the result; neither choosing it nor presenting its pixels
requests focus again. Failure to acquire it disables the preview command.

The preview draws the WinUI strip once, into a transparent bitmap. An external
owned popup receives those pixels via [UpdateLayeredWindow](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-updatelayeredwindow).
The popup is disabled and has [no activation, tool-window](https://learn.microsoft.com/windows/win32/winmsg/extended-window-styles)
and [layered, transparent mouse pass-through](https://learn.microsoft.com/windows/win32/winmsg/window-features#layered-windows)
styles. It is not globally topmost. Its recipient is always Cerith's own
window. The check runs before rendering, after the asynchronous readback,
and immediately before and after the no-activation show. Losing focus, a
display or owner geometry change, shutdown and the UI timeout cancel pending
work as well as a visible popup. An unresponsive UI thread can delay disposal.

## What the hidden probe exercises

From the repository root in PowerShell, with .NET 10 and the same Windows App
SDK runtime as WidgetHost:

```powershell
dotnet build tools/tests/OverlayStripSmoke/OverlayStripSmoke.csproj -c Release -warnaserror -m:1
if ($LASTEXITCODE) { throw "Probe build failed" }
$bin = 'tools/tests/OverlayStripSmoke/bin/Release/net10.0-windows10.0.19041.0/win-x64'
$probe = Start-Process -FilePath (Join-Path $bin 'OverlayStripSmoke.exe') -ArgumentList '--verify' -PassThru -Wait -WindowStyle Hidden
if ($probe.ExitCode) { throw "Probe failed: $($probe.ExitCode)" }
```

Each run writes a fresh `proof-*` directory beside the probe, with a result
and PNGs of the synthetic controls only. It never launches the product,
creates a tray icon, activates a window, calls the popup's show path, changes
system DPI or captures the desktop. It checks:

- hidden-owner refusal, geometry, DPI, loss of eligibility and the 10-second
  boundary; the timer and physical key presses are not simulated;
- Escape routing with a synthetic press, auto-repeat and second press;
- minimum and default layouts in both themes at synthetic 96, 144 and 192 DPI;
- actual owned, hidden HWND creation, extended styles, bitmap sizing, staging
  and disposal, including 16 more stages checked for GDI or USER handle growth;
- a **test-only** adapter for paired observations. It rejects missing,
  mismatched, expired and non-measured frames and clears text on withdrawal.
  It does not grant permission to attach to a game.

Before claiming interactive coverage, exercise the tray with and without the
widget already foreground, compact/pinned modes, physical Escape, pass-through
clicks, focus swaps, mixed DPI, sleep and exit. Check the overlay never raises
another window, covers an unrelated app or leaves pixels behind. A hidden
bitmap test cannot establish input delivery or visible cost.

## Separate live-game gate

An application name, a fresh FPS reading and a history session are not proof
of current foreground ownership. A confirmed session can continue after
Alt+Tab. There is deliberately **no live-game route here**.

A future session-only request needs an explicit overlay opt-in **and** gaming
permission. A minimal reply is a revocable random, single-use grant bound to
one live connection, the exact paired frame observation and a short monotonic
expiry. It belongs on a separate reviewed control path, never on MetricBus,
in a layout, a log, an export or in history. Do not encode or hash window or
process IDs, titles, paths or account data into the grant. The collector must
validate the selected process lifetime and foreground window on both sides
of a fresh capture. The host must independently observe continuous foreground
ownership through the request and painting. Revoke on any focus or generation
change, disconnected pipe, unconfirmed policy, target loss, stale frame, sleep,
display transition or missing proof. Reuse existing metric subscriptions.

Exclusive full screen and protected games remain unsupported. Verify focus,
pass-through, Alt+Tab, overlay-off/on frame times and actual overhead with a
supported game before enabling this route. No process injection.
