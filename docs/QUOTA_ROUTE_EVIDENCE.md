# Quota route evidence, 2026-12-13

This is a dated inventory of **routes**, not a list of supported models. A model
served through two accounts, endpoints or products can draw on different pools.
A provider's catalog, context length, API availability, subscription level or
observed token use cannot establish remaining allowance.

Baseline: Cerith `ff8416a5` (before the follow-up fixes), the [original
17 targets](AI_TELEMETRY.md#usage-limits-17-provider-reference-catalog) and
[TokenTracker's 22 row IDs](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/usage-limits.js#L1090-L1095).
One newer row is a configurable mechanism, not a provider. Neither set is a
coverage ceiling. See [source comparisons](AI_QUOTA_REFERENCE_MATRIX.md) and
[exact metric contracts](PROVIDERS_AI_QUOTAS.md).

**Evidence key.** *Adapter* means one of eleven opt-in integrations present at
that base, with [synthetic tests](../tests/Cerith.Telemetry.Tests), not a claim
of live equality. *Candidate* means a source exists but no qualified runtime
adapter at that base. *Preview* means a separate developer fixture, not a live
reading. *Docs* means only first-party documentation or public code checked,
with the missing qualification in the row. For unversioned pages the date
above is the review date, not the provider's release date. No credentials,
account panels, model turns or paid calls were used for this inventory.

## Original 17 targets

| Product and primary evidence | Observation and scope | Cerith boundary or next check |
| --- | --- | --- |
| [Antigravity](https://antigravity.google/docs/plans/) | Personal plan limits vary. The observed local quota summary separates Gemini and third-party 5h and weekly buckets where supplied. | Historical loopback is retired. The legacy grant remains unavailable; the local CLI import is a separate opt-in and not verified with a live account. |
| [Ark Agent Plan](https://docs.volcengine.com/docs/ark/get-afp-usage-api?lang=zh) | Personal AFP: 5h, weekly and monthly via CLI, daily via GetAFPUsage (2024-01-01); the latter's reset is in milliseconds. | Adapter: qualify both calls under one profile. No team seat extrapolation. |
| [Ark Coding Plan](https://github.com/volcengine/ark-cli/blob/v1.0.37/skills/arkcli-usage/references/arkcli-usage-plan.md) | CLI v1.0.37 coding-plan session, weekly and monthly percentage used and times. | Adapter: personal SSO only. Session is not automatically 5h; do not borrow AFP or team windows. |
| [Claude Code](https://code.claude.com/docs/en/statusline) | Status line exposes applicable 5h and seven-day use and reset seconds. A gateway spend cap is separate. | Candidate: validate subscriber, owner, client version and model-specific SDK buckets separately. A shared percentage is not Opus or Sonnet remaining. |
| [Codex](https://developers.openai.com/codex/app-server/) | App-server account rate limits are an alternative to the standard ChatGPT-backed usage response. | Adapter: observed read-only backend for the ordinary bucket. Use reported durations and reset times only. No substitution of API billing, a second pool or an arbitrary host. |
| [Command Code](https://commandcode.ai/docs/resources/usage-limits) | 5h and weekly pacing caps over monthly credits; Go can switch to per-model credits on renewal. Extra pay-as-you-go credits are separate. | Adapter: used percentages, resets and subscription fields. Not a monthly or per-model credit balance. |
| [Cursor and Grok Build legacy](https://docs.grok.com/build/agents-window/help/models-and-usage/usage-limits) | Individual total, Auto, API and observed Grok Bot period percentages. [Team spend](https://docs.grok.com/build/agents-window/account/teams/admin-api) is a different dataset. | Adapter: observed routes, not guaranteed stable. Requalify unified plans before relabeling older periods or adding them to Grok. |
| [Devin](https://docs.devin.ai/admin/billing) | Separate included allowance, on-demand consumption and enterprise billing. [Desktop legacy](https://docs.devin.ai/desktop/accounts/usage) has different credit rules. | Candidate: require matching product, plan generation and seat or organization. Enterprise usage does not prove a personal balance. |
| [Gemini CLI / Code Assist](https://geminicli.com/docs/resources/quota-and-pricing/) | [Agent mode and CLI share limits](https://docs.cloud.google.com/gemini/docs/quotas) for eligible users. [New Standard and Enterprise sales ended](https://docs.cloud.google.com/gemini/docs/codeassist/sunset) 2026-10-09. | Candidate: qualify existing license, project and bucket. No API key, Vertex or token-count substitution. |
| [GitHub Copilot](https://docs.github.com/en/copilot/how-tos/manage-and-track-spending/monitor-ai-usage) | CLI-backed snapshots for chat, completions and premium interactions: percent remaining, reset, unlimited and source flags. | Adapter: keep token billing separate. [Shared pools and member budgets](https://docs.github.com/en/copilot/concepts/billing-and-usage/organizations-and-enterprises/budgets) can constrain access independently. |
| [Grok Build](https://docs.grok.com/build/agents-window/help/models-and-usage/usage-limits) | Paid X Subscription pools first-party usage weekly across Build, Bot and apps; legacy plans can have two monthly pools. Third-party spend and prepaid credit are separate. | Candidate: compare selected product and owner. [Synthetic protocol checks](../tools/README.md) cannot confirm installed-client renewal or real allowance. |
| [Kimi Code](https://www.kimi.com/en/help/membership/membership-update-rules) | New qualifying plans: rolling 5h, not a universal weekly limit. Check [Code Console](https://www.kimi.com/code/docs/en/kimi-code/membership.html) or CLI `/usage`. | Candidate: distinguish existing plans, missing weekly window and shared membership credits. Session traces are not allowance. |
| [Kiro](https://kiro.dev/docs/billing/) | Included monthly credits, [add-on](https://kiro.dev/docs/billing/add-on-credits/) and unexpired bonus balances are independent. | Adapter: CLI ACP with owner checks. Included reset is not the expiry of every grant. Renewal still needs evidence. |
| [OpenCode Go](https://github.com/anomalyco/opencode/blob/7aceb4b1c581962b247f9696f409ca2eb7726dd8/services/site/src/docs/content/console/go.mdx#L268-L297) | Go v1 usage: `rolling` explicitly means 5h; weekly and monthly are separate. Percentage used, not dollars, balance or per-model remaining. | Adapter: the current documented path is `/inference/go/v1/usage`, not the original `/zen` path. Use only reported resets; the pre-use reset can move. |
| [Qoder international](https://docs.qoder.com/cli/sdk/cost-usage) | Agent SDK `getUsageInfo()` / `get_usage_info()`: user, add-on and organization package quotas distinct from cumulative session credits. [CLI panel](https://docs.qoder.com/cli/usage) can cross-check. | Candidate: qualify a versioned SDK and account boundary. Do not rely on undocumented desktop IPC or sum cumulative results. |
| [Qoder CN](../src/Cerith.TelemetryService/Providers/AI/QoderCN) | Signed regional CLI protocol and [fixture coverage](../tests/Cerith.Telemetry.Tests/Providers/AI/QoderCN) for included and add-on credits. | Adapter: plan expiry is not a bucket reset. Organization package fields have unverified units and owner; the international SDK is not proof for CN. |
| [ZCode / Z.ai / BigModel](https://zcode.z.ai/en/docs/usage-stats) | Plan-dependent 5h, weekly, tool-call and ZCode MCP lines. | Adapter: matches known first three bucket families. Don't alias MCP, numeric timestamps of unknown units, reset cards or an unsupported region. |

## Other tracker rows

| Product and primary evidence | Observation and scope | Cerith boundary or next check |
| --- | --- | --- |
| [DeepSeek API](https://api-docs.deepseek.com/api/get-user-balance/) | `/user/balance` returns total, grants and top-ups by currency plus API-funds sufficiency. | Preview: separate CNY and USD. A key owner and an account comparison are needed; not a model quota or chat allowance. |
| [Muse Code](https://dev.meta.ai/docs/muse-code/subscriptions) | `muse usage` reports 5h and weekly allowances and resets without an inference. Includes work across modalities. | Candidate: validate CLI output version and active subscription. A monthly billing period is not a third usage window. |
| [WorkBuddy / CodeBuddy](https://cloud.tencent.com/document/product/1831/134365) | Tencent's personal account page exposes credit use and history. | Docs: verify product edition, region and reproducible owner-bound snapshot. Do not pool with the global edition. |
| [WorkBuddy AI](https://www.workbuddy.ai/docs/workbuddy/check-in-credits) | Global Plan & Credits distinguishes platform reward credits. | Docs: reward balance is not the entire subscription. Verify expiration and credit class without claiming rewards. |
| [Custom credits](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/usage-limits.js#L1090-L1095) | Tracker configuration slot, no single provider schema. | No generic URL runner. Require a reviewed host, authentication policy, response shape and units per service. |

## Further subscription, cloud and API routes

These checks identify the **kind** of reading that can be supported, not a
reason to enable extra collection. Headers are evidence only from existing
authorized traffic, never a reason to run a prompt or intercept another app.
Model series must retain the product, account boundary, unit, window and
source. In particular a rate-limit reset is not necessarily a renewal.

| Product and primary evidence | Observation and scope | Cerith boundary or next check |
| --- | --- | --- |
| [Alibaba Cloud Coding Plan](https://www.alibabacloud.com/help/en/model-studio/coding-plan-faq) | Check the plan page for call-based limits, including 5h, weekly and monthly on Lite. | Docs: [Qwen Code daily statistics](https://qwenlm.github.io/qwen-code-docs/en/users/features/commands/) are token activity, not plan calls. Qualify plan and region first. |
| [Alibaba Model Studio](https://www.alibabacloud.com/help/en/model-studio/rate-limit) | Request/token limits vary by deployed model and rate-limiting mode, including dynamic limits. | Docs: account, region and model required. Do not equate API traffic with Coding Plan or combine regional products. |
| [Amazon Bedrock](https://docs.aws.amazon.com/bedrock/latest/userguide/quotas-token-burndown.html) | CloudWatch token usage and model throughput ceilings differ from the actual throttling meter because of reservation and burndown. | Docs: require authorized region, model and account. A raw token sum cannot establish current headroom. |
| [Anthropic API](https://platform.claude.com/docs/en/manage-claude/usage-cost-api) | Organization usage and costs, including workspace breakdowns. | Docs: administrative access is distinct from a Claude Code subscription. Historical charges are not remaining subscription windows. |
| [Azure OpenAI / Foundry](https://learn.microsoft.com/en-us/azure/ai-services/openai/how-to/quota) | Check deployment quota and API rate counters against the applicable subscription, region and model allocation. | Docs: verify allocation type, endpoint and units. Do not treat capacity assigned to a deployment as unused credits. |
| [Cerebras](https://inference-docs.cerebras.ai/support/rate-limits) | Console Limits: model and project caps under an organization. Initial estimates may change after the response. | Docs: no reconstruction from invoices or initial reservation. A smaller project cap can bind first. |
| [Cloudflare Workers AI](https://developers.cloudflare.com/workers-ai/platform/pricing/) | Included daily Neurons and billable overage. | Docs: require account-level usage and plan. Neurons are neither remaining tokens nor a hard end to a paid plan. |
| [Cohere](https://docs.cohere.com/docs/rate-limits) | Model- and key-class rates for trial and production. | Docs: published ceilings are not a live meter. Recheck evaluation exceptions per model. |
| [Fireworks](https://docs.fireworks.ai/serverless/rate-limits) | Account/model rate limits can be adaptive. Fast and regular variants need not share a limit. | Docs: retain model variant and observation time. No inference from account spend or another model's throughput. |
| [GitHub Models](https://docs.github.com/en/github-models) | Retired 2026-07-30, including catalog, playground, inference API and BYOK. | Retired: don't probe or label a Copilot or Azure allowance as GitHub Models. |
| [GitLab Duo](https://docs.gitlab.com/subscriptions/gitlab_credits/) | Included credits, monthly commitment pool, evaluation pool and on-demand billing are different sources. | Docs: distinguish user allocation from group pool and charges. No account or admin panel accessed. |
| [Groq](https://console.groq.com/docs/rate-limits) | Response headers separate requests left per day and tokens left per minute. | Docs: keep each reset with its own dimension. Neither counter describes Grok or any consumer plan. |
| [Hugging Face](https://huggingface.co/docs/inference-providers/main/pricing) | Monthly compute credits can fund several services. Inference settings list usage by model and provider. | Docs: require billed account and routed versus provider-key context. A single model's spend is not remaining shared credit. |
| [LiteLLM proxy](https://docs.litellm.ai/docs/proxy/users) | Key budget, current-period spend and budget reset at a specific proxy. | Docs: require separate reviewed host and specific key scope. No generic proxy calls or personal provider balance inferred. |
| [MiniMax M Plan](https://www.minimax.io/m-plan?tab=individual__monthly) | Plan panel, `mmx quota` or `/v1/token_plan/remains`. Subscription usage, expiring credit packs and pay-as-you-go balance are distinct. | Docs: pin CLI or API response, units and plan before displaying any specific window. Don't apply older Token Plan limits to every M Plan. |
| [Mistral](https://docs.mistral.ai/resources/error-glossary) | Organization/model request and token limits can carry different time units in response headers. | Docs: keep rate and retry hints separate from the API credit balance and Le Chat subscription. |
| [Ollama Cloud](https://docs.ollama.com/api/balance) | `GET /api/balance`: monthly included usage credits or legacy session and weekly percentages; purchased credits are separate. | Docs only. Qualify plan generation and owner; see [balance and activity routes](#ollama-cloud-balance). Local inference never establishes hosted quota. |
| [OpenAI API](https://platform.openai.com/docs/api-reference/usage) | Administrative organization usage is historical consumption across API resources. | Docs: require an authorized organizational scope. Not the ChatGPT, Business or Codex plan meter. |
| [OpenRouter account](https://openrouter.ai/docs/api/api-reference/credits/get-remaining-credits) | `/api/v1/credits` reports purchases and usage. | Preview: account-level aggregates require management permission for live reads. They are not per-key remaining. |
| [OpenRouter key](https://openrouter.ai/docs/api_reference/limits) | `/api/v1/key` reports key cap, remaining, cadence, current effective budget and daily free-model requests. | [Native opt-in](OPENROUTER_DAILY.md), added 2026-12-14: only the free-model UTC-day counter, fixtures not a live account. Budgets remain preview only; never infer a reset instant or remaining capacity from them. |
| [Perplexity API](https://docs.perplexity.ai/docs/admin/rate-limits-usage-tiers) | Agent API uses a shared organization request meter. Successful rate-limited responses can provide remaining and reset headers; 429 can carry only a retry hint. | Docs: qualify the specific product and header contract. No token budget or consumer Pro quota implied. |
| [Poe](https://help.poe.com/hc/en-us/articles/19945140063636-Poe-Purchases-FAQs) | Depending on plan, daily and/or monthly compute points plus add-ons. | Docs: settings and points history are comparison surfaces. No qualified structured balance reader here. |
| [Replicate](https://replicate.com/docs/topics/billing/) | Prepaid funding and usage charges depend on billing type. | Docs: qualify account and billing mode; successful prediction count is not remaining credit. |
| [SambaNova](https://docs.sambanova.ai/docs/en/models/rate-limits) | Separate request and daily-request rate headers include time until reset. | Docs: do not interpret a relative time as Unix seconds or turn a request budget into remaining tokens. |
| [Together AI](https://docs.together.ai/docs/usage-analytics) | Project dashboard separates serverless and dedicated token activity from daily spend. | Docs: [capacity errors](https://docs.together.ai/docs/serverless/rate-limits) do not imply zero account credit. Need project scope and reporting lag. |
| [Vercel AI Gateway](https://ai-sdk.dev/providers/ai-sdk-providers/ai-gateway) | SDK `getCredits()` reports authenticated team credits. Token Pass has a separate dashboard balance. | Docs: no authenticated SDK call. Project usage or an individual BYOK account is not this team's available credit. |
| [xAI API](https://docs.grok.com/console/billing) | Prepaid team credits versus invoiced API costs. | Docs: qualify team and payment method. Never substitute this balance for Grok Build allowance. |

### Ollama Cloud balance

Checked 20 December 2026 against [Balance](https://docs.ollama.com/api/balance). An authenticated `GET https://ollama.com/api/balance` reads the included `balance_usd`, `allowance_usd` and inclusive-start/exclusive-end UTC `period` on the monthly plans (even if billed annually). Legacy plans instead supply `included.session` and `included.weekly`, with `remaining_percent` and `resets_at` per window. Do not assign a duration to a legacy session from the field name. Keep unexpired purchased `balance_usd` separate from either included shape; it does not share the included reset.

[Teams share balances](https://docs.ollama.com/api/balance#teams), and the [same login](https://ollama.com/pricing) may access both personal and team accounts. The documented balance payload has no owner identifier: a verified binding to the corresponding account/pool is required for history or deduplication, and a key fingerprint alone is not that proof. [Cloud usage](https://docs.ollama.com/api/cloud-usage) is a delayed report of observed requests and, where available, costs and tokens. It defaults to personal scope; team activity requires admin access. Reporting ranges and partial bins do not describe renewal, and model activity does not imply per-model balance.

**Acquisition status: documented, not implemented or live-tested.** Require a separate opt-in and dedicated [Ollama API key](https://docs.ollama.com/api/authentication); neither a read-only key permission nor the credit cost of balance polling was verified. Restrict reads to the fixed balance endpoint, coalesce polls across views and honor `Retry-After` (10 reads/minute per user, shared among devices and keys). Never make model calls to measure balance or import a Desktop credential. [Local `GET /api/ps`](https://docs.ollama.com/api/ps) needs no credentials on Ollama's default loopback and describes loaded models and their reported VRAM sizes only. It is not proof of active inference, total device usage or remaining hosted allowance.

## Other model and tool modalities

| Product and primary evidence | Observation and scope | Cerith boundary or next check |
| --- | --- | --- |
| [AssemblyAI](https://support.assemblyai.com/articles/9123071310-how-often-does-the-usage-and-spend-information-in-my-dashboard-update-) | Dashboard usage and spending can lag. | Docs: not real-time admission or a balance. Verify refresh age and account before showing spend. |
| [Brave Search](https://api-dashboard.search.brave.com/documentation/guides/rate-limiting) | Header lists pair second and monthly quotas with remaining/reset values. A zero monthly limit can mean no cap. | Docs: validate aligned fields and shared organization scope. A zero placeholder is not proof of exhaustion. |
| [Deepgram](https://developers.deepgram.com/reference/manage/billing/list) | `GET /v1/projects/{project}/balances`: amounts and units by project balance. | Docs: require project-level access. Preserve distinct balances and units without recording raw account identifiers. |
| [ElevenLabs](https://elevenlabs.io/docs/api-reference/user/get) | `GET /v1/user`: key's workspace and the subscription's character count, limit and optional Unix reset in one response. | Docs only. Scope, permissions and privacy must pass the [acquisition gates](#elevenlabs-subscription-characters). |
| [Jina AI](https://jina.ai/reader/) | API Key & Billing exposes per-key usage history and remaining tokens. | Docs: dashboard only in this review. A rate tier is not that balance. No browser key entry or harvesting. |
| [Runway](https://docs.dev.runwayml.com/api/) | API version `2024-11-06`, `GET /v1/organization` provides credits and tier. Model/day usage is a separate, delayed report. | Docs: require the API organization and version. Do not substitute app credits or a model-specific balance. |
| [Tavily](https://docs.tavily.com/documentation/api-reference/endpoint/usage) | `GET /usage`: key usage and limit, account plan and pay-as-you-go counters, separate tool details. | Docs only. The key meter is a viable read, not an account balance; see [scope and rollout gates](#tavily-usage). |
| [Voyage AI](https://docs.voyageai.com/docs/rate-limits) | Organization and project throughput controls for embedding and reranking. | Docs: distinguish the binding level. Published caps alone cannot produce a current remaining metric. |

### ElevenLabs subscription characters

Checked 20 December 2026 against [Get user](https://elevenlabs.io/docs/api-reference/user/get). `GET /v1/user` supplies `workspace_id` and `subscription.character_count`, `character_limit`, and optional `character_refresh_period` and `next_character_count_reset_unix` together. The standalone [Get user subscription](https://elevenlabs.io/docs/api-reference/user/subscription/get) omits the workspace ID. A separate owner lookup would not prove ownership of the same snapshot. The key's workspace is not, by itself, proof that the counter is personal or unique to that workspace under consolidated billing.

Display the reported count and limit as subscription characters. Keep credit extensions, overage charges, model tokens and individual member caps separate. Use only a valid reported reset, in Unix seconds; absent reset stays unknown, and the billing period is not a fallback for the character refresh period. Do not combine snapshots across workspace, region or unverified billing scope.

**Acquisition status: documented, not implemented or live-tested.** Require separate opt-in, a dedicated restricted credential and the matching [first-party host](https://elevenlabs.io/docs/api-reference/user/get). [Endpoint restrictions](https://elevenlabs.io/docs/api-reference/authentication) exist; the minimum permission for this GET and any zero-credit claim are not verified here. Do not fall back to a general-purpose key. Keep `include_picture` off and project only the listed fields into the monitor, with an opaque owner binding if proved; never log or persist the raw payload, email, key preview or raw IDs.

### Tavily usage

Checked 20 December 2026 against the [API reference](https://docs.tavily.com/documentation/api-reference/endpoint/usage). One authenticated GET can report the calling key's `key.usage` (credits used) and its optional cap. A new monitor-only key reports **its own** usage, not the combined use of other keys. The organization plan counters are separate. Do not add PAYGO or per-tool counters to either total, or describe the difference between a key's cap and use as spendable account credit.

The response documents neither a workspace identifier nor a reset timestamp. [Moving the same key](https://docs.tavily.com/documentation/platform/managing-organizations) to another workspace clears its counter; an annual plan can also have monthly key budgets. A key fingerprint therefore cannot justify a continuous history across polls. An initial adapter can show a timestamped current reading without history or reset prediction. Missing caps and usage above a lowered cap must not become an unlimited balance or an error on the reported usage.

**Acquisition status: documented, not implemented or live-tested.** Use a separate opt-in and dedicated credential; do not inherit an agent's key. Only the fixed usage endpoint is needed, without a project override, searches or logs. [Rate limits](https://docs.tavily.com/documentation/rate-limits) allow 10 usage reads per 10 minutes; share a poll across views, leave headroom and honor Retry-After. This is a request throttle, not the user's credit window. The [pricing docs](https://docs.tavily.com/documentation/api-credits) do not explicitly establish a zero-credit price for this GET. No real call was made to test it. [CLI status](https://docs.tavily.com/documentation/tavily-cli) reports authentication, not this meter.

## Promotion to runtime

Require a consented, bounded, read-only route with a matching owner before and
after polling. Keep command version or schema, exact field, unit, account
scope and observation time. Compare against the same product and account;
exercise missing fields, duplicate keys, overage, logout, reset, stale data
and recovery with synthetic fixtures first. A table row is not consent.

Related dossiers are maintained independently: `API_BALANCE_PROJECTIONS.md`
(DeepSeek and OpenRouter fixtures), `IDE_QUOTA_EVIDENCE.md` (additional coding
tools), `GOOGLE_QUOTA_ROUTES.md`, `CLAUDE_QUOTA_EVIDENCE.md` and
`MUSE_KIMI_QUOTA_EVIDENCE.md`. A separate preview is not a shipping adapter.
