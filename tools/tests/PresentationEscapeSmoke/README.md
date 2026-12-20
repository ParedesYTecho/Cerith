# Escape navigation on a hidden WinUI window

Run on Windows x64 with the WinUI runtime used by the widget:

```powershell
dotnet run --project tools/tests/PresentationEscapeSmoke -c Release -- --verify
```

This test links the production view and handlers but does not run the product constructor, register a tray icon, activate a window, or start a reader. A temporary synthetic policy enables the Gaming and AI views. The failure exit is nonzero.

It checks the order of the sample overlay, Compact and Second screen; held Escape; restored bounds and pin state; the enabled keyboard return target after readings disappear; and dialog ownership. It calls the Escape handler rather than injecting a global key. Actual Windows focus rings, key routing in the foreground and mixed-DPI restoration require a separate interactive check.

## Selecting a main reading on the second screen

Run `dotnet run --project tools/tests/PresentationEscapeSmoke -c Release -- --verify-feature` for the hidden WinUI selection scenario.
Use `--capture-feature` instead to save synthetic PNGs and a check log under a new temporary directory (its path is printed).
The fixture measures 1 or 4 readings at 1080 × 620 and 320 × 260 in Light and Dark. It invokes a native button automation peer and checks the resulting value, focus-target name, scroll position, and handling of changing values and names. It does not activate a window, access the profile, or make a connection. A hidden focus-target check is not a test of spoken Narrator output or physical keyboard focus.
