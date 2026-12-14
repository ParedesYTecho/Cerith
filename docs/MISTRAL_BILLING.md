# Mistral API and Vibe Code budgets

The optional source uses [Mistral's documented beta budget GET](https://docs.mistral.ai/api/endpoint/beta/billing)
and the [public API key header](https://docs.mistral.ai/openapi.yaml), not a
model, agent session, browser login or the Enterprise Admin API. Mistral
returns two budgets for the organization associated with the selected key.
[Keys belong to a workspace](https://docs.mistral.ai/admin/identity-access/api-keys).
The budgets are not per-model, per-key, prepaid credits or the Le Chat
subscription. The two percentages are not added together.

## Enable it

The key needs see_org_inference_usage. Configure it yourself in Windows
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
redirects, cookies nor alternate destinations. A denied key is not retried
until its local selection changes or that reader restarts. A throttled
response applies its retry delay. Removing the grant stops subsequent reads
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

The provider's response may use numbers or quoted decimals. An omitted
currency in the public example still allows a usable percentage. Explicit null
with a positive allocation is contradictory, and an unallocated pool shows
no value. No currency amount, credit, pay-as-you-go implication or remaining
allowance is computed from the percentage. Reset time is used only when
explicit and active for that pool; it is not the subscription renewal, and
its presence does not imply a known duration. Cached observations retain
their original receipt time and do not resume after expiry without a new read.

The two numeric series are eligible for local History only if recording is
enabled, with new opaque scopes after key or reader changes. Neither keys nor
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
