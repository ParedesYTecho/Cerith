# Mistral API and Vibe Code budgets

The optional source uses [Mistral's documented beta budget GET](https://docs.mistral.ai/api/endpoint/beta/billing)
and the [public API key header](https://docs.mistral.ai/openapi.yaml), not a
model, agent session, browser login or the Enterprise Admin API. Mistral
returns the API and Vibe budgets visible to the caller. With organization usage
permission the month belongs to the organization; on an eligible seat plan
it may instead be the caller's seat month. Do not equate either to a personal
five-hour or weekly window.
[Keys belong to a workspace](https://docs.mistral.ai/admin/identity-access/api-keys).
The budgets are not per-model, per-key, prepaid credits or the Le Chat
subscription. The two percentages are not added together.

## Enable it

Configure the existing eligible key yourself in Windows
**Credential Manager → Windows Credentials → Add a generic credential**.
Set the address to **Cerith/Mistral/Billing**, add a local label as the user
name, and use the credential's password field for the key. Do not put it in
a shell argument, an environment variable or a chat. Then enable
**Mistral API and Vibe Code** in **Sources** and save.

The service reads only that generic credential from the credential set
for its current Windows logon token via [CredReadW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-credreadw).
It does not create, change or remove credentials. A Desktop or CLI sign-in
is not sufficient. The key stays out of subprocess environments and command
lines. This is not a boundary against other apps running as the same user.
After the key is configured and the source granted, acquisition is automatic
and needs no exports. Cerith never signs in, refreshes authorization or sends
a model request for this source.

Cerith sends only GET requests to the fixed Mistral endpoint, with neither
redirects, cookies nor alternate destinations. An unauthorized key is not retried.
A forbidden budget can also mean that a seat has no applicable month yet.
While the source is enabled, Cerith rechecks that same endpoint at most once
per six elapsed hours after each forbidden reply. It never requests more
permissions. A throttled response applies its retry delay. Removing the grant stops subsequent reads
when the supervised service confirms the new configuration. Older versions
do not know this grant: uncheck it before a planned rollback to an older
service. Keep a backup of the layout, grants and history before upgrades.

## Readings

| MetricId | Meaning |
| --- | --- |
| ai.mistral.billing.api.used_percent | Reported API budget consumption percentage. |
| ai.mistral.billing.api.reset | Reported API budget reset time. |
| ai.mistral.billing.vibe.used_percent | Reported Vibe Code budget consumption percentage. |
| ai.mistral.billing.vibe.reset | Reported Vibe Code budget reset time. |

### Personal Vibe windows (fixtures only)

The current source permission covers organization billing-period budgets only.
For **each** budget Cerith requires a single `name: "month"` row with
`counts_for: "customer"`. A success response alone does not distinguish an
organization's budget from a member's private seat month. A pool with a
missing, ambiguous or non-organization owner is unavailable
(`mistral_month_scope_unverified`); its value is not published or recorded.
A labeled sibling cannot supply that proof. Older responses without the
window lists, including the published minimal example, yield no monthly value.
The shipping service does **not** register, publish or record personal five-hour
or weekly metrics. A separate opt-in and its explanation must be added together
in the host and service before these windows can be enabled in the app.
The prepared reader, tested with an explicitly enabled fixture, uses
`ai.mistral.billing.vibe.user.5h.used_percent` and
`ai.mistral.billing.vibe.user.weekly.used_percent` (or `.reset`).

The personal IDs use only a reported `vibe_budget.windows[]` row with
`counts_for: "user"`, a matching `name` (`5h` or `week`), a positive allocation
and the actual `usage_percentage`. If the enclosing Vibe budget is unallocated,
no personal window is published. Seat and customer rows are never substitutes.
A null `resets_at` leaves the reset unavailable, even with a valid zero-percent
reading. Explicit offsets are normalized to UTC. The personal reading expires
at its own reset, at the end of the enclosing billing period, or when the
receipt expires, whichever comes first. Duplicated or invalid personal windows
are errors for that window, not zero usage or a reason to clear its siblings.
Typing a personal metric ID manually does not grant access.

Reported percentages and allocations may be JSON numbers or quoted decimals.
Equivalent exponents and extra trailing zeros keep their exact decimal value.
A number that would round to fit is rejected, including a positive fraction
too small to store. Resets require an explicit offset; fractional seconds
must fit a 100-nanosecond tick without rounding. An omitted
currency is acceptable when organization ownership is independently reported. A currency
code does not change how percentages are read or cause any conversion. Explicit null
with a positive allocation is contradictory, and an unallocated pool shows
no value. No currency amount, credit, pay-as-you-go implication or remaining
allowance is computed from the percentage. Reset time is used only when
explicit and active for that pool; it is not the subscription renewal, and
its presence does not imply a known duration. Cached observations retain
their original receipt time and do not resume after expiry without a new read.

Only the two monthly numeric series are eligible for local History in the
shipping app, and only if recording is enabled. History uses a new opaque
scope after key or reader changes, or a change to the reported monthly owner category. The category alone does not identify
a particular person or seat. Neither keys nor
provider responses go to IPC, history or logs. History uses a compatible
opaque source identity. The widget shows reported times in local time.

The fixtures cover field semantics, synthetic credential blobs, an
explicitly granted fake transport, the local pipe, the widget formatter,
local recording, owner change, expiry and backoff. The reader accepts
printable ASCII key text encoded as UTF-16LE, with an optional final NUL.
The actual Windows setup dialog and vault read have not been tested on an
isolated profile. This is not a live-account or Desktop-client comparison.
To verify live coverage, compare one authorized read to the same organization
and two pools in the [Mistral subscription panel](https://admin.mistral.ai/subscription)
without creating a key, starting a model or changing a plan as part of the test.
