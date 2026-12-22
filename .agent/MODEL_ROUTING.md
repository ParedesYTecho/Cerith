# Choosing a lead, reviewer and tools

Any capable coding agent can lead a task, including strategy. Select by risk and by what can be verified. No task waits for a particular model or vendor. AGENTS.md owns merge policy.

| Work | Capability | Output |
| --- | --- | --- |
| Inventory, focused search, extraction | Low-cost reader or CLI | Exact path, condition, source and uncertainty |
| Implementation and CI | Coding lead with repository access | Smallest tested change and a reviewed diff |
| High-risk change, as listed in AGENTS.md | Lead plus independent read-only reviewer | Reproducible failure or explicit pass on the final risky change |
| Roadmap or architecture | Lead able to compare trade-offs against product evidence | One decision, alternatives, constraints and conditions for revisiting it |

## Budget and handoff

- Reuse context for related fixes. Start with state, open work, branch and CI. Read only the relevant contracts, code and tests. Use changed lines and failing test names before full logs.
- Delegate a question when a second context adds independence or saves more reading than the brief costs. Name the files, evidence expected and stopping point. Keep one writer for shared registration, migrations and docs. Reviewers never edit. Recheck the conclusion locally.
- If a model or quota runs out, keep the same acceptance criteria. Resume on a capable available agent. If the independent review of a high-risk change is unavailable, continue an unrelated task while waiting for review. Avoid retry loops on a known quota deadline.
- One active handoff belongs in the open task. Include branch, last pushed commit or local-only status, checks still outstanding and next action. Recheck remote head and CI before acting. Delete the note once integrated. Keep transient logs, images with private data and agent configuration outside tracked files.

## Optional tooling

Git, gh and a Windows .NET SDK environment are the shared path. CLAUDE.md includes AGENTS.md. Keep prompts, hooks and MCP setup portable by leaving them optional. Never export credential files to a tool for context.

- Prefer filtered dotnet test runs while reproducing, then run the full Release suite. The [.NET test review reference](https://github.com/dotnet/skills/blob/11b7f5ffa8d773555ec100c3a615a33aed62af3c/plugins/dotnet-test/skills/test-review/references/assertion-quality.md) helps assess assertions. A useful regression fails for the observed reason on the old code.
- For WinUI, run the actual published app. Windows UI Automation works with the native tree. Consider [FlaUI UIA3](https://github.com/FlaUI/FlaUI/blob/fd7cc64ab01908a0ae4cc7d05e704caa34f98d16/src/FlaUI.UIA3/UIA3Automation.cs#L124) only for repeated component journeys. [WinUI guidance](https://github.com/openai/skills/blob/49f948faa9258a0c61caceaf225e179651397431/skills/.curated/winui-app/SKILL.md) is optional. No web testing harness for native surfaces.
- Process CPU and memory are available in PowerShell. Use [dotnet-counters](https://github.com/dotnet/diagnostics/blob/244a3795d0cd23a69b161a09644218a4dd521b05/src/Tools/dotnet-counters/Program.cs) for attributed managed-runtime questions. Capture locally, publish only aggregates.
- [Gitleaks](https://github.com/gitleaks/gitleaks/blob/5f6ec56cfa6f8c67648d863582c7ae2f206d5c1c/cmd/git.go#L17) supports staged scanning with `gitleaks git --staged --redact --no-banner`. A local hook via [pre-commit](https://github.com/pre-commit/pre-commit/blob/60fc0f46df50e81255d3db66477bcea4222f5155/pre_commit/commands/run.py) is skippable. A passing scan does not verify screenshots, licensing or privacy. No global hook changes.
- Use gh for GitHub. If a reader lacks CLI access and the owner provides [GitHub MCP](https://github.com/github/github-mcp-server/blob/4a307cb0dcac677c66d1df04b346a3745bcceefb/pkg/github/tools.go#L19), limit it to the relevant read tools. Loading overlapping integrations into every session consumes context without improving repository evidence.
