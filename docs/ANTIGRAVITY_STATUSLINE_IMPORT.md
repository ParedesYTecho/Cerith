# Antigravity: limits on request, status line or snapshot

## Refresh on request

Enable **Antigravity CLI** in Sources; that is the consent for these runs. While its card is on screen (AI view,
Compact with AI or dashboard) and the display is on, Cerith asks at once if there is no reading newer than 30 minutes,
then about every 30 minutes, or 15 when an allowance has expired or was renewed. After a first failure it asks once
more after 2 minutes, then every 60 minutes. Hidden, minimized, in Gaming view or with the display off, nothing runs.
**Refresh** on the card asks at once. Each time Cerith runs the first `agy` 1.6.0 or later found on `PATH`, once, at
below normal priority: `agy usage --json`. Google documents the command
[for scripts](https://antigravity.google/docs/cli/commands/usage/). A collaborator describes it as read-only, without
a model turn, and calls a manual refresh reasonable while
[advising against unattended polling](https://github.com/google-antigravity/antigravity-cli/issues/2053), because each
run asks Google's server. The project owner decided on 2026-12-23 that quotas must update by themselves despite that
advice ([D-045](../.agent/DECISIONS.md)). No provider publishes a safe interval, and automatic asking has not had a
long run with real accounts. The client uses its own
sign-in; Cerith does not read it.

Only the four known pools are kept, through the same filter and local pipe as the status line. A requested
reading counts as new even if its value did not change, and expires after 60 minutes or at its reset. A redraw of
the value it replaced, or a state without quota such as signing in, does not remove it, so press Refresh again after
switching accounts. A failed read withdraws nothing. On 2026-12-22 agy 1.6.2 delivered live Gemini 5h and weekly readings with resets to the
widget in about four seconds. The minimum is 1.6.0 because starting an earlier version could
[resume a conversation another `agy` has open](https://github.com/google-antigravity/antigravity-cli/issues/1884).
That issue is still open, with no reproduction reported there since 1.6.0; Cerith could not check it. The optional
status line below keeps its own minimum, 1.5.29.

## Status line and manual snapshots

On 2026-12-13, the [official statusLine interface](https://antigravity.google/docs/cli/statusline/)
documents a local JSON frame with `product`, CLI `version` and a quota map.
The frame can also include email, project and transcript paths, a conversation
title, model, estimated cost and context usage. None of those identifies a
verified subscription balance. **Never save, log or forward a raw frame.**

## Desktop or interactive CLI?

**Desktop alone does not feed Cerith.** In the Antigravity app, open
[Settings > Models](https://antigravity.google/docs/settings/) to check the
shared limits. On a personal account with the optional composer indicator
already enabled, use **Usage**, not **Context Window**. Neither view is a
local quota export. [Desktop lifecycle hooks do not include quota](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602).
Cerith does not inspect the panel, launch Desktop or read its profile.

In **Sources**, choose **Antigravity CLI** for the separate CLI route. **Set up
Antigravity CLI** then shows its steps, with `--statusline antigravity-callback`
on its own line for copying. To keep a reported group in the layout, add a row
in **Configure metrics**, by name or by an ID such as
`ai.antigravity-callback.quota.gemini-5h.remaining`.
Use `.remaining_count` instead for a count, or `.reset` for a reported
timestamp. An unreported field is not a zero balance.

An existing retired Antigravity permission can be unchecked and saved.
It is not offered as a new choice or silently converted into a callback
or import grant. With only this retired permission and optional history,
the footer shows no sources on and the overview invites you to choose one.

## Passive callback boundary

The native callback is separate from the import. Its grant is
`antigravity-callback`; neither an import nor a retired RPC grant opts in.
Cerith does **not** register a command or change client settings.

[Google documents](https://antigravity.google/docs/cli/statusline/) an interactive
CLI command on state changes, not a desktop feed. It needs both an explicit
Cerith grant and a one-time CLI configuration by the user. An existing custom
status line must not be overwritten. `stack_with_default` preserves the built-in
line, not a previous custom command. No callbacks are expected from Desktop
alone, headless print mode or ACP. No client credentials, history files or
live quota endpoint are necessary.

If you control the client and the custom slot is free:

1. Select **Antigravity CLI** in Cerith Sources, then save.
   Recording is optional and separate. The checkbox alone cannot configure
   the client.
2. In your own interactive CLI settings, use this **fragment** only, not a
   full settings replacement. Keep the built-in line visible. Use a fixed
   trusted path to the matching published service without spaces or shell
   metacharacters. Never chain or replace an existing command.

   ```json
   {
     "statusLine": {
       "type": "command",
       "command": "C:/Cerith/Cerith.TelemetryService.exe --statusline antigravity-callback",
       "stack_with_default": true
     }
   }
   ```
3. Use your client normally; no prompt or export is required by Cerith.
   The command prints nothing. Google throttles status line scripts to one
   run per 300 ms, stops runs over five seconds and disables the command
   after 30 consecutive failures for the session. With the grant enabled
   but Cerith closed (no service owner), the command exits 0 **without
   reading stdin or queuing a frame**. This keeps the hook alive for the
   next event, not an acknowledgement of delivery. Revocation, a running
   owner with a different policy, invalid input at an active receiver and
   failed connections still return 2. Disable both the custom CLI command
   and the Cerith grant to stop invocations. Do not retry automatically
   or trigger an inference to test it.

The [relay](../src/Cerith.TelemetryService/StatusLineRelay.cs) bounds stdin
to 256 KiB and depth 16, rejects duplicate properties and clears its input
buffer. For active frames declaring CLI 1.5.29+, the
[filter](../src/Cerith.TelemetryService/Providers/AI/AntigravityStatusLine/AntigravityStatusLineRelay.cs)
keeps only the four known quota buckets and explicit fractions or integer
counts and reset times. Other bucket IDs are ignored by the callback without
forwarding their names or contents. If none are supported, existing callback
readings are withdrawn; a missing group never becomes a zero balance.
Duplicate keys still invalidate a frame. The filter drops countdowns, account, session,
version and model data. State changes unrelated to a bucket must not advance
its timestamp. Capture time means local receipt, not a backend observation.
Values stay **Stale / Unknown**. No AI Credits or proof of account ownership.

An untouched pool can report `remaining_fraction: 1` with
`reset_time: "1970-01-01T00:00:00Z"`. The callback keeps that reported
100% **without a reset** only for this exact marker and an absent or
integer-zero countdown. No known reset date is inferred. This is an
[observed convention](https://github.com/google-antigravity/antigravity-cli/issues/2140#issuecomment-7500225669),
also represented in a [CodexBar statusLine fixture](https://github.com/steipete/CodexBar/blob/22b1303e53d924f72eeddfa9b2beb0185ab8565a/Tests/CodexBarTests/AntigravityStatusLineTests.swift#L63-L75),
not a provider guarantee. An elapsed timestamp on a partial balance or
count still suppresses the bucket. The marker rule does not apply to manual snapshots.

The callback and both CLI snapshot projections omit a bucket if its reported
reset cannot be represented exactly at 100 ns precision. They keep other
buckets, and accept extra fractional zeros that do not change the instant.

Only the reconstructed map (up to 2 KiB) enters a dedicated local,
current-user/session pipe. The source `Antigravity.StatusLine.Callback.v1`
uses `ai.antigravity-callback.quota.<id>` with the fields below. Empty or
inactive events withdraw readings. Each group received from the status line expires after 15 min
or at its explicit reset, whichever comes first, using elapsed and wall
time independently. An unchanged redraw cannot extend that deadline.
As with the [Claude callback](CLAUDE_STATUSLINE_CALLBACK.md), the receiver
retains the current scalar set for active groups. Only a bounded, in-memory
fingerprint remains per withdrawn group until a changed value or reset,
revocation or shutdown. An identical redraw cannot bring a withdrawn group
back, even after an empty event or a clock rollback. Same-user programs are
not authenticated as the client. Use only one account; changed groups get
new opaque scopes. History,
if enabled, retains scalar observations, not the raw callback. No live CLI
delivery or account parity was verified. See the [synthetic integration tests](../tests/Cerith.Integration.Tests/AntigravityCallbackTests.cs).

[T3 Code](https://github.com/pingdotgg/t3code/blob/7fe13986147bf970ff7d7294b7811d16a46118ef/apps/server/src/provider/antigravityUsageLimits.ts#L137-L208)
uses a version-gated usage command with group fractions.
[TokenTracker](https://github.com/xiufengsun/TokenTracker/blob/3cf3b8f7ca6948853a4a278a285d1fba0dc4881d/src/lib/antigravity-statusline.js#L15-L55)
maps four fractions, with a two-minute fresh interval and a cache cutoff at
30 minutes or the earliest reset. Its [CLI fallback](https://github.com/xiufengsun/TokenTracker/blob/3cf3b8f7ca6948853a4a278a285d1fba0dc4881d/src/lib/antigravity-cli-limits.js#L22-L55)
probes command support. Cerith's callback filter does not invoke either route
or fall back to polling.

## Manual input

For one existing frame in memory, not a path or a logged status line, use
`$frame | python -I -S -B tools/project_antigravity_cli.py --statusline` in
PowerShell 7. The [filter](../tools/project_antigravity_cli.py) accepts up to
256 KiB from stdin, emits just a reduced payload on success, and exits 2 with
a fixed message on invalid input. It never reads settings, installs a hook,
changes a status bar, starts a process, contacts Google or writes a file.
Do not install this command as a status bar: its stdout is JSON, not display text.

Example **sanitized payload**, all values synthetic:

```json
{"product":"antigravity","version":"1.5.30","quota":{"gemini-weekly":{"remaining_fraction":0.9378,"reset_time":"2026-12-17T00:00:00Z"},"3p-5h":{"remaining_amount":18}}}
```

The [native projection](../src/Cerith.TelemetryService/Providers/AI/AntigravityStatusLine/AntigravityStatusLineProjection.cs)
expects this reduced payload only. The dedicated import key is
`antigravity-statusline`, distinct from [`antigravity-cli`](ANTIGRAVITY_CLI_IMPORT.md)
and any previous RPC grant. Do not wrap a statusLine frame as a usage-command
response. Registration and the separate on-device opt-in belong to the common
reader. As in other imports, use the actual UTC capture time, not the time of
conversion, and a new opaque epoch on account or workspace change. A status
line is a cached observation, not an account check. It has no authoritative
backend fetch time. Even a recent import is **Stale / Unknown**.

## How to read the values

- The producer requires product `antigravity`, a three-part version **1.5.29+**
  and an active state (idle, working, tool_use or reviewing). The version is
  declared, not attested. [1.5.28 corrected missing counts](https://github.com/google-antigravity/antigravity-cli/blob/c41a9ac00a3e6f59dac39b694747df65e415c404/CHANGELOG.md#L111);
  [1.5.29 corrected cross-account refresh](https://github.com/google-antigravity/antigravity-cli/blob/c41a9ac00a3e6f59dac39b694747df65e415c404/CHANGELOG.md#L70).
- Google shows `gemini-weekly` in the statusLine example and documents
  [shared model groups](https://antigravity.google/docs/cli/commands/usage/).
  [TokenTracker](https://github.com/xiufengsun/TokenTracker/blob/3cf3b8f7ca6948853a4a278a285d1fba0dc4881d/src/lib/antigravity-statusline.js#L6-L48)
  corroborates the exact four statusLine IDs used here: `gemini-5h`,
  `gemini-weekly`, `3p-5h`, `3p-weekly`. Only these map to five hours or
  seven days. The manual import rejects unknown IDs; the passive callback drops them. No assumption about Argon in
  the supported statusLine versions or per-model availability.
- `ai.antigravity-statusline.quota.<id>` separates `.remaining` and `.used`
  (fraction and complement in percent), `.remaining_count` (nonnegative
  Int64, no assumed unit), and `.reset` (reported absolute instant, not
  `reset_in_seconds`). The example means 93.78% remaining for the Gemini
  weekly pool and 18 unspecified units left for the third-party five-hour
  pool. No conversion to tokens, credits, requests, cost or percentages.
  A bucket with both fraction and count is ambiguous and rejected. Missing
  data is not zero; disabled or elapsed buckets contribute nothing. Both
  imports apply the same [fraction precision guard](ANTIGRAVITY_CLI_IMPORT.md#example-and-boundaries).

## Why not poll the CLI or its language server?

The [current FAQ](https://antigravity.google/docs/faq/) and
[terms](https://antigravity.google/terms/) distinguish supported unmodified
interfaces from direct use of credentials outside the runtime. In
[issue #2053](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602)
a project collaborator recommends local statusLine for personal OAuth, advises
against internal server calls or credential reads and distinguishes a
user-triggered refresh from background polling. An [earlier developer forum
reply](https://discuss.ai.google.dev/t/tos-clarification-read-only-agy-p-usage-credits-from-acp-clients-or-native-quota-surface/203283/2)
was stricter about wrapping print mode. Neither is a blanket polling grant.

- [1.5.22](https://github.com/google-antigravity/antigravity-cli/blob/c41a9ac00a3e6f59dac39b694747df65e415c404/CHANGELOG.md#L293)
  documents a non-conversation usage command. [1.5.28](https://github.com/google-antigravity/antigravity-cli/blob/c41a9ac00a3e6f59dac39b694747df65e415c404/CHANGELOG.md#L92)
  adds a separate signed-in yes/no check. Neither binds the quota response
  to a stable account and tenant, or promises that an expired login cannot
  trigger auth or extension startup. Reports [#2169](https://github.com/google-antigravity/antigravity-cli/issues/2169)
  and [#2278](https://github.com/google-antigravity/antigravity-cli/issues/2278)
  concern particular older versions, not proof of current behavior.
  The [SDK authenticates per application](https://antigravity.google/docs/install/?tab=cli);
  no permissioned access to a signed-in consumer entitlement was established.
- The [Windows installer](https://antigravity.google/cli/install.ps1) reads
  SHA-512 digests for the executable from mutable
  [x64](https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/windows_amd64.json)
  and [ARM64](https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/windows_arm64.json)
  manifests. The [1.5.30 release](https://github.com/google-antigravity/antigravity-cli/releases/tag/1.5.30)
  separately supplies archive digests. Both manifests named 1.5.30 at review.
  Metadata alone is not an executable signature check. No binary was
  downloaded, inspected or executed for this review.
- A user could separately authorize a local handoff of statusLine quota
  fields only. An existing grant does not authorize an automatic hook,
  file discovery or CLI launches. Even with consent, unattended reads would
  require a supported policy, verified executable, fail-closed behavior and
  reliable ownership or isolation across account changes.
