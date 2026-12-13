# Claude Desktop: automatic local plan readings

In **Sources**, enable **Claude Desktop cache** (`claude-desktop`) and save.
This permission is off by default and independent of the [Claude Code status line](CLAUDE_STATUSLINE_CALLBACK.md)
and all imports. No setup inside Claude, manual export, client launch, prompt,
sign-in or network request is needed. This route can display only what a
compatible Desktop installation has already recorded. It cannot force a refresh.

## Meaning and limits

- The two widget IDs are `ai.claude-desktop.quota.five_hour.remaining` and
  `ai.claude-desktop.quota.seven_day.remaining`. Both represent **remaining
  percentage at the recorded time** (`100 - used`), not tokens, spend, a
  prediction or a claim about a Claude Code session. Time is the sample's
  Unix millisecond timestamp, never the file's modification or read time.
- Desktop can pause sampling even while open. Readings are always **Stale /
  Unverified**. Cerith checks the dedicated cache at startup and every 30 seconds,
  rechecking the grant and replaying the filtered result to widgets every five
  seconds. Revocation clears the meters and stops the reader. A bad or absent
  file clears the values at the next read. At 30 minutes the sample expires,
  including when the wall clock rolls back during a run.
- A single organization is **not proof of the active account**. The latest
  Desktop observation can predate an account change. No account is identified,
  no series is created, and no Desktop cache reading enters the history queue,
  even with recording on. There is no model breakdown or reset timestamp:
  a window length does not establish a reset, and unidentified fields are not
  interpreted. A missing meter is unavailable, not zero or an older sample.
- The [official status line](https://code.claude.com/docs/en/statusline) is
  separate: when configured and emitted by Claude Code it can include explicit
  reset times. The [CLI reference](https://code.claude.com/docs/en/cli-reference)
  does not specify a standalone noninteractive subscription query. Neither
  route is silently substituted for the other.

## Read boundary

Only the leaf `plan-usage-history.json` in the following fixed Windows folders
is eligible. No package enumeration, command execution or profile scanning:

1. `%APPDATA%\Claude`
2. `%LOCALAPPDATA%\Claude-Data\Claude_pzs8sxrjxfjjc`
3. `%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude`

The reader pins each directory and checks the open file handle before reading.
It refuses non-fixed drives, reparse points (including junctions), hard-linked
files, conflicting writers, files over 1 MiB, and multiple candidate files.
A redirected or inaccessible installation may therefore show no reading.
No private path, identifier, file body or exception text is published.
The read buffer is cleared after projection.

Only schema version 2 is accepted, with at most 8,192 samples and JSON depth 6.
Each sample must carry a positive, nonfuture integer millisecond `t`, an
organization UUID `org` and an object `u`. Reject mixed organizations, duplicate
JSON names or a tie for newest time. Read only the newest row's `u.fh` and
`u.sd` (0–100 percent used; null/missing means absent). Unknown fields, including
possible financial or model-related keys, do not become measurements.

## Evidence and validation boundary (2026-12-13)

This file is **not a published Anthropic API**. Independent reader snapshots:

- ClaudeUsageTray [schema notes](https://github.com/jcyrio/ClaudeUsageTray/blob/29a03e349615007708260d67fcac7a660e735cfe/README.md)
  and [Windows reader](https://github.com/jcyrio/ClaudeUsageTray/blob/29a03e349615007708260d67fcac7a660e735cfe/UsageReader.cs)
  identify v2, the Windows classic and legacy MSIX locations, and both percentages.
- CC Same's [reader and synthetic v2 test](https://github.com/songkeys/cc-same/blob/0aeac46aadf868f30f8e5bce6a1165d78907e227/crates/core/src/usage.rs)
  show the organization key, millisecond time and optional meters.
  Its [Windows notes](https://github.com/songkeys/cc-same/blob/0aeac46aadf868f30f8e5bce6a1165d78907e227/docs/how-it-works.md)
  describe the newer Store root and pauses in background sampling. Cerith
  does not read other files to associate organizations with accounts.
- Barista's [usage specification](https://github.com/cb-117/barista/blob/92752de0c134d5ee30a6b2a7ab9c7950ab22977e/docs/USAGE.md)
  corroborates the newest-time rule and absence of reset times. Cerith does
  not use that project's credential or network fallback.

[Isolated tests](../tests/Cerith.Integration.Tests/ClaudeDesktopUsageTests.cs)
use generated temporary files and a private test pipe/database. They cover
opt-in, all three locations, timestamps, malformed data, ambiguous ownership,
hard links, junctions, contention, revocation, IPC, widget formatting and
history exclusion. They do **not** certify a live client version, account,
freshness, physical rendering or uninterrupted availability. The Windows
check found no eligible direct file at the classic/legacy locations and a
redirected Store root; it did not traverse the redirection. A live match with
the provider display remains unverified.
