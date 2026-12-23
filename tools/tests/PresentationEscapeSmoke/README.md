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

## AI overview cards

Run the built EXE with `--verify-glance`, or `--capture-glance` to also save PNGs in a new temporary directory (its path is printed).
The production window stays hidden with a temporary policy and invented readings for four sources, in Dark and Light at three sizes. It checks one card per enabled source, accessible countdowns and keyboard scrolling only when needed. It then does the same for Gaming, without and with a running game: one card per part of the PC, the recent lines, and a source that is off. It opens no readers, so it does not test pipes, permission changes or the live refresh.

## Synthetic quota previews

Run the built smoke EXE with `--verify-quotas` (assertions only) or `--capture-quotas`
(the same assertions plus PNGs in a new temporary directory). **Do not launch
WidgetHost for this check.** The smoke process hosts only the production quota
control in a hidden XAML window. Four production presets (Codex, Claude Code,
Claude Desktop and Antigravity statusLine) consume invented samples through a
new, local-only, current-user pipe whose server PID is checked before use.
The window is never shown or activated; a foreground-event hook limited to the
smoke PID, an explicit visibility check and a bounded lifetime guard the run.
Only the control's own XAML tree is rendered. The fixture does not inspect
other windows, profiles or accounts, enable sources, install anything, or start
the service. Evidence is not a screenshot of the full application or a live
reading from a provider. Compare the same synthetic screen, size and theme
between revisions; do not identify screenshot percentages as real balances.

A fixed synthetic 12:00 UTC observation on 21 Dec 2026 uses a 14:00 UTC 5h
reset. Reader clocks share that instant. Narrow snapshots include 360×340 and
360×480, with a matching wide 720×600 comparison; these sizes describe the
control viewport, not outer-window chrome. The Antigravity fixture captures
both registration without observations and arrival of partial quota values.
For the minimum viewport it also captures the user-reachable bottom when the
control is scrollable. The observations file records visible row names,
notice text and scroll coordinates. A gate pass proves test data was correctly
rendered without unexpected values, not that every baseline row deserves to appear.

The 360×480 dark Antigravity run also captures withdrawal of the 5h reset
while its older percentage is still in flight, a bad callback, revocation and
a later valid observation. The unrelated weekly count must survive group
expiry. These are deterministic IPC frames, not a real CLI session.

For the reset typography comparison run `--capture-reset-format baseline` or
`--capture-reset-format compact` only with the matching product revision. The
hidden preview reports the actual visible reset value and type size, and checks
the automation peer's accessible name and the exact tooltip. Quota balances
must retain their usual size. Both modes use the same 360×340 and 360×480
viewport and identical synthetic snapshots; blank states do not invent dates.

## Keyboard access to Compact readings

Run the built fixture with `--verify-compact` only from a deliberately isolated Windows test desktop that is not the input desktop, without switching the user's desktop. The runner must create a fresh desktop named `Cerith-CompactQA-<32 hexadecimal UUID digits>`, start the child on it, and give the child its exact name in `CERITH_COMPACT_QA_DESKTOP`. Setting the variable alone does not grant permission to use the current desktop. Do not select or activate the QA desktop. `--capture-compact` captures the same synthetic readings and prints the output path. Both modes refuse to construct a window if they cannot establish separation from the input desktop. A hidden window or `Start-Process -WindowStyle Hidden` does not provide that isolation.
The fixture follows the WinUI focus order with two synthetic readings in Gaming and AI, at 260 × 170 and 300 × 250. It checks that focusing the scroll target, fitting the window again, and Escape do not strand focus or add a Tab stop when there is nothing to scroll. It checks the arranged scroll range via the native control, not physical keyboard delivery or Narrator speech.

For a console-only negative check, run `Test-CompactDesktopGuard.ps1` in PowerShell 7 with no QA desktop configured. It tests name matching and native refusal without opening WinUI. Add `-VerifyInactiveDesktop` to run a positive Win32 control: a fresh thread on a uniquely named private desktop passes while the original thread with the identical nonce is refused. The command never switches the input desktop or starts a window. This does not verify keyboard navigation. To verify the actual fixture later, a runner must create the child with `STARTUPINFO.lpDesktop` naming its new QA desktop; do not run the fixture directly on the host. A refusal, timeout or inability to initialise WinUI on the isolated desktop leaves the UI check pending, not passed.
