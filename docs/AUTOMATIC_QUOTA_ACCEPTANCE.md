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

Since #133, [Claude Code](CLAUDE_STATUSLINE_CALLBACK.md) and [Antigravity](ANTIGRAVITY_STATUSLINE_IMPORT.md#passive-callback-boundary) support opt-in passive receipt with synthetic Windows tests. Both still require client-side setup; neither single-step activation nor live-account qualification is established. The table below predates these changes.

## Desktop route gates (snapshot at 4be600f)

| Provider / route | Evidence | Remaining gate |
|---|---|---|
| Codex app-server | [First-party protocol](https://github.com/openai/codex/tree/main/codex-rs/app-server), typed rate-limit read/events. The installed signed desktop package was detected. | Confirm an authorized read-only transport without launching into a real profile that can initialize storage, refresh auth or use an unverified endpoint. Existing Cerith integrations are not proof for this app-server route. |
| Claude Code | [Official status line](https://code.claude.com/docs/en/statusline) emits limits during ordinary use when provided. CLI presence was detected. | Implement optional passive callback with no file/manual copy. Callback configuration is separate from the current Cerith grant; it is not one-step acceptance until solved. No independent no-prompt get_usage call was verified. |
| Antigravity | [Official CLI statusLine](https://antigravity.google/docs/cli/statusline/) emits scoped usage data. Desktop alone is not the CLI. | No compatible agy CLI found in the initial check. No private language-server RPC, auth reuse, headless prompts or automatic polling of a route not allowed for polling. Qualify passive callback with fixtures. |
| GitHub Copilot | [SDK account.getQuota](https://docs.github.com/en/copilot/how-tos/copilot-sdk/features/usage-and-billing#account-quota-and-premium-interactions) documents server response fields. | A VS Code shim is not a verified standalone Copilot CLI. Verify runtime provenance and whether reset/age is reliable; a receipt time or cached snapshot is not a reset. |
| OpenCode Go | [Documented usage endpoint](https://opencode.ai/docs/console/go/) provides rolling (5-hour), weekly and monthly meters. | Existing automatic endpoint adapter needs an explicitly authorized credential mechanism. Do not copy secret files or send a model request merely to check a meter. |

Comparable implementations such as T3 Code and TokenTracker are evidence of
candidate routes, not grants, provider authorization or live agreement.
