# Escape navigation on a hidden WinUI window

Run on Windows x64 with the WinUI runtime used by the widget:

```powershell
dotnet run --project tools/tests/PresentationEscapeSmoke -c Release -- --verify
```

This test links the production view and handlers but does not run the product constructor, register a tray icon, activate a window, or start a reader. A temporary synthetic policy enables the Gaming and AI views. The failure exit is nonzero.

It checks the order of the sample overlay, Compact and Second screen; held Escape; restored bounds and pin state; the enabled keyboard return target after readings disappear; and dialog ownership. It calls the Escape handler rather than injecting a global key. Actual Windows focus rings, key routing in the foreground and mixed-DPI restoration require a separate interactive check.