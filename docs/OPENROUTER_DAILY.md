# OpenRouter free-model requests

**AI > Quotas > OpenRouter free models** shows how many free-model requests
OpenRouter reports left for the current UTC day. It is not a credit balance,
a per-minute limit or guaranteed access. Account, endpoint and BYOK exemptions
can differ, and other limits may still block a request.

## Set up once

1. In Windows Credential Manager, under Windows Credentials, add a generic
   credential with address `Cerith/OpenRouter/FreeRequests`, a local user
   label and a **regular OpenRouter API key** as the password. Never use a
   management or provisioning key. Do not send a key in chat or shell arguments.
2. In Cerith **Sources**, enable **OpenRouter free models** and save. This
   grant (`openrouter-daily`) does not enable recording or any other provider.
   No file export, CLI, sign-in or model call is needed.
3. For a permanent layout row use **Text**, format **0**, and
   `ai.openrouter.quota.free_utc_day.requests.remaining`.

Disable the source and save to stop reads once the collector confirms the
change. Cerith does not create, refresh or remove the Windows credential.
An older service will not recognize this grant: uncheck it before rolling back.

## What is read

Only the named generic credential for the current Windows user is read.
It is not protected from other apps running as that same user. The sole
request is a bearer-authenticated [GET /api/v1/key](https://openrouter.ai/docs/api/api-reference/api-keys/get-current-api-key)
at `https://openrouter.ai`, without redirects, cookies or proxy fallback.
No shared profile, other credential, management endpoint or prompt is used.
The reader rejects a response that does not identify a non-management key
or that marks the key as a provisioning key. This check is **after** the GET;
the user must select the correct key beforehand.

Only [free_model_daily_requests.remaining](https://openrouter.ai/docs/api_reference/limits)
is published, as an integer in requests. The endpoint also returns `limit` and
`used` when available; the current grant does not publish or record those fields.
They are distinct from the USD budget. Missing is not zero. Neither a reset time
nor an allowance is calculated from spend, tier, usage, budget or cadence.

The same reply can report a key credit allowance (`limit_remaining`) and
its cadence (`limit_reset`), as well as an effective USD budget with its own
`resets_at`. That instant applies only to the budget, not the key allowance
or the free-request count. These monetary fields are available only in the
[offline projection](API_BALANCE_PROJECTIONS.md), not through this runtime grant.

The response is capped at 64 KiB with a five-second timeout. Successful
polls are at least one minute apart. For [429 and 503 responses](https://openrouter.ai/docs/api_reference/errors-and-debugging),
Cerith waits at least as long as a valid `Retry-After` specifies, even if the
key or wall clock changes. Both seconds and HTTP dates are accepted, up to
2,147,483,647 seconds. A malformed or longer header defers the next poll by
one day; a missing header uses the ordinary failure backoff.
A 401 or 403 immediately withdraws the count. While the source remains
enabled, it checks the same key again after an hour of elapsed time without
trying another route or changing permissions. A response that explicitly identifies
a management or provisioning key blocks that key until replacement or restart.

The receipt keeps its observation time. At each three-second publication
a new UTC date, an inconsistent clock or an age of two minutes invalidates
the cached count without a forced poll. On receipt, the widget subscription
sets a monotonic deadline for the earlier of two minutes from observation
and midnight UTC. Only a fresh, measured nonnegative integer for the
canonical source, descriptor and one-day window can supply a count.
An incompatible reading clears the visible count without extending its
deadline. A repeated receipt cannot extend it; an older receipt cannot
replace a newer one unless a clock correction made the last receipt appear
more than two seconds in the future and the provider withdrew it as expired.
A new current reading can then recover on the same connection. When UTC
jumps by more than two seconds relative to the monotonic clock, the widget
declines newly arriving receipts dated before the corrected time it just saw.
The exact active receipt keeps its original monotonic deadline. A genuine
in-flight reading that straddles the jump may therefore stay blank until the
next successful poll (normally once a minute). The wire identifies a receipt
by UTC, not by a sequence number. If the clock crosses a previously observed
range again, a new value can be indistinguishable from an expired one. The
widget leaves these timestamps blank until an unambiguous reading arrives.
Multiple retired ranges are represented by their outer bounds rather than
keeping an unlimited receipt log. If the provider withdrawal was missed, reopening the
quota reader clears its clock anchor, or the next later observation replaces it.
A recognized provider status (unavailable, error or stopped) withdraws the
previous receipt and shows no count. Even on a silent
pipe, the widget checks UTC at most ten seconds apart while the dispatcher
is running. A different UTC day, a future observation or an expired receipt
clears the count. Clock changes cannot extend its original monotonic deadline. The temporary preview
reflects expiry on its next refresh (normally once a second).

Changes to the selected credential clear the reading, cancel pending work
and start a new opaque history scope.
Neither the key, its in-memory fingerprint, account metadata nor raw replies
are recorded or sent to the widget.

## Evidence and limits

[Provider fixtures](../tests/Cerith.Integration.Tests/OpenRouterDailyTests.cs)
and [subscription tests](../tests/Cerith.Integration.Tests/MetricSubscriptionTests.cs)
use a fake key reader, clock and HTTP transport, a local named pipe and a
temporary database. No real vault, account or live comparison is claimed. With History
separately enabled, schema v5 preserves the metric ID, one-day window, value
and separate series on reopen. Its public catalog leaves the separate source
and unit labels blank: the ID itself identifies OpenRouter and requests.

Synthetic WinUI views: [one-time setup, dark](assets/openrouter-daily-guide-dark.png)
and [zero requests, light](assets/openrouter-daily-zero-light.png). The latter
shows a reported zero, not the dash displayed when a credential is missing.

### Clock-jump regression (offline)

Run the integration test project in Release with the filter
`FullyQualifiedName~IndependentUserOutcomeAfterTenSecondsOfPipeSilence`.
It publishes one synthetic receipt on a local Windows named pipe, stops
sending frames, jumps UTC by +3600, −3600 or +150 seconds and advances the
monotonic clock by ten seconds. An observer must see no count, in the
Waiting state. On the old widget all three cases still displayed the
previous count (the scheduled timeout was 120 seconds); all three pass
with the change. Normal passage through midnight was already bounded by
the original deadline. This check is not a live-account or rendered UI test.
