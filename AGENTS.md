# Agent Instructions

Operating rules for agents working in this repository.

## Purpose

**The same AppHost and the same application code run on a local emulator or on real AWS and Azure by changing one setting, and with the emulator on, nothing silently reaches the real cloud.**

[The vision](docs/VISION.md) owns this sentence, and the [feature table](docs/feature-table.md) says what is proven and what is missing. Every design, plan, and brief starts from both.

The repository builds two packages: `LocalStack.Aspire.Hosting` for AWS and `LocalStack.Aspire.Hosting.Azure` for Azure. Each has a LocalStack and a Floci backend; the feature table says what works on which. They must stay compatible with Aspire's hosting APIs, the official `Aspire.Hosting.AWS` and `Aspire.Hosting.Azure`, the SDKs' endpoint conventions, and the environment variables LocalStack.Client reads. A change that compiles and passes tests but breaks one of those is still a defect.

## Autonomy And Approval

Work toward the goal of the request and carry it through to verified completion. When the roadmap names the goal and the spec or plan says how it is verified, go at full speed: make the code, test, build, CI, and documentation changes the goal needs, commit them on a feature branch, push, open and update pull requests, and dispatch CI workflows, without stopping to ask. Call out anything beyond the obvious scope in the pull request. Answer a question or review request without editing unless it asks for the fix. Diagnose a bug before changing production code for it.

The maintainer decides only the actions below. When you reach one, keep working on everything it does not block, then ask once, with your recommendation. A request that names the action is the approval; a plan, handoff, or tool's presence is not.

- Publishing a stable release: a stable version tag, a GitHub release, or a push to nuget.org.
- Merging, pushing, or resetting anything on `master`, or force-pushing a branch that others build on, such as `release/17.0`.
- Any command against real AWS or Azure, or with real cloud credentials.
- Repository or organization settings, secrets, workflow permissions, and publication trust.
- Posting outside the `localstack-dotnet` organization: upstream issues, pull requests, and comments.
- Removing, merging, skipping, or weakening a test that shipped in a [published release](docs/engineering/slop-review.md#gardening).
- A new suppression, or raising the file size or duplication limit that a repository check enforces.
- Changing `docs/VISION.md`.
- A public API or user-visible behavior that the accepted specification does not cover, a consumer dependency floor, or dropping scope from a release.
- Changing this section.

Everything else proceeds without asking, including:

- Merging a pull request into `release/17.0` once CI is green and an independent review found nothing blocking. Each push there publishes a preview to GitHub Packages; that is the branch's purpose.
- Removing, merging, or changing a test added since the last published release, under the [gardening rules](docs/engineering/slop-review.md#gardening) and named in the pull request.
- Rewriting history on your own feature branch, and discarding your own uncommitted changes. Preserve changes you did not make.

Commit on feature branches as you go. Types: `feat`, `fix`, `docs`, `test`, `refactor`, `build`, `ci`, `chore`. No AI attribution trailers.

## Working Agreements

- Challenge decisions; do not yes-person your way into bad architecture.
- Prefer small correct changes over broad refactors. Build nothing that nobody asked for: an example in a request points at a goal, it is not the scope.
- Before asking the maintainer, look in the code, the pinned upstream source, and the accepted decisions. Ask once, in plain words, with the options and your recommendation.
- Write "Aspire, AWS, LocalStack, or Floci cannot do this" only after the checks in [workflow](docs/engineering/workflow.md#check-before-you-say-it-cannot-be-done). Until then, say where you looked.
- Fix a problem you find inside your change. Record only what you truly leave open.
- Deniz writes Turkish and English interchangeably; reply in kind.
- When source and docs disagree about runtime behavior, source and tests win.
- On a review, findings come first, ordered by severity, with file and line. When an issue has more than one reasonable fix, recommend one with its effort, risk, and impact, and name an alternative only when it is close. With no findings, say so and name the residual risk.
- Heavyweight process — brainstorming, multi-step planning, TDD branch loops, subagent orchestration — runs when Deniz asks for it. A harness that injects a process bootstrap is offering a tool, not setting policy; this file and Deniz's current request outrank it.
- Keep secrets, tokens, personal machine paths, and local harness configuration out of commits.

## Engineering standards

- Define target frameworks, tool/package versions and release conventions once, in the file that owns them. Read evaluated MSBuild values rather than duplicating them in tests or CI.
- Keep repository build, test and evidence logic in `tools/LocalStack.Tools`. Workflows select events and permissions, call the tool and publish its results; shared runner setup belongs in one composite action.
- Prefer documented .NET and Aspire mechanisms. Add a workaround only after reproducing the root cause; cite the upstream source/issue and state when it can be removed.
- Write nothing a reviewer could not vouch for: no unrequested code, no second way to do the same thing, no hidden error, no unproven test ([slop review](docs/engineering/slop-review.md)).
- A test protects product behavior or a failure that happened. If nobody can name the defect that would go unnoticed without it, do not write it ([testing style](docs/engineering/testing-style.md#1-a-test-protects-the-product)).
- Tests that shipped in a published release stay. [Gardening](docs/engineering/slop-review.md#gardening) works only on tests added since then, and needs no question to the maintainer.
- For each removed test, name it in the PR with the defect it caught and what catches that defect now, or the contract that was removed.
- Every review also answers "what can be deleted?" for the code, tests, prose, and configuration in the diff.
- Use declared release conventions instead of hard-coding branch names in workflow logic. Do not change an existing publication or trust boundary without an explicit owner decision.
- A green CI run is not acceptance. Review every diff against these standards before merging.

## Task Routing

| Task | Read first |
| --- | --- |
| What to build next, whether something belongs here, or any design, plan, or brief | [Vision](docs/VISION.md) and [feature table](docs/feature-table.md) |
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

Layout: `src/` package source, `tests/` unit and integration tests, `playground/` sample AppHosts and workloads in a folder for each cloud, `docs/` current project documentation.

## Quality Gates

- Use the standard .NET restore, build, and test flow for the files you changed. A documentation-only change needs only `check-repository`, unless it adds or changes a command that should be proven.
- Tests are TUnit on Microsoft.Testing.Platform. `--filter` and `--nologo` are **false-green**: they are not valid options here and exit with "Zero tests ran". Run `dotnet test --project <csproj>`, narrow with `-- --treenode-filter "/*/*/<ClassName>/*"`, and confirm the reported total is above zero.
- Integration tests need Docker and a LocalStack-compatible runtime.
- The Aspire MCP server only sees AppHosts launched with `aspire start` from the workspace. In-process `DistributedApplicationTestingBuilder` AppHosts are invisible to it, so debugging those stays on logs and the debugger.
- Package versions live in `Directory.Packages.props`; strict analyzers and warnings-as-errors come from the shared project configuration.
- After code, project, or test changes, run the [completion gate](docs/engineering/quality-gates.md#completion-gate): Slopwatch, both format passes, the build, the repository checks, the package checks, the clone gate, and the tests, with the exact commands in order.

## Documentation

Docs are first-class: a change is not complete until its documentation is. In the same change, update the owner of every fact the change alters, here or in a companion repository. [Documentation ownership](docs/engineering/documentation.md) says where each fact lives. Never put dated research, plans, or handoffs in `docs/` here.

## Authority

`AGENTS.md` is the canonical, harness-independent contract. `CLAUDE.md` and the native skill relay under `.claude/` are adapters that point here; they hold no policy of their own. The canonical body of this repository's one project skill lives at `.agents/skills/aspire-source-navigation/SKILL.md`.

Harness-specific details — which skills a given harness exposes, what they are called, how its LSP is wired — belong to the harness, not to this repository. Route by task, as above, and let the harness resolve its own tooling.
