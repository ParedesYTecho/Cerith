# Cerith UI / UX

## Goal

Cerith should eventually be recognizable from a screenshot.

External references expand the design vocabulary; they do not define the product.

## Principles

- dense but calm;
- clear hierarchy;
- immediate feedback;
- honest states;
- purposeful motion;
- excellent DPI support;
- keyboard and mouse first-class;
- accessible;
- premium without noise;
- highly configurable without requiring design expertise.

## Cerith Home — visual direction

**Status:** Future native landing-page direction, **not** an implemented screen or a new M4 exit requirement. The target is an editorial dashboard with legible hardware and AI summaries, adaptable navigation and honest status information.

The dashboard concept is intentionally **not included as a screenshot or promotional image** until an actual Home surface exists. The current [orbital hero](assets/cerith-hero.webp) and [logo lockup](assets/cerith-logo.webp) are brand studies cropped from user-supplied project artwork, not UI captures. The name and mark remain provisional pending clearance.

### Identity and hierarchy

- Retain the memorable crescent/orbit/star mark, serif wordmark and restrained midnight/ivory visual language as the **brand direction**. It is a proposal, not a finalized trademark or a license grant.
- The atmospheric planetary landscape belongs to banners and launch/brand material, **not** the live Home workspace; content and legibility take priority inside the app.
- Treat the left navigation as a scalable Home shell, not a mandatory sidebar in every widget. Keep a concise system/service health indicator and a discreet entry to Home customization.
- On a generous viewport, show a scannable row of real hardware metrics, then distinct AI allowance/activity areas; do not hardcode five cards or any provider as a permanent requirement.
- Use clear typography, measured contrast, restrained accents and subtle edge treatment. The reference artwork's tiny secondary text is not an accessibility target. Use state colors for meaning rather than decorating every value.

### Three distinct experiences

| Experience | User question | Density and interaction |
| --- | --- | --- |
| **Home** | What matters now across my system and tools? | Native landing page with customizable summaries and drill-down |
| **Floating/taskbar/tray/overlay** | What do I need to glance at without opening Cerith? | Purpose-built compact surfaces, with expansion when appropriate |
| **Details / inspection** | Why does this reading look wrong, and what does the source actually say? | More complete information, provenance, state, units and accessible scrolling |

All three use the same MetricId semantics and design tokens. Home is **not** the existing bounded M4 WidgetHost demonstration, and it must not be implemented as a collage of independent provider dashboards.

### Responsive composition and density

- **Wide:** arrange several hardware cards across a row and larger detail sections side by side when space allows.
- **Medium:** allow cards to wrap and information panels to stack while preserving a useful first-screen summary.
- **Narrow:** prioritize essential metrics; collapse navigation, simplify secondary visualizations and let detailed material scroll.
- Reflow according to measured available client width, height, font scale and DPI; **do not uniformly scale a screenshot or clip values**. Avoid hard-coded thresholds until the native component measurements justify them.
- Offer independent **comfortable / standard / compact** density choices where appropriate; density is not determined solely by window size.
- Preserve keyboard order, screen-reader names, focus visibility, reduced-motion settings, high contrast and long/localized values through every layout change. Test resizes at typical 100–200% DPI, not just a perfect desktop size.

### Customization as progressive disclosure

Default Home must look deliberate and be useful without editing. The later editor should permit choosing MetricIds, showing/hiding and reordering sections, changing component types, resizing panels, switching themes/density and saving/restoring layouts. Keep a simple **Customize Home** entry separate from the persistent monitoring experience.

Layout persistence stores component identities and presentation choices, **not** provider-owned readouts, fabricated defaults or personal transcripts. Editing must have an understandable preview/Cancel/revert path. One composition model should serve Home and widgets where their capabilities overlap; no parallel provider-specific dashboard configuration system.

### AI and metric truth in the visual design

- Explicitly label quota **used** versus **remaining**. A five-hour allowance and a weekly allowance are separate windows with their own actual resets; never assume their durations from presentation alone.
- Token consumption, quota allowance, credits/balance, estimated cost and billing are different measurements. Show only those for which the source publishes a validated MetricId.
- Include source state and freshness without visual noise: Fresh, Stale, Unavailable, Error and pending/connecting must have honest empty or warning treatments. A historical chart requires real historical data (M7); an M4 sparkline can only depict its bounded observed samples.
- Brand glyphs may identify Claude, ChatGPT and future services **as labels**; the components still subscribe solely by MetricId. Avoid depending on third-party trademarks or artwork without the appropriate usage rights.
- Concepts and promotional renders may use illustrative values only when clearly marked; acceptance screenshots must come from a real native build and identified sources.

See [the roadmap](ROADMAP.md) for the delivery sequence. Home is a design reference. The live widget and History window are the implemented surfaces.

## Visual editor

Conceptually inspired by professional design tools.

Core interactions:

```text
canvas
layers
selection
drag/drop
resize
snap
alignment
group
duplicate
copy/paste
undo/redo
property inspector
data binding
rule editor
preview
```

## Design tokens

Centralize:

```text
Typography
Spacing
Radius
Border
Shadow
Material
Opacity
State colors
Metric colors
Motion
Chart styling
```

No scattered arbitrary magic values.

## Motion

Motion communicates cause, state and continuity.

Tokens:

```text
motion.instant
motion.fast
motion.standard
motion.emphasized

ease.enter
ease.exit
ease.move

spring.soft
spring.snappy
```

Rules:

- interruptible;
- compositor-friendly where possible;
- never block input unnecessarily;
- respect reduced motion;
- avoid animation merely for spectacle.

## ComponentLab

Maintain an internal development gallery:

```text
Buttons
Toggles
Cards
Metric blocks
Gauges
Graphs
Sparklines
Tooltips
Menus
Drag handles
Resize handles
Dialogs
Notifications
Loading
Measured
Estimated
Stale
Unavailable
Error
Themes
Motion
```

Test:

```text
light/dark
100–200% DPI
keyboard
mouse
reduced motion
long text
missing data
loading
stale
error
disabled
hover
pressed
```

## Compact monitoring surfaces

Cerith should support a continuum of information density rather than treating each shell location as a separate product.

Reference roles:

- **Gengchou**: taskbar badges, floating rows, tray indicators and a detail popup that expose one quota model at different densities; warning takeover, hover detail, Explorer/RDP recovery and deterministic render fixtures are especially valuable.
- **AI Limits**: Compact / Medium / Expanded detail levels, responsive width tiers, horizontal/vertical bars, adaptive provider count, palette/opacity controls and a minimal taskbar/tray fallback.
- **TokenTracker**: information-rich dashboard and desktop-widget composition for usage, activity, model breakdown and limits.

Cerith interpretation:

```text
MetricId / history
      ↓
semantic component
      ↓
density/layout policy
      ↓
desktop · floating · taskbar · tray · dashboard
```

Rules:

- the same metric state must mean the same thing on every surface;
- a compact surface may select a headline/urgent metric, but it must not invent or rewrite provider semantics;
- hover/click/expanded views reveal detail rather than cramming every field into the smallest surface;
- stale, unavailable, error and action-required states remain visually honest at every density;
- width/DPI/theme changes reflow deliberately instead of overlapping or truncating silently;
- taskbar/tray work must survive ordinary Explorer rebuilds and multi-monitor changes;
- surface implementations remain MetricId-driven; no Claude/Codex-specific widget classes.

## Diagnostic Test session (future)

ControlCenter should eventually expose a clear user-invoked Test / Diagnostic Session entry point for validating telemetry during a real workload.

The interaction should make the session boundary obvious:

```text
Start test
→ choose/confirm target or active session
→ visible recording state + elapsed time
→ Stop
→ summary of captured metrics/diagnostics
→ inspect/export/analyze
```

The UI must show when diagnostic capture is active and must not imply that ordinary monitoring is collecting the same dense diagnostic evidence. A future comparison view may align Cerith data with an independently captured trace from another telemetry tool and highlight semantic/timing differences instead of forcing false agreement.

This is future validation tooling, not part of the current M2 UI or exit criteria.

## Reference library

High-value references:

- 21st.dev;
- UI Skills;
- 60fps.design;
- transitions.dev;
- Emil Kowalski UI material;
- Mobbin;
- Refero;
- Component Gallery;
- Beautiful UI;
- Rare UI;
- ReUI;
- Fancy Components;
- Motion Primitives;
- toggles.dev.

Use them to study:

- hierarchy;
- spacing;
- interaction;
- motion;
- feedback;
- onboarding;
- editor patterns.

Do not transplant a web stack into the runtime.

## Reference workflow

```text
UX problem
→ collect 3–5 references
→ identify why they work
→ extract hierarchy/motion/feedback
→ design an original native version
→ implement in ComponentLab
→ accessibility/performance review
→ promote into product
```

## Avoid AI-slop UI

Never instruct an agent only:

> make this premium

Instead provide:

```text
goal
references
what to borrow conceptually
what not to copy
design tokens
native constraints
accessibility
acceptance states/screenshots
```

## Initial preset directions

- calm glass/bento;
- high-information tactical/HUD;
- compact minimalist.

Presets share one semantic component system.

## UI honesty

Measured, estimated, stale, unavailable, error and loading states must be visually distinguishable.

A beautiful wrong number is worse than `--`.

## Implemented native surface (WidgetHost)

This describes what is on `main`. Per-run evidence lives in the PRs that landed each piece.

![WidgetHost composition details, dark theme, live CPU and RAM](assets/widgethost-dark.png)

Gaming overview with a game running: [dark](assets/overview-dark.png) · [light](assets/overview-light.png) · [before](assets/overview-before-dark.png). All three are hidden WinUI renders at the default window size with the same invented readings.

[History in dark mode](assets/history-dark.png) · [History in light mode](assets/history-light.png). Both show real CPU samples from the local history store.

### Identity and tokens

Tokens are theme resources in `App.xaml`; components never hard-code colours.

| Token | Dark | Light | Use |
| --- | --- | --- | --- |
| `CerithSurfaceBrush` | `#1C1C1C` | `#F3F3F3` | window surface |
| `CerithCardBrush`, `CerithCardStrokeBrush` | `#2A2A2A`, `#363636` | `#FFFFFF`, `#D6D6D6` | cards and their edge |
| `CerithTextBrush` | `#FFFFFF` | `#1A1A1A` | labels and values |
| `CerithMutedTextBrush` | `#ABABAB` | `#5D5D5D` | captions, icons, valueless states |
| `CerithSeparatorBrush` | `#363636` | `#D1D1D1` | hairlines, empty tracks in readouts |
| `CerithTrackBrush` | `#4A4A4A` | `#D1D1D1` | empty tracks and the scale behind lines on cards |
| `CerithAccentBrush` | `#60CDFF` | `#005FB8` | PC and graphics cards, History, brand mark |
| `CerithGameBrush` | `#34C98E` | `#0B7A53` | the game's card, which `CerithGameCardBrush` tints while a game is measured |
| `CerithAiBrush` | `#B4A0FF` | `#6B4FC8` | AI quotas |
| `CerithLiveBrush` | `#6CCB5F` | `#0F7B0F` | Fresh and Unlimited |
| `CerithStaleBrush` | `#FCB840` | `#9D5D00` | stale state, warnings |
| `CerithErrorBrush` | `#FF99A4` | `#C42B1C` | error state, allowances almost used up |

Each area has one colour, used only on icons, bars and lines. Text keeps the text colours, and an icon and a title also name the area, so colour is never the only cue. Amber and red are reserved for state.

Typography: the wordmark uses a serif (`CerithBrandFont`: Sitka Display, Georgia); values use Segoe UI Variable Display, semi-light, with tabular numerals so digits do not shift; base labels are 13 px and captions 11 px, with 14/12 px in the live readout. Text styles are `CerithLabelTextStyle`, `CerithCaptionTextStyle` and `CerithValueTextStyle`.

The window draws its own title bar: crescent-and-star mark, wordmark, then icon buttons (`CerithIconButtonStyle`, Segoe Fluent Icons) with tooltips and accessible names. There is no motion yet.

### Components

All components bind by exact `MetricId` and share one subscription per id.

- **MetricReadout** — label, value with its unit set smaller beside it, state and confidence. A state dot carries the colour: green for Fresh and Unlimited, amber for Stale (value dimmed), red for Error, neutral for Unavailable/Stopped/Waiting. Valueless states show `—` in muted text, never zero. Common errors have short explanations. Hover over the state for the original code. Long codes wrap.
- **MetricBar / MetricRing** — a readout plus a fill over an explicit finite range chosen by the component, never inferred from the metric. Out-of-range, non-numeric and valueless states show no fill and say why. The ring is static geometry because the stock determinate `ProgressRing` painted values that depended on the previous value.
- **MetricSparkline** — a readout plus a line over at most 60 observed Fresh samples held in memory, positioned by their real timestamps. Stale freezes the line; valueless states clear it. Nothing is persisted or interpolated.

### Views

- **History → AI activity** is off when History opens. Turn it on to see saved OpenCode observations instead of a chart. The time range applies to reported completion times, not polling times or gaming sessions. The view reads only Cerith's local history; it does not start collection or open OpenCode. It shows the newest eight matches from up to 128 recent observations in range. The model and provider pickers use only recognized public labels from those observations. Pick either or both to narrow the list. A shorter time range keeps your selection even if nothing matches; choose All models or All providers to clear that filter. Model and provider names are reported, not verified; private aliases stay hidden even for older records. Polling can miss messages and messages completed in the same millisecond can share a record. Input, output, reasoning, cache read and cache write are separate counts, not necessarily additive. This list has no totals, quota estimate or CSV export.

- **History** — open from the widget footer or tray. One secondary window reads local history on demand. Pick a recorded Double, Int64 or Decimal metric and 15 minutes, 1, 6 or 24 hours, 7 or 30 days. Refresh takes a new snapshot. Select a single recorded series by its local number, exact metric id, source, recorded unit and reported window (when known). Newer identities appear first for each id. Repeated labels start with the local series number. Within one database, refresh keeps the selected catalog entry even when labels or order change. A missing entry clears the selection. Legacy entries are explicitly unknown and never inherit the live unit. Values are in source units. Min, max and sample-weighted mean cover retained Fresh readings. The line shows raw observations or bucket means with a min/max band. Hover near a point or tab to the Point slider and use the arrow keys to inspect one retained point at a time. The marker starts at the latest point. Readouts show the local timestamp with UTC offset, recorded unit or unknown, and any preceding gap. Bucket readouts distinguish the point number from the underlying sample count. The footer counts only gaps between visible segments. Raw state breaks, raw intervals over two seconds and missing aggregate buckets split the line. Sparse sources appear as isolated marks. The keyboard-accessible gaming-session picker loads up to five recent headers, keeping a selected record by local ID, label and start time as the list changes. It narrows the chart to the intersection of the chosen time range and the recorded session window, with explicit UTC offsets. Open records stop at the recorder's last observation; they do not prove the game is running. The first frame at a target handoff belongs to the new target. If intervals overlap or retained game markers conflict after a clock change, the chart refuses that window. This is a time filter, not proof of game membership when markers have been pruned. P1 summaries cover rolling ten-second readings, not a whole-session percentile. Native session view with synthetic readings at 96 DPI: [dark, default](assets/history-session-dark-default.png) and [light, minimum](assets/history-session-light-minimum.png). Synchronized multi-series comparison and physical keyboard, theme and DPI validation remain open.
- **[Manual observations](QUOTA_IMPORT_COVERAGE.md)** appear in Text rows with the original UTC time, Stale and Unverified. In History, select a recorded numeric series for a short list of raw observations instead of a chart or CSV preview. Imported money is never selected automatically. Counts and currency amounts retain their exact numeric text even when the row uses a shorter display format.
- **Preview CSV** shows the first eight points or fewer from the selected chart, not a file export. The [synthetic example](assets/history-csv-preview.png) uses raw readings. The in-memory `chart.v1` projection is limited to 10,000 points and 2 MiB of UTF-8. Preview checks the whole selection for invalid values and strictly increasing UTC milliseconds before showing the first rows. It uses UTC, flags gaps, and separates raw values from minute or hour means, extremes and sample counts. Values are plotted doubles, not exact original Decimals or large integers. CSV cells contain only fixed labels, UTC timestamps and invariant numbers. Units stay in the surrounding UI. Preview alone never writes a file.
- **Save CSV** is available only below a valid chart preview. Type the full path of a new local file, choose **Review**, then check the path and point count before selecting **Save CSV**. This saves the entire reviewed chart, not only the eight preview rows. Manual imports do not enter this flow. Editing, cancelling, changing the series or range, refreshing or closing invalidates confirmation. The path is not a recent item or a suggestion. The [writer limits](SECURITY_PRIVACY.md#chart-csv-writer) apply. Keyboard, DPI and visual checks for these controls remain pending.
- **History → Pin time** — select a gaming session, inspect a recorded point and pin its time. Change the metric, for example from display-interval duration to GPU use, to compare nearby retained readings at the same time. The ordinary point cursor and the pinned time are independent. If the second metric has a nearby raw reading in the same uninterrupted stretch, the comparison shows its actual time offset (up to one second). It never crosses a gap, reaches outside a series, interprets a rollup as a specific reading, or claims a cause. The pin is a temporary reference; clear it, change the session or time range, or leave charts to remove it. Only local history already recorded is read.
  Hidden WinUI checks used a separate synthetic history database. The pinned reading stays next to the filters in the [dark default view](assets/history-time-pin-dark-920.png) and wraps in the [light minimum view](assets/history-time-pin-light-480.png); scroll to access the point inspector in the minimum view. Physical keyboard, screen reader and DPI verification remain open.
- **History → Go to longest interval** — choose a gaming session and the recorded [longest display interval](METRICS.md#displayed-gaming-metrics-cer-m2-001) series (`game.frametime.display.interval.max`). Jump to the first reading with the largest observed interval in view. **Pin time** is separate: the time marks the end of a rolling second, not the exact frame. Overlapping windows can report the same interval. With minute or hour summaries, **Go to peak bucket** finds the bucket with the largest maximum, not the highest mean; its start cannot be pinned. Neither action identifies a cause or reconstructs missing intervals. Hidden synthetic WinUI examples: [raw readings](assets/history-longest-interval-light-920.png) and [minute summaries after scrolling](assets/history-peak-bucket-dark-480.png).
- **Gaming / AI** - select which configured readings to show. The saved layout, telemetry readers and source choices are shared and unchanged. Compact shows the cards of the active workspace. The dashboard shows both. Hidden synthetic WinUI render: [AI at 360 × 340 with enlarged controls](assets/workspace-ai-light.png). The capture does not verify physical text scaling or keyboard focus.
- **Gaming overview** — the distinct Gaming rows of the layout, grouped into one card per part: PC (CPU, RAM, battery, uptime; RAM also says `15.3 of 31.9 GB` while the layout has both amounts and they are fresh), each graphics card, disk and network adapter, and the game. Cards follow the first row of each part and readings keep the layout's order. While a game is being measured its card goes first, tinted, under the game's own name and with its first reading drawn larger and highlighted when fresh. Between frame batches a detected game keeps empty readings in place with their reported state. In dashboard mode hardware values sit below their labels and charts share a lower edge across columns. These layouts were checked with synthetic cards at 96 DPI. Physical scaling remains open. Without a detected game it says `No full-screen game`, because only full-screen games are detected. A part whose source is off says `Off in Sources` instead of waiting. The state most readings share appears once beside the title and only a reading in another state shows its own. Fresh is only a green dot; a screen reader still gets the word with each reading. A configured reading that does not arrive keeps its place with a dash and the reason: waiting, not reported by this PC, or service not connected.
  - A metric described as `percentage` with unit `%` shows a 0–100% line of up to 60 recent Fresh readings from the existing subscription, between thin lines at 0 and 100%. The line clears on a gap over two seconds or a non-Fresh reading. Other readings have no fixed scale, so they show only the number.
  - A `used` amount with a reported total for the same device reads `7.9 GB of 12.0 GB` with a bar that only draws those two readings against each other. Without a Fresh total there is no bar. Byte amounts use Windows' 1024-based steps and the row's number format; uptime reads `1 d 10 h`.
  - The overview scrolls when the cards do not fit, with a fade over the last visible line, and is a Tab stop only then. Synthetic checks cover 344 × 331, 404 × 512 and 760 × 640 in both themes; they do not verify physical keyboard input or system text scaling.
- **AI overview** — one card per enabled quota source, whether or not the saved layout has a row for it. Each card lists every allowance the source reports with its amount, `left` or `used` as reported (never converted), a bar only for a reported percentage, and `resets in 2 h 14 min` when the source gives a reset for that same allowance. The countdown rounds down; an elapsed date reads `reset time passed`, a stale date beside a fresh amount says so, and a missing one shows nothing. Hover or a screen reader gives the exact local time. Codex windows take their name from the reported duration. A state shared by the whole card appears once beside its title; otherwise each allowance shows its own. Sources with a reading come first; one without says why and shows no empty meters. AI layout rows without a card, such as activity or imports, stay below as readouts; the rows of a plan that is off in Sources are only in Composition details, which still follows the saved layout. That layout never changes. Copilot's account-wide reset and Qoder's plan expiry are only in Quotas or details.
  - An allowance with 10% or less left (90% or more used) adds `low` to its name, for screen readers too, and turns its label, number and bar red. The limit applies to the reported value. A source past its own limit has a full bar. A count without a percentage has the warning only at zero.
  - Claude Code and Antigravity CLI cards ask their signed-in client by themselves while on screen and keep a **Refresh** button that asks at once ([D-045](../.agent/DECISIONS.md)). Progress takes the place of the state, so the card keeps its height; then come the reading with its age, or one line that says what to do. An automatic attempt is not announced to screen readers, and its failure is explained only if the client never answered or failed twice in a row.
  - The cards borrow the layout's live readers and open the rest only while the AI overview is on screen; switching view, hiding or minimizing closes them. The saved and running permissions are checked before connecting and about once a second. If the service restarts or the choice is not confirmed, every reading is withdrawn until the same choice is confirmed again.
  - Synthetic WinUI render at the default window size: [before](assets/ai-overview-before-dark.png), [dark](assets/ai-overview-dark.png), [light](assets/ai-overview-light.png).
- **Composition details** — every configured component in order, scrollable.
- **Compact** — the cards of the active workspace in a small window, without tabs or footer, with keep-on-top. A title bar button with the icon of the other view (**Show AI** / **Show Gaming**) changes between Gaming and AI, and appears only when that view has something to show. The window then fits the new cards unless you chose its size. In AI the source closest to a limit goes first, by the share left of its tightest allowance. That share only orders the cards and is never shown; an old reading whose reset has passed does not count, and an allowance without a percentage counts only when nothing is left. The window opens around its cards: up to 360 px of them, no taller than the widget and whole on its display. It grows as their first readings arrive or a game starts, and never shrinks while it is open. A size you choose is kept instead, also after a restart. So is a place you move it to; otherwise it opens where the widget is. Compact is not offered while the service has not confirmed your sources, because it has no room for that warning.
  - Cards that do not fit scroll under a fade: press Tab from Expand to reach them. They are not an extra Tab stop when everything fits, and neither resizing nor a new order takes focus away from them. The first card is whole even at the smallest size. Expand or Escape restores the previous bounds and returns to the Compact control (or Sources if the workspace no longer has readings) without changing the workspace.
  - Synthetic WinUI render of AI, a running game and no game: [before](assets/compact-before-dark.png), [dark](assets/compact-dark.png), [light](assets/compact-light.png). It does not verify physical key routing or Narrator.
- **Configure metrics** — a dialog to add, remove, reorder and edit rows. **Add** puts a row after the selected one. Choose each metric by the short name the widget uses. The running service supplies the list, so it holds what the enabled sources report now and whatever the layout already has; two metrics with the same name also show their ID. Network adapters join the list after the service first measures a positive upload or download rate. A quiet interval keeps them listed. Reopen the list to check again. Existing rows stay available even after a restart. Choosing a metric sets its decimals. A quota says that its card in AI already shows it without a row. **Advanced** has the style and range used only by Composition details, because cards draw each reading their own way, and the exact metric ID, to type one that is not listed. For a new ID absent from the service catalog and draft, check the spelling and case or explicitly confirm it. A missing ID can also mean a source is off. The check used synthetic descriptors in both themes at default and minimum sizes. Physical keyboard and screen reader behavior remain unchecked. If the service does not answer in five seconds, or offers nothing, the dialog says so and lists only the layout's own metrics. A problem is explained below the fields, in sight at any scroll position. Save validates and persists before replacing live subscriptions; Cancel changes nothing. Corrupt or unsupported stored layouts are preserved and never overwritten.
  - Hidden WinUI render of the editor with invented metrics: [before](assets/configure-metrics-before-dark.png), [dark](assets/configure-metrics-dark.png) and [light](assets/configure-metrics-light.png).
  - **Gaming layouts** changes only the draft. Choose **PC essentials** (CPU, RAM, Windows uptime; requires Hardware), **Game performance** (display interval rate and mean, plus trailing FPS P1), **Frame pacing** or **Default gaming rows**. Both performance presets require Gaming and PresentMon. Each preset replaces only Gaming rows, keeps AI rows in order and leaves source permissions unchanged. If it cannot fit within 32 rows, the draft stays as it was. **Restore draft** returns to the edits and selection before the first trial. **Save and apply** persists the final draft; **Cancel** leaves the active layout unchanged.
  - **Frame pacing** shows only the game: the display interval rate (FPS), the [longest sampled display interval](METRICS.md#displayed-gaming-metrics-cer-m2-001) (ms), the mean interval and FPS P1 (10 s). A long interval can stand out despite a steady average. The peak covers a rolling second, not a count of stutters or a diagnosis.
  - The layouts popup, physical keyboard focus, mixed DPI and screen readers still need verification.

- **Tray icon** — left click shows a hidden widget, restores a minimized one, or hides a visible one. The menu names that action and offers History, Compact/Expand and, for an expanded widget with something to show, **Show dashboard** or **Back to widget**. The first also restores a minimized window. Neither moves it to another monitor. To move the active window, drag its title bar or use [Win+Shift+Left/Right](https://support.microsoft.com/en-us/accessibility/windows/keyboard-shortcuts-in-windows). Hiding or minimizing retains the widget, Compact or the dashboard for this session. The temporary quota preview still ends. Start with Windows is a separate, optional per-user setting; Quit or closing the window still exits the app and stops the service unless that setting is on.
- **First page** — an empty Gaming or AI page says in one line what it can show and has one button: **Choose sources**, **Open Sources** when the saved choices cannot be read, or **Configure metrics** when the metrics of that view belong to sources that are off, or when the only AI sources that are on have no card (OpenCode activity and manual imports) and need a row. While the service confirms the choices it says so, without a button.
- **Sources** — open from the widget footer, even when the layout cannot be edited, or from the button on an empty page. Every source is off on first use. **This PC** holds Hardware, Gaming and **Record local history**; **AI** holds the most common plans, by name; **More AI plans** and **Manual imports** are collapsed until one of their sources is on. Each choice says in a line or two what it reads, with which sign-in or key, and whom it contacts. A source that needs preparation shows how under **Set up** once it is chosen. The footer counts the chosen sources and says whether history is recorded, after **After saving:** while the choices differ from the saved ones. **Search** beside the title filters the sources by name and description, opens the collapsed lists that hold matches until it is cleared, and says `No matches` when nothing fits. It never changes a choice, and Escape empties it before it closes the page.
  - **Save** keeps the whole list and asks the service to apply it, restarting it if needed; **Cancel** or Escape changes nothing. The widget then opens the view that gained a source, if only one did. A notice stays until the service confirms, and after ten seconds says that Cerith may still be reading the earlier choices. A later confirmation clears it without a restart of Cerith. A saved choice only displays readings the source reports. See [source controls](SECURITY_PRIVACY.md#choose-sources-in-the-widget).
  - The screen opens at the top or, from the empty AI page, at the AI plans, whose first lines repeat what applies to every choice. The focus is on the scrolling list, so those lines are read before the first box. Real window with an empty profile: [before](assets/sources-before-dark.png), [dark](assets/sources-dark.png) and [light](assets/sources-light.png). They do not verify physical text scaling, high contrast, a physical keyboard or a screen reader.
- **AI → Quotas** — in the expanded widget, inspect an enabled quota source without changing Sources or adding a row. One eligible source opens directly; with several, choose one from the menu and switch with the picker. It lists every reported field with its full source name and exact dates. The temporary page reuses matching live readings and listens only for the selected page's missing metrics. The widget keeps its existing subscriptions, trends and session alerts while the same policy remains confirmed.
  - If every AI layout row belongs to a disabled quota source, the overview shows only the enabled sources' cards instead of unrelated empty meters. Mixed layouts and unrecognized custom metrics remain visible; no rows or permissions are changed.
  - Hidden WinUI renders at 440 × 460: [one configured reading in AI](assets/ai-quota-entry-dark.png) and [both cache windows in Quotas](assets/ai-quota-view-light.png). Both use synthetic, stale readings. The check covered return to the same live row and loss of permission, not a real account, physical keyboard focus or menu selection.
  - Pages exist for both Ark plans, Claude Code, Antigravity CLI, Claude Desktop, Codex, Command Code, Cursor, GitHub Copilot, Kiro, OpenCode Go, Qoder CN, ZCode, Mistral and OpenRouter, not for manual imports, retired routes or activity. Each page uses the service's own labels, status, units and windows; it never calculates a percentage from a count. No descriptor means waiting, not a zero balance.
  - Quota percentages show extra digits only when rounding would falsely report 0% or 100%. A native floating-point percentage that would display as zero uses up to six significant digits. For example, 99.999% used leaves 0.001% rather than a long subtraction tail. Exact endpoints keep the selected precision, and a stale reading stays stale.
  - Reported resets are available for both Ark plans, Command Code, Cursor's Grok Bot period, Kiro included credits, OpenCode Go and ZCode. OpenCode Go's five-hour reset can move before first use. Copilot's account and category resets are separate; one never fills a missing date for another. Cursor's billing cycle and Qoder's plan expiry are not quota resets.
  - Synthetic WinUI examples scrolled to the reported times: [OpenCode Go at 440 × 460](assets/quota-reset-go-dark.png) and [Copilot at 320 × 260](assets/quota-reset-copilot-light.png). Both use the providers' own labels, not live account values.
  - Codex, Claude Code and Antigravity CLI show each reported window reset below the readings, in local time with its UTC offset. Missing or withdrawn reset times stay hidden. Claude Desktop has no reset here. Synthetic WinUI examples: [Claude Code at 440 × 460](assets/quota-reset-claude-dark.png) and [Codex at 320 × 260](assets/quota-reset-codex-light.png).
  - **Back to my widget** or Escape leaves the page. Hiding or minimizing the window also ends it. Switching sources clears the old page and drains its temporary readers first. Cerith checks the saved and running grants before subscribing and before every refresh (about once a second). This checks a grant set at those instants, not uninterrupted account identity. Failed confirmation during inspection closes the page and clears the widget; reopen Sources and save to reconnect.
  - Neither a full 16-row layout nor a read-only layout needs editing. A page never saves rows, installs callbacks, signs in, launches a provider or enables history.
  - Hidden WinUI check with a synthetic pipe, synthetic percentages and a fixed timestamp: [dark, 440 × 460](assets/quota-preview-dark-default.png) and [light, 360 × 296](assets/quota-preview-light-small.png). At the shorter height scroll for the second status; Back stays visible. Both sizes and themes showed stale, unverified cache values and cleared them when switching to another source. The check covered revocation and dismissal, not a real account, on-screen focus, screen reader or service restart.
- **PresentMon hint** — when gaming is enabled and the PresentMon service is not installed, the Gaming view starts with one line linking to its official download.

The app opens as you left it: the widget's place and size, the Gaming or AI view and, if it was in Compact, its place, the size you chose and its pin. A dashboard left open opens again, in its place and maximized if it was, when a source still has something to show. `window.json`, beside the layout database, keeps them when you close the app and when Windows signs out or shuts down.

- The window appears directly in that mode and place ([before and after](assets/start-compact-dark.png)). Compact still grows as its first readings arrive.
- Each place is saved with the scale of its display. On a display with another scale the window keeps its size in effective pixels; a file of an earlier version keeps its physical pixels.
- A place always comes back whole inside the work area of its display, or of the nearest one if that is gone. A window or a minimum size larger than the work area is cut to it.
- When the last view has no source left and the other one does, the other one opens.
- A problem with the saved layout or with the service is shown in the widget, even if the last session ended in Compact. The next start opens Compact again.
- A minimized or maximized window keeps the place saved before. A `--secondary-display` start neither uses nor changes the file.

In a Windows contrast theme every colour of Cerith is one of the system pairs, and the unfilled part of a bar is a thin line. States stay written out. This was checked only by putting sample contrast colours into a hidden render, not with a contrast theme turned on.

Startup options: `--theme=system|light|dark`, `--secondary-display` and `--service-path=<exe>` (development: the service is otherwise expected next to the app).

A second launch of the app shows the running window instead of opening another.

### Layout rules learned

- Minimum window size belongs to the window presenter, not to client grids; duplicating it clips the last component.
- The app manifest declares PerMonitorV2; scale changes update only the presenter minimums.
- Verified at 96 and 144 DPI on one monitor. Mixed-monitor moves and one sparkline range-text case at 144 DPI are not verified.

### Dashboard

Select **Dashboard** in the footer or the tray menu. The same window grows to about 1180 × 720 and shows the game, the PC, each graphics card and every enabled AI source together, on the same cards as the widget. Move or maximize it on any display. It enables no source, changes no layout and opens no second window.

The cards grow up to four times their size to fill the window, so they can be read from a distance. Their numbers also start larger than in the widget: 48 for the frame rate, 34 for a percentage with a line, 22 or 24 for the rest. A percentage with a line leads its card and the others stack beside it. The cards use the fewest columns that make them clearly larger: an upright display or a few cards give one wide column, a wide display with many cards gives two. They keep the widget's order, column by column, and recent lines take the height left over in their column. In a window that is too small the cards keep their size and scroll.

The arrow in the title bar, Escape or the tray return to the widget at its earlier place and size. The dashboard opens again where it was left, maximized if it was, also after a restart; if that display is gone it opens on the nearest one. Its title bar also has Sources, History and Configure metrics. Closing the app there saves both places, each on its own. A workspace without an enabled source stays out; when neither has one, the widget returns.

The cards use the widget's subscriptions. AI sources outside the layout are read only while their cards are on screen, as in the AI overview; hiding or minimizing the window closes those readers.

Hidden native renders with invented readings: [dark](assets/dashboard-dark.png), [light](assets/dashboard-light.png) and [upright](assets/dashboard-upright-dark.png); [before](assets/dashboard-before-dark.png), the second screen it replaced, with the same readings.

Verify actual focus, keyboard and screen-reader behavior, [Windows text scaling](https://learn.microsoft.com/windows/apps/develop/input/text-scaling), high contrast, mixed DPI and display unplug/replug. The window should remain reachable without taking focus or losing the preferred display. A hidden render is not a system scaling test.

### Live threshold preview

Open **Composition details** and select **Preview threshold** on a Text row with a
`percentage` descriptor, unit `%` and Double values. The slider sets a high threshold
from 5% to 100%. Editing a control or closing the flyout resets the preview. It uses
only new updates from that row's existing subscription. It never sends an alert or runs a command.

**Save preset** remembers just the threshold and optional quiet hours for this
exact metric, including other Text rows with the same ID. Reopen the preview to
use them. Closing discards unsaved preview edits and preview state. **Forget**
removes that metric's preset and resets the open preview to 80% with quiet hours
off. Neither action enables collection or turns on an alert. If a
preset cannot be read, the live preview still works without saving.

For an explicitly enabled row status that outlives the preview, see
[in-app threshold alerts](THRESHOLD_ALERTS.md). Alerts are off by default and last
only for the current widget layout and session.

**Quiet hours** are off by default. Choose two different local times in half-hour
steps (initially 22:00 to 07:00). The start is included and the end excluded;
an earlier end means the following morning. Equal or missing times pause evaluation.
The preview converts observation and delivery times to the local time zone at setup.
A reading inside the quiet interval at either instant cannot start or extend a hold.
A repeated hour follows the rule twice; a skipped hour has no readings. Silence
clears a match without changing the source or its recording. The next eligible
reading after silence starts a new evaluation, not a delayed alert.

A match needs Fresh, Measured readings at or above the threshold for five seconds
by both observation time and elapsed time. It clears five percentage points below
the threshold. A new hold cannot start until 30 seconds after the last match.
A disconnect, source change, change or loss of the reported window duration,
non-Fresh state, invalid value, repeated or reversed timestamp, or gap over two
seconds breaks continuity without cancelling the cooldown.
Each update checks both time since delivery and age of the previous observation.
The hold resets if either exceeds two seconds, even if the UI timer runs late.
The timer can clear evidence but never complete a hold. Slow sources cannot
establish a hold. The preview compares the source label, not physical identity
across reconnects.

Synthetic WinUI views scrolled to the preset controls:
[dark](assets/threshold-preset-dark.png) and [light](assets/threshold-preset-light.png).
The isolated hidden pane used temporary storage, not a live profile.
Before the preset controls: [dark](assets/threshold-quiet-dark.png)
and [light](assets/threshold-quiet-light.png). The hidden test host rendered the
same scrollable pane at 440 × 332 and 320 × 260. Scroll down for rule details.
The stills show the selected checkbox fill, not a check mark. Earlier
96 DPI views show [match](assets/threshold-dark-match.png) and
[stale](assets/threshold-light-stale.png) before quiet hours. Popup placement,
keyboard, focus, screen-reader and physical DPI checks remain open. No profiles
or historical rules yet.
