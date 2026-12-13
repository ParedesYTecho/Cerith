# OpenCode Go: automatic refresh and alternative transports

Checked 2026-12-13. See [the six published metrics](PROVIDERS_AI_QUOTAS.md#cer-m3-004---opencode-go-quota). No manual usage export is required.

## Shipped reader

After opt-in, the [documented Go usage request](https://opencode.ai/docs/console/go#usage) reads the three shared windows (rolling five-hour, weekly, monthly) for the selected API-key owner. It does not start a client or a server. Cerith reports the used percentage and the explicit reset for each window, not per-model remaining credit. A pre-use rolling reset can move. A denied key or coverage failure (401/403) clears cached values; the reader neither tries a different account nor interprets a denial as a balance.

A successful request that straddles a clock discontinuity cannot replace `clock_changed` with pre-change windows. The next eligible poll can populate the cache again. A rejection or throttling response still applies; in particular a clock jump must not bypass a server's `Retry-After`. The credential observation, owner generation and clock sample are taken in state-update order. A credential replaced before request admission cannot start a poll under a newer generation.

For a 429, [`Retry-After`](https://www.rfc-editor.org/rfc/rfc9110.html#section-10.2.3) can be a duration or an HTTP date. Durations are unchanged. A future target relative to the response's `Date` yields a delay in the origin's own clock. Without a coherent date pair, Cerith advances the pre-request UTC sample by the monotonic request time, never by the local wall-clock jump. An out-of-bounds elapsed time cannot shorten the delay. A nonpositive fallback uses the existing bounded backoff.

`OpenCodeGoQuotaProviderTests` exercises both directions of clock change with and without a concurrent local observation, next-poll recovery and 429s with delta seconds or an absolute target (origin date, no date and inconsistent dates). Transport and credentials are synthetic. No live Go account, private store or comparison with the Console was used for this check.

## Why not attach to an arbitrary local server?

- [T3 Code v2](https://github.com/pingdotgg/t3code/blob/7fe13986147bf970ff7d7294b7811d16a46118ef/packages/provider-opencode/src/server/v2/usageLimits.ts#L71-L144) uses [OpenCode's experimental usage API](https://opencode.ai/docs/build/api). Its [protocol](https://github.com/anomalyco/opencode/blob/48c04aa5badffd0b865eeb60a6e3d7021b92bd3f/packages/protocol/src/groups/usage.ts#L8-L24) and [schema](https://github.com/anomalyco/opencode/blob/48c04aa5badffd0b865eeb60a6e3d7021b92bd3f/packages/schema/src/usage-limits.ts#L9-L76) distinguish optional Go limits, a limited flag, reset milliseconds, and separate workspace budgets. A workspace ID does not distinguish members.
- The [v2 service](https://github.com/anomalyco/opencode/blob/48c04aa5badffd0b865eeb60a6e3d7021b92bd3f/packages/core/src/usage-limits.ts#L35-L76) resolves a credential, selects a [configurable Console origin](https://github.com/anomalyco/opencode/blob/48c04aa5badffd0b865eeb60a6e3d7021b92bd3f/packages/core/src/console-access.ts#L9-L14), reads budgets and can request a provider reload. The [CLI connection path](https://github.com/anomalyco/opencode/blob/48c04aa5badffd0b865eeb60a6e3d7021b92bd3f/packages/cli/src/services/server-connection.ts#L27-L98) can start or replace a server. A GET on loopback alone proves neither process ownership nor a side-effect-free read. No server was probed or started. The observed installed package was v1.17.9, not this v2 implementation.
- [TokenTracker](https://github.com/xiufengsun/TokenTracker/blob/3cf3b8f7ca6948853a4a278a285d1fba0dc4881d/src/lib/opencode-go-limits.js#L17-L52) also discusses a legacy route and page-derived values. Cerith does not copy cookies, try alternate hosts or compute quota from local spend.

Revisit v2 when a supported attachment to an already-running, verified, same-user server can bind the selected member and trusted Console origin, avoid reloads and credential extraction, and enforce the reader's existing bounds and redirect policy. The direct reader does not depend on v2.
