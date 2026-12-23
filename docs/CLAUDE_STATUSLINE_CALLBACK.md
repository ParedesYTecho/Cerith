# Claude Code: plan limits on request or from the status line

## Refresh on request

Enable **Claude Code** in Sources; that is the consent for these runs. While its card is on screen (AI view, Compact
with AI or dashboard) and the display is on, Cerith asks at once if there is no reading newer than 30 minutes, then
about every 30 minutes, or 15 when an allowance has expired or was renewed. After a first failure it asks once more
after 2 minutes, then every 60 minutes. Hidden, minimized, in Gaming view or with the display off, nothing runs.
**Refresh** on the card asks at once. Each time Cerith runs the first `claude`
2.1.273 or later found on `PATH`, once, at below normal priority, with `-p /usage --output-format stream-json --safe-mode` and no saved
session. Claude Code answers this command locally: a check on 2.1.354 reported zero turns and zero cost. It asks
Anthropic for the plan limits with its own sign-in. Cerith never reads that sign-in. Older versions are only asked for their version, because they could treat the text as a prompt.

Only the shared `session` (5h) and `weekly_all` (7d) rows of the structured `usage_report` are kept, reduced to
the same fields as a status line update and sent over the same local pipe. A row without a reset is left out.
Per-model rows, spend and session activity are discarded. A requested reading counts as new even if its value did
not change, and expires after 60 minutes or at its reset. A status line redraw of the value it replaced, or one
without limits, does not remove it. A row missing from a new report is withdrawn. A failed read changes nothing on
the card except the explanation under it.

The Claude Desktop sign-in is separate. If the terminal sign-in has expired, Claude Code still answers
but without limits, and the card says so. Users report that after several requests close together Anthropic
can refuse the limits for about an hour, which is why the pause is long. No provider publishes a safe interval, and
automatic asking has not had a long run with real accounts ([D-045](../.agent/DECISIONS.md)).
On 2026-12-22 both cases were verified with an installed 2.1.308 client. With an expired sign-in the card explained
the missing limits. After signing in, both windows and their countdowns appeared in the real widget and their
percentages matched the client's own report. A first run after a pause took about 22 seconds, later ones about four.

## Automatic status line reception

**An optional local callback, not a subscription query.** Checked 2026-12-13.
After the one-time setup below Claude Code can send each status line update
to Cerith without a manual export. The Sources checkbox alone cannot set this up.
This route does not start Claude Code, submit prompts, open sessions, read credentials,
call an API, change settings, install a hook or run another status line command.

**Sources** offers two routes. [Claude Desktop](CLAUDE_DESKTOP_USAGE.md) needs
no CLI and reports no reset time. **Claude Code** can supply reset times during
normal use in a [trusted project](https://code.claude.com/docs/en/statusline).
Once it is chosen, **Set up Claude Code** shows the complete command arguments.
The guide is static: opening it neither inspects installed clients nor grants
access. Manual imports are listed separately, after the plans.

## Before enabling

Use this route only if you control the client and **no custom status line is
already in use**. The official [setting](https://code.claude.com/docs/en/settings-reference#statusline)
takes a single command. Do not overwrite or chain an existing command.
Check both your user and project settings and applicable managed policy.
If occupied, managed or uncertain, leave this option off. The
[plugin manifest](https://code.claude.com/docs/en/plugins/manifest-reference)
does not document a second status line listener, and the
[hook reference](https://code.claude.com/docs/en/hooks) documents a rate-limit
error, not both subscription meters.

1. In Cerith **Sources**, opt in to **Claude Code**
   (`claude-callback`) and save. Recording is a separate choice. Do not
   select **Claude status line import** instead: it only reads a file.
2. If the slot is free and local policy allows it, configure the official
   [Windows status line command](https://code.claude.com/docs/en/statusline#windows-configuration)
   in your own Claude Code settings. This is a fragment, **not** a replacement
   for your settings. Use a fixed, trusted full path to the matching published
   service, with forward slashes and no spaces or shell metacharacters.
   The example path is illustrative. The command intentionally prints no
   status text, including no usage numbers.

   ```json
   {
     "statusLine": {
       "type": "command",
       "command": "C:/Cerith/Cerith.TelemetryService.exe --statusline claude-callback"
     }
   }
   ```
3. Use your client normally. While both applications run as the same Windows
   user in the same login session, a compatible client can send updates
   following its own API responses. No test prompt is needed or recommended.
   Do not add a periodic redraw to simulate fresh readings.
4. To stop, turn off **Claude Code** in Cerith and save. Also
   remove only the above command from the client if you configured it. A
   still-configured command can be invoked even after its grant is off;
   it checks for the grant and matching running policy before reading stdin.
   The local receiver rechecks its grant on each update and every two
   seconds and stops on loss of permission. This does not erase history.

## What appears

[Claude Code](https://code.claude.com/docs/en/statusline) can deliver
`rate_limits.five_hour` and `rate_limits.seven_day` independently after a
response. The status line fields were [introduced in 2.1.80](https://github.com/anthropics/claude-code/blob/2c55fe5e315d38e9e8c85c6858621949471dbddf/CHANGELOG.md#L11029).
Each supplied window needs an explicit 0–100 `used_percentage` (up to 12
fractional places) and a Unix-second `resets_at`. Cerith computes the
percentage remaining, not tokens remaining. A missing window clears its
pair. If just one window has a missing or malformed percentage or Unix
timestamp, or its reset lies beyond its own 5-hour or 7-day window, only
that pair is withdrawn; the other keeps its original reading and observation
time. No good pair in a malformed input is an invalid callback, not a 0%
or 100% reading. The service still rejects invalid
wire frames and implausible future resets. A connection that ends or times
out without sending any payload is not a reading: it neither withdraws nor
refreshes existing meters. An incomplete or invalid payload still clears them.
Context usage, model names,
gateway spend and all other fields are excluded.

The AI preview names these readings **Claude Plan 5h** and **Claude Plan 7d**.
They are [plan windows shared across Claude and Claude Code](https://support.claude.com/en/articles/11145838-use-claude-code-with-your-pro-max-or-ultra-plan),
not the remaining quota of the model selected in your session. Some plans
also have a separate weekly Fable limit. For any model-specific windows your
plan reports, check [`/usage` in Claude Code](https://github.com/anthropics/claude-code/blob/v2.1.346/CHANGELOG.md#L6969).
Refresh runs that command but discards per-model rows. A missing 5h row is not a zero balance or
proof that the account has no 5h limit.

| MetricId prefix | Fields | Meaning |
| --- | --- | --- |
| `ai.claude-callback.quota.five_hour.` | `remaining`, `reset` | 5h shared allowance and explicit reset |
| `ai.claude-callback.quota.seven_day.` | `remaining`, `reset` | 7d shared allowance and explicit reset |

`Claude.StatusLine.Callback.v1` is separate from the two
[manually imported sources](CLAUDE_QUOTA_EVIDENCE.md).
**Received** is local UTC receipt time, **not** a provider observation
timestamp. A redraw can repeat a cached value. Identical readings do not
refresh a window's timestamp, including when another window changes.
Status line readings expire at the reported reset or 15 minutes after first receipt,
whichever comes first. Both elapsed time and UTC enforce these limits; moving
the wall clock back cannot extend a retained receipt. The next publication
removes expired values. If the first callback for a window arrives at or
after its reported reset, Cerith marks that window expired, not waiting.
Changing a percentage cannot revive a window whose reset Cerith already saw pass,
including after the clock moves back. The callback has no renewal or reset-event
ID: even an extraordinary refill with the same already-reached `resets_at` cannot
be distinguished from a redraw with a different percentage. It stays unavailable
until a distinguishable future reset is reported. For each group, Cerith remembers
the eight latest distinct expired reset instants until permission is revoked or the
service stops. Older instants are compacted into a per-group cutoff: after a
large clock correction, a report at or before that cutoff stays unavailable
(`callback_reset_unverified`), rather than being presented as fresh. A genuinely
new future reset above that cutoff is eligible even if it precedes a later
reset remembered after a clock jump. The other group is unaffected.

A missing or invalid callback also leaves a fingerprint of the last usable
reading withdrawn from each group. An unchanged redraw cannot restore it;
a changed percentage before the reset may be a new local receipt, but is
not evidence of a fresh provider observation or account identity.

The last callback wins, even across terminals; there is no authenticated
identity in this protocol. Do not mix accounts. Changed windows receive
separate opaque history scopes. Widget and History report **unverified**
values (`Stale`/`Unknown`). Numeric History shows raw local receipts, not
a fresh chart or statistics. There is no automatic login or billing fallback.

## Trust boundary and verification

The command accepts one bounded UTF-8 event (256 KiB, depth 16, unique
properties). It passes at most 2 KiB of reconstructed public window data
over a separate local named pipe. It never writes an event file. The
receiver checks the schema again. Invalid input can send a fixed invalidation
marker without echoing the rejected event. Delivery is best effort; a
closed or busy receiver can miss an update. A short-lived command can exit
with code 2 if disabled, disconnected or invalid. No quota value is
printed. Raw events can include paths, IDs and private metadata: do not log
them. The service persists scalar metrics only if history is enabled.

The receiver requires an exclusive [local pipe](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createnamedpipea)
with the current user's ACL and remote clients rejected. Both ends check
the Windows session. Other programs under the same user/session are not
isolated or authenticated as Claude. The sender does not reuse credentials.
Nothing here depends on a private OAuth endpoint. The documented
[CLI](https://code.claude.com/docs/en/cli-reference) does not identify a
standalone quota read. The [SDK report](https://code.claude.com/docs/en/agent-sdk/typescript#sdkassistantmessage)
requires an in-session `/usage` prompt; the experimental control type is
not evidence of a separate read-only CLI command.

[Tests](../tests/Cerith.Integration.Tests/ClaudeStatusLineRelayTests.cs)
exercise synthetic stdin, the callback pipe, metric IPC, production
formatters, isolated SQLite, expiry, revocation and reconnection. These
are **not** a real client launch, a verified live account comparison, a
cross-user login test or a visual accessibility check. Real client setup,
callback delivery under its command timeout and account parity remain
unverified.
