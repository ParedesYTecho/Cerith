# Status line setup: offline decision only

**Real installation: blocked, not inspected.** This [test-only planner](../tests/Cerith.Telemetry.Tests/Providers/AI/StatusLineSetup/StatusLineSetupPlanner.cs)
has no settings reader, updater, client invocation, consent action, registration or UI.
A Cerith grant alone does not configure another program. A favorable fixture says
nothing about a real account, available quota or an empty slot on this machine.

## What must be known first (2026-12-13)

| Client | Required evidence, not a discovery procedure |
| --- | --- |
| [Claude Code](https://code.claude.com/docs/en/statusline) | [Precedence](https://code.claude.com/docs/en/settings#settings-precedence): managed, session `--settings`, local project, shared project, user. Inspecting only a merged value would miss a masked command. A user preference would reach other projects, not just one folder. [Windows policy](https://code.claude.com/docs/en/managed-settings) includes server, machine and user registry, file and host policy. Any management or uncertainty blocks this candidate. |
| [Antigravity CLI](https://antigravity.google/docs/cli/statusline/) | [Persistent CLI profile](https://antigravity.google/docs/settings/?tab=cli) with [one documented custom slot](https://antigravity.google/docs/cli/reference/). A disabled command is still present. `stack_with_default: true` retains the built-in display only, not a second custom command. Workspace hooks, title, desktop settings and usage indicators are not alternative slots. |

Only a trusted interactive Windows CLI, ordinary settings sources, positively
permitted customizations, complete up-to-date evidence across the intended
scope, and a separately verified receiver supporting the exact route can
qualify. Defaults deny. This excludes unknown or nonstandard session overrides,
[restricted sources and safe mode](https://code.claude.com/docs/en/cli-reference),
untrusted folders, and [hook restrictions](https://code.claude.com/docs/en/settings-reference#disableallhooks).
The caller would have to establish those facts independently, **not** from
settings JSON, a process name or a PATH match. No such adapter is enabled.
Conservative fixture versions: three-part Claude 2.1.243+ in 2.1
([idle reset fix](CLAUDE_QUOTA_EVIDENCE.md)) and Antigravity 1.5.29+ in 1.5
([account refresh fix](ANTIGRAVITY_STATUSLINE_IMPORT.md)). Other branches need review.

## Contract for synthetic inputs

Supply only relevant scope fragments (UTF-8 JSON, 8 KiB, depth 6; never send
whole settings). `{}` within a scope means verified absence, not missing
information. The context flags are separate from these examples:

- Claude: `{"user":{},"project":{},"local":{},"session":{}}`
- Antigravity: `{"profile":{}}`

Missing scopes, duplicate keys, extra fields or ambiguous input cannot
qualify. Any `statusLine` key, even null, false, malformed or already Cerith,
blocks the slot. The planner neither extracts the command nor returns it.
Claude tolerates explicit `disableAllHooks: false`, never true; the managed
key `allowManagedHooksOnly` is never expected in these fragments.

`PreviewOnly` describes a user/profile `statusLine` of type `command`,
the fixed image name `Cerith.TelemetryService.exe` and separate literal
tokens `--statusline` and either `claude-callback` or `antigravity-callback`.
It produces no executable command, path, replacement JSON, chaining or grant.
Claude can use Git Bash or PowerShell on Windows; AGY uses cmd. Rendering
an absolute trusted path safely for different shells is intentionally unsolved.
Any future install needs specific consent, a fresh check for races and policy
changes, a reversible edit preserving unrelated fields, and evidence the
receiver works without disrupting the user's display. Never probe with a
prompt or a billable turn.
