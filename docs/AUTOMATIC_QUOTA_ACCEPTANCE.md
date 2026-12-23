# Automatic quota acceptance (CER13Q-AUTO)

An optional manual import is a fallback. It does not complete an automatic
route. After a single explicit source activation, Cerith must acquire and
refresh while the provider makes the field available, without asking the user
to copy or export a snapshot. If setup in the provider is still necessary,
state that dependency; do not mark single-step activation delivered.

## Qualification

- Record the first-party interface, pinned or minimum compatible client,
  authentication boundary, how polling or events get data and what each field
  actually means. No prompts, hidden login, secret extraction, unsupported
  interfaces, automatic account/settings changes or paid usage to check quota.
- Gate each adapter individually, make revocation stop acquisition, use one
  bounded reader per local owner, and use events or paced refresh with backoff.
  Drop stale account scope rather than showing another user's data.
- Preserve explicit 5-hour, weekly and other windows separately. Keep shared
  groups, model/family limits, credits, activity, and admission distinct. Never
  derive a reset date, allowance or balance from usage or a read timestamp.
- Verify grant → background read → IPC → widget and optional history with
  fixtures. Report separately whether a provider read on a compatible,
  already-authenticated local client succeeded. A missing client does not
  block implementation with a verified contract and fixtures.
- Do not publish values, account identifiers, auth output or raw callback
  payloads. Treat the absence of a field as unknown, not zero.

## What to turn on, and what you can actually see

Open **Sources**, select the named route and save. In the **AI** workspace,
open **Quotas** to see fields reported by enabled sources. A missing field
is not zero. These Windows checks distinguish data that went through Cerith
from evidence visible only in the provider's client.

| Select in Sources | What to expect | Evidence and limits |
|---|---|---|
| **Codex** | Uses the existing ChatGPT sign-in saved by Codex to read the ordinary account's reported windows and resets. API-key sessions are not supported. | The [production reader](PROVIDERS_AI_QUOTAS.md) was compared with the official usage UI and app-server on 30 September (commit `3c3db6d`). This is **not** a fresh live test of the current candidate. The separate app-server adapter is not selectable; see below. |
| **GitHub Copilot** | Needs GitHub CLI (`gh`) already signed in to github.com. Category quota and account reset are separate; an account reset is not automatically a category reset. | On 18 December two fields from Cerith's reader, local pipe and widget formatter matched an immediate official CLI read. Two other requested fields were not fresh. This was not an on-screen comparison or a live test of [the Copilot SDK](COPILOT_SDK_QUOTA_EVIDENCE.md) or [legacy Free counters](COPILOT_FREE_QUOTA.md). |
| **Claude Desktop** | No CLI or Claude configuration. Reads locally recorded 5-hour and 7-day remaining percentages; no reset time. Cannot refresh Claude or verify the account. | On 18 December the [production reader](CLAUDE_DESKTOP_USAGE.md) found two expired windows; removing the test grant withdrew both. On 19 December a single authorized read again delivered an expired result over local IPC. No current percentage or on-screen value was verified; see the check below. |
| **Claude Code** | Needs `claude` 2.1.273 or later on `PATH`, signed in from a terminal. Its AI card [asks by itself while on screen, and Refresh asks at once](CLAUDE_STATUSLINE_CALLBACK.md#refresh-on-request), for the 5-hour and 7-day values with resets; or set up the optional status line if that slot is free. | On 2026-12-22 both live percentages in the widget matched the installed client's own report, with resets and without a model turn. With an expired terminal sign-in the card explained the missing limits. No per-model balance. Automatic asking has not had a long run with a real account. The [SDK control](CLAUDE_SDK_CONTROL_EVIDENCE.md) is a separate investigation. |
| **Antigravity CLI** | Needs `agy` 1.6.0 or later on `PATH`, signed in. Its AI card [asks by itself while on screen, and Refresh asks at once](ANTIGRAVITY_STATUSLINE_IMPORT.md#refresh-on-request); or set up the optional status line. The Desktop panel is not a feed into Cerith. | On 2026-12-22 agy 1.6.2 delivered live Gemini 5-hour and weekly readings with resets to the widget. Third-party pools were not reported for that account. Automatic asking has not had a long run with a real account. |
| **OpenCode Go** | Needs a configured Go API key. The [automatic reader](OPENCODE_GO_REFRESH.md) reports shared rolling, weekly and monthly **used** percentages and explicit resets, not credit or per-model balances. | Refresh and backoff verified with synthetic transport. No live Go account comparison in these checks. |
| **OpenRouter free models** (local candidate) | After [one-time setup](OPENROUTER_DAILY.md) with a regular API key at the explicit Windows Credential Manager target and a separate source grant, Cerith requests the provider's **remaining free-model requests for the current UTC day**. Not credits, token balance, an inferred reset or guaranteed availability. | Verified with synthetic credentials, transport, local IPC and history; the widget withholds expired or ambiguous receipts. No real vault read, live OpenRouter account comparison or production deployment is claimed. |

**Claude display check, 19 December.** The production reader used a temporary
Cerith grant and the existing dedicated cache. Its filtered data went through
a private local pipe to the widget formatter. The live check reached
`desktop_expired`, but its assertion expected an ASCII hyphen instead of the
widget's em dash (—); it did not record separate verified results for both
windows. A synthetic two-window test checks the actual em dash, the
Unavailable state and the Expired label. The live profile was not read again.

### Why the Codex client can show a quota that the app-server adapter cannot

On 19 December the existing official Desktop client's read-only usage control
returned the ordinary bucket with a percentage and reset for **two explicitly
reported windows: 300 and 10,080 minutes**. This external check did not run
a model, open a session, read a credential or change the account. It did
not exercise Cerith or establish model-specific limits.

The signed Store CLI on that PC reported `0.178.0-alpha.5`. It has no
standalone quota subcommand. Its `app-server proxy` can attach to a running
control socket, but the read-only `app-server daemon version` check could
not connect to the default socket (Windows error 10050). The existing
app-server used default stdio, not an advertised listener. No daemon was
started or probed elsewhere. Even with an accessible transport, the
[separate fixture-tested reader](CODEX_APP_SERVER_READER.md) is pinned to
`0.177.4`, has no production registration and requires a read-only
connection bound to the active user and workspace. Do not start a second
server, relax the version check or reuse a credential to turn an external
control reading into an alleged Cerith result.

For other services, use the [route inventory](QUOTA_ROUTE_EVIDENCE.md) and
[provider contracts](PROVIDERS_AI_QUOTAS.md). T3 Code and TokenTracker are
references for possible interfaces, not proof of consent or of live agreement.
