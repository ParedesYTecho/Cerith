# Claude API capacity is not a Claude seat

Checked 2026-12-13 against the providers' public documentation. No private account,
provider API call, CLI login, workload or policy change was used to qualify these paths.
Only the direct response **projection** below has an executable offline check.
An installed SDK, a supported model name and a deployment are not readings.

## Reproduce the direct API projection

Use Python 3.11+ from the repository root, not a live request:

```powershell
'{"anthropic-ratelimit-requests-remaining":"4","anthropic-ratelimit-tokens-remaining":"1000"}' | python -I -B tools/preview_anthropic_api_rates.py
python -B -m unittest tools.tests.test_preview_anthropic_api_rates
```

[The preview](../tools/preview_anthropic_api_rates.py) accepts one JSON object
of **only** the [documented rate fields](https://platform.claude.com/docs/en/api/rate-limits),
as strings (8 KiB maximum). Never supply full headers or a request. Unrelated or
case-duplicate field names fail without echo. The example gives four requests
and a token count rounded to the nearest thousand, not four messages on a plan.

| Direct Messages API response | What the projection preserves |
| --- | --- |
| `anthropic-ratelimit-requests-*` | Request limit, remaining count and full replenishment time independently when present. |
| `anthropic-ratelimit-tokens-*` | The applicable restrictive meter, not a number to add to the input/output meters. |
| `anthropic-ratelimit-{input,output}-tokens-*` | Separate input and output capacity. Token **remaining** values have resolution 1,000: even a reported zero is rounded. No derived percentage, clamping or claim of exhaustion. |
| `anthropic-priority-{input,output}-tokens-*` | Distinct Priority Tier meters when supplied. No inference from standard traffic. |
| `retry-after` | Delay in seconds, not the RFC 3339 replenishment instant. A 429 may lack this field, including a spend-cap rejection. |

A future reader would need an existing authorized caller to project just these
response fields and bind a trusted observation time, route, organization,
workspace, group and tier outside the public sample. Do not generate traffic
for a reading or join old responses across scopes. The preview does not install
such a reader or publish anything to live views or history.

## Organization interfaces

These are separate permissions and data classes, not fallbacks for a missing
subscriber window. See [API versioning](https://platform.claude.com/docs/en/api/versioning)
and [Admin API platform restrictions](https://platform.claude.com/docs/en/manage-claude/admin-api).

- **Configured ceilings.** [Rate Limits API](https://platform.claude.com/docs/en/manage-claude/rate-limits-api),
  `GET /v1/organizations/rate_limits` and `GET /v1/organizations/workspaces/{workspace_id}/rate_limits`.
  Requires organization-level authority on the direct API. Group by `group.id`,
  not an entry ID or display name. Different model versions can share a bucket.
  A workspace list defaults to overrides; `include_inherited=true` also returns
  inherited values with a source. RPM, input TPM and output TPM are limits,
  **not** remaining counts. A missing override is not unlimited.
- **Historical requests, tokens and cost.** [Usage and Cost Analytics](https://platform.claude.com/docs/en/manage-claude/usage-cost-analytics-api),
  `GET /v1/organizations/analytics/{usage,cost}`, beta `analytics-usage-cost-2026-08-24`.
  Console Admin credentials or Enterprise `read:analytics` are distinct from a
  consumer login. Cost amounts are decimal strings in USD cents: `amount` is
  after discounts, before credits. Priority commitments can have zero token cost
  here with the separate commitment fee absent. Neither [legacy reports](https://platform.claude.com/docs/en/manage-claude/usage-cost-api)
  nor [daily Claude Code analytics](https://platform.claude.com/docs/en/manage-claude/claude-code-analytics-api)
  show instantaneous subscriber capacity.
- **Enterprise member spend.** [Spend Limits API](https://platform.claude.com/docs/en/manage-claude/spend-limits-api),
  `GET /v1/organizations/spend_limits/effective` requires Enterprise `read:spend_limits`.
  This contains sensitive member rows, not a public fixture. On the *effective*
  row only, null amount means no spend cap and string zero means included usage
  only. The monthly period resets at 00:00 UTC on day one. Period-to-date spend
  uses decimal strings in minor billing units, can have fractions and can read
  zero during an outage. Do not infer a balance or apply those null semantics
  to a configured row or the SDK usage report.

## Where the same model name draws from a different pool

| Route | Capacity boundary, usage evidence and blocker |
| --- | --- |
| [Bedrock runtime](https://docs.aws.amazon.com/bedrock/latest/userguide/quotas-runtime.html) | AWS Service Quotas by account, model, route and region. Runtime inference APIs such as InvokeModel and Converse share the model quota. RPM depends on model; runtime TPM combines input and output. [Initial reservation and model-specific output burndown](https://docs.aws.amazon.com/bedrock/latest/userguide/quotas-token-burndown.html) make subtraction unsafe: [CloudWatch AWS/Bedrock](https://docs.aws.amazon.com/bedrock/latest/userguide/monitoring-runtime-metrics.html) reports input/output activity and an approximate `EstimatedTPMQuotaUsage`, not the live admission counter. |
| [Bedrock Mantle](https://docs.aws.amazon.com/bedrock/latest/userguide/quotas-mantle.html) | Independent AWS quotas per model and region with separate input and output TPM. [AWS/BedrockMantle](https://docs.aws.amazon.com/bedrock/latest/userguide/monitoring-mantle-metrics.html) has its own `TotalInputTokens` and `TotalOutputTokens` metrics. Neither the runtime meter nor a direct Anthropic header is interchangeable. |
| [Claude Platform on AWS](https://platform.claude.com/docs/en/build-with-claude/claude-platform-on-aws) | Anthropic-managed pool separate from both Bedrock and the direct API. AWS Marketplace billing, Claude Console limits. The cloud Admin API list supports beta usage/cost analytics here, not the organization Rate Limits reads above. |
| [Google managed, AnthropicVertex](https://platform.claude.com/docs/en/build-with-claude/claude-models-on-google-cloud/google-managed) | [Google's Claude-specific rules](https://docs.cloud.google.com/gemini/platform/models/partner-models/claude/quotas) use location-specific shared lineages on global and multi-region routes for launches after 2026-05-26. Fast mode there has its own bucket. Older launches and direct regional routes use per-model quotas; check combined vs split TPM. Google warns that estimates/refunds affect quota-page usage. Metrics Explorer `token_count` measures activity, not remaining quota. Google Cloud billing. |
| [Anthropic managed on Google Cloud](https://platform.claude.com/docs/en/build-with-claude/claude-models-on-google-cloud/anthropic-managed) | [Distinct project organization and IAM grants](https://platform.claude.com/docs/en/build-with-claude/claude-models-on-google-cloud/overview), global endpoint, Google Cloud Marketplace bill. Anthropic controls limits; its cloud Admin API list includes rate-limit reads and beta usage/cost analytics. Not an Agent Platform quota. |
| [Microsoft Foundry](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/claude-models-quotas-limits) | Subscription + model + version + deployment type: Global Standard shares capacity across regions and resources; Data Zone Standard shares within its zone. Foundry quota view for assigned RPM/input/output TPM; [standard Anthropic token headers are absent](https://platform.claude.com/docs/en/build-with-claude/claude-in-microsoft-foundry). [Claude Consumption Units](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/claude-models-billing) measure Azure Marketplace billing, not plan windows. |

For every managed route, no compatible owner-bound, live **remaining** sample
was supplied. Keep configured limits, activity, costs, throttling and model
eligibility separate. Never turn a default quota table into the user's quota.
