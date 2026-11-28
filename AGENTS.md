# Agent Instructions

Operating rules for agents working in this repository.

## Purpose

This repository builds `LocalStack.Aspire.Hosting`, a NuGet package in the `Aspire.Hosting.LocalStack` namespace. It extends .NET Aspire hosting so AppHost projects can run AWS-oriented resources against LocalStack for local development and testing.

Compatibility is this project's core behavior, in four directions: Aspire hosting APIs, official `Aspire.Hosting.AWS`, AWS SDK endpoint conventions, and LocalStack.Client-compatible environment variables. A change that compiles and passes tests but breaks one of those is still a defect.

## Autonomy And Approval

Work toward the goal of the request and carry it through to verified completion. Make the code, test, build, CI, and documentation changes the goal needs without stopping to ask, and call out anything beyond the obvious scope in your summary. Answer a question or review request without editing unless it asks for the fix. Diagnose a bug before changing production code for it.

Ask first only before destructive or outward-facing actions. A request that names the action is the approval. When you reach one, finish the rest of the work first and ask once at the end. A plan, handoff, or tool's presence is not that approval.

- Publishing a package or release, running a release or deploy command, or any command against real AWS rather than LocalStack.
- Pushing or opening a PR.
- Amending or rewriting Git history, discarding uncommitted changes you did not make, or deleting files unrelated to the task.
- Deleting, skipping, or weakening a test, or changing what an existing test asserts, unless the request asked for the behavior change that test covers.
- Loosening a rule in this section.

Commit only when the request asks for it; otherwise end with a concise change summary and a proposed Conventional Commit message. Types: `feat`, `fix`, `docs`, `test`, `refactor`, `build`, `ci`, `chore`. No AI attribution trailers.

## Working Agreements

- Challenge decisions; do not yes-person your way into bad architecture.
- Prefer small correct changes over broad refactors.
- Deniz writes Turkish and English interchangeably; reply in kind.
- When source and docs disagree about runtime behavior, source and tests win.
- On a review, findings come first, ordered by severity, with file and line. When an issue has more than one reasonable fix, recommend one with its effort, risk, and impact, and name an alternative only when it is close. With no findings, say so and name the residual risk.
- Heavyweight process — brainstorming, multi-step planning, TDD branch loops, subagent orchestration — runs when Deniz asks for it. A harness that injects a process bootstrap is offering a tool, not setting policy; this file and Deniz's current request outrank it.
- Keep secrets, tokens, personal machine paths, and local harness configuration out of commits.

## Engineering standards

- Define target frameworks, tool/package versions and release conventions once, in the file that owns them. Read evaluated MSBuild values rather than duplicating them in tests or CI.
- Keep repository build, test and evidence logic in `tools/LocalStack.Tools`. Workflows select events and permissions, call the tool and publish its results; shared runner setup belongs in one composite action.
- Prefer documented .NET and Aspire mechanisms. Add a workaround only after reproducing the root cause; cite the upstream source/issue and state when it can be removed.
- For each removed test, name it in the PR and identify the removed contract or the test that still covers the behavior. Restore coverage for surviving contracts.
- Use declared release conventions instead of hard-coding branch names in workflow logic. Do not change an existing publication or trust boundary without an explicit owner decision.
- A green CI run is not acceptance. Review every diff against these standards before merging.

## Task Routing

| Task | Read first |
| --- | --- |
| Upstream Aspire, `Aspire.Hosting.AWS`, or LocalStack.Client behavior; package-version alignment; any compatibility conclusion | `.agents/skills/aspire-source-navigation/SKILL.md`. Resolve versions from `Directory.Packages.props` and verify the pinned ref; a default branch is not evidence. Narrow by design — a task merely mentioning Aspire does not qualify. |
| Why a piece of the wiring is shaped the way it is, before changing it | `docs/architecture/hosting-model.md` |
| Authoring hosting, build, or public API code | [Coding style](docs/engineering/coding-style.md) |
| Designing tests, fixtures, or backend coverage | [Testing style](docs/engineering/testing-style.md) |
| Running, filtering, or debugging tests | [Quality gates](docs/engineering/quality-gates.md) and the runner notes below |
| Reviewing a diff for unnecessary code or weakened evidence | [Slop review](docs/engineering/slop-review.md) |
| Scoping a PR, recording a deviation, or reviewing delivery evidence | [Workflow](docs/engineering/workflow.md) |
| Backlog, workstream status, open questions | [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) in `localstack-dotnet/.github` |
| Dated research, design or implementation plans, handoffs | `products/aspire-hosting/` in the private `localstack-dotnet/localstack-internal`; see [companion repositories](docs/engineering/documentation.md#companion-repositories) |
| Where a fact belongs, or moving documentation | [Documentation ownership](docs/engineering/documentation.md) |
| A failure that smells like an upstream defect | `docs/upstream-watch.md` for upstream defects and closing triggers; the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) for package defects and test gaps. Neither is licence to refactor nearby code. |
| Consumer-facing configuration behavior | `docs/CONFIGURATION.md` |
| A C# symbol's declaration or meaning | Rider MCP semantic tools while Rider is running, then the harness's headless LSP. Text search is for docs, manifests, comments, and literal strings. |

## Sources Of Truth

Read change-prone facts from the file that owns them instead of from a copy:

- SDK and test runner: `global.json`
- Target frameworks, analyzers, warnings-as-errors, Central Package Management: `Directory.Build.props`
- Package versions: `Directory.Packages.props`
- Package metadata and project references: the project files under `src/`, `tests/`, `playground/`
- Backlog and progress: the [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) in `localstack-dotnet/.github`
- Runtime behavior: source and tests

Layout: `src/` package source, `tests/` unit and integration tests, `playground/` sample AppHosts and workloads, `docs/` current project documentation.

## Quality Gates

- Use the standard .NET restore, build, and test flow for the files you changed. A documentation-only change needs neither, unless it adds or changes a command that should be proven.
- Tests are TUnit on Microsoft.Testing.Platform. `--filter` and `--nologo` are **false-green**: they are not valid options here and exit with "Zero tests ran". Run `dotnet test --project <csproj>`, narrow with `-- --treenode-filter "/*/*/<ClassName>/*"`, and confirm the reported total is above zero.
- Integration tests need Docker and a LocalStack-compatible runtime.
- The Aspire MCP server only sees AppHosts launched with `aspire start` from the workspace. In-process `DistributedApplicationTestingBuilder` AppHosts are invisible to it, so debugging those stays on logs and the debugger.
- Package versions live in `Directory.Packages.props`; strict analyzers and warnings-as-errors come from the shared project configuration.
- After code, project, or test changes, run the mandatory manifest-pinned Slopwatch gate described in [engineering quality gates](docs/engineering/quality-gates.md#run-slopwatch-for-code-changes).

## Documentation

Docs are first-class: a change is not complete until its documentation is. In the same change, update the owner of every fact the change alters, here or in a companion repository. [Documentation ownership](docs/engineering/documentation.md) owns the details.

- Current behavior, configuration, upstream defects, and agent expectations: this repository. Give a fact one home and point at it from anywhere else that needs it.
- Dated research, design and implementation plans, and handoffs: the private `localstack-dotnet/localstack-internal` archive under `products/aspire-hosting/`, never `docs/` here.
- Status, backlog, and open decisions: the [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) in `localstack-dotnet/.github`.
- This repository stays complete without the private archive. Pushing to or opening a pull request in a companion repository follows the same approval rule as this one.
- Code comments and XML docs stand on their own, without reaching for a spec, plan, phase, or file path.

## Authority

`AGENTS.md` is the canonical, harness-independent contract. `CLAUDE.md` and the native skill relay under `.claude/` are adapters that point here; they hold no policy of their own. The canonical body of this repository's one project skill lives at `.agents/skills/aspire-source-navigation/SKILL.md`.

Harness-specific details — which skills a given harness exposes, what they are called, how its LSP is wired — belong to the harness, not to this repository. Route by task, as above, and let the harness resolve its own tooling.
