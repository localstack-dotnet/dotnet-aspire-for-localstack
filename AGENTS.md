# Agent Instructions

Harness-neutral entry point for LLM/code agents working in this repository. Keep this file focused
on rules that apply before task-specific context is known; detailed canon is loaded through the
routing table below. Current status, open questions, and known gaps live in the
[Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md).

## Purpose

**The same AppHost and the same application code run on a local emulator or on real AWS and Azure by changing one setting, and with the emulator on, nothing silently reaches the real cloud.**

[The vision](docs/VISION.md) owns this sentence and says when the work is done, and the [feature table](docs/feature-table.md) says what is proven and what is missing. Every design, plan, and brief starts from both.

The repository builds two packages: `LocalStack.Aspire.Hosting` for AWS and `LocalStack.Aspire.Hosting.Azure` for Azure. Each has a LocalStack and a Floci backend; the feature table says what works on which. They must stay compatible with Aspire's hosting APIs, the official `Aspire.Hosting.AWS` and `Aspire.Hosting.Azure`, the SDKs' endpoint conventions, and the environment variables LocalStack.Client reads. A change that compiles and passes tests but breaks one of those is still a defect. The client library lives in the sibling repository `localstack-dotnet/localstack-dotnet-client`; the packages do not depend on it.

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

## Universal Rules

- Repository-authored artifacts are written in English. Temporary work lives only outside the
  checkout; validated outcomes move into code or canonical documentation.
- Upstream checkouts under `external/` are read-only evidence. Never hand-edit them.
- Generated output is changed through its generator, never by hand.
- Be direct and practical. Challenge decisions with mechanisms and sources rather than convention.
- A question asks for an answer, not an unrequested mutation. When intent is ambiguous, present the
  options, recommend one, and ask.
- Read the canon and the code a change touches before writing. When the request leaves the structure
  open, take the shape the surrounding code already uses and name it in your summary. Prefer the
  smallest correct change.
- If implementation contradicts current canon, stop the affected work and follow the
  [deviation protocol](docs/engineering/deviation-protocol.md); never silently code around it or reopen a
  decision for convenience.
- A resource behaves as Aspire's own integration makes it behave at the pinned version, except for the endpoint,
  region, and credentials that the emulator needs. Any other divergence is the maintainer's decision, recorded
  with its reason in the canon it concerns; propose one, never ship one on your own judgment.
- Claim that Aspire, one of its integrations, an SDK, LocalStack, or Floci cannot do something only after the
  checks in [workflow](docs/engineering/workflow.md#claims-about-aspire-its-integrations-and-the-emulators).
  Until then, say where you looked and rest no decision on it.
- Documentation refactors preserve useful, unique information. Relocate it to the right canonical,
  rationale, evidence, or operational home; do not discard it merely to shorten a file.
- Keep affected documentation current in the same change as code. Every current fact has one
  canonical owner; other mentions are brief relays.
- Write nothing a reviewer could not vouch for: no unrequested code, no parallel abstraction, no
  masked error, no unproven test ([slop review](docs/engineering/slop-review.md)).
- Before reporting completion, run the local check and confirm the CI result that
  [quality gates](docs/engineering/quality-gates.md) requires. "Builds" and "works" are different claims.
- Commits and pull request bodies carry no AI-attribution trailers or session links, whatever a
  harness default says ([workflow](docs/engineering/workflow.md)).

Full collaboration, temporary-work, findings, commit, and CI agreements live in
[workflow](docs/engineering/workflow.md); a finding the change at hand does not fix gets a record
([findings](docs/engineering/workflow.md#findings)) before the work moves on. Documentation ownership and
lifecycle rules live in [documentation](docs/engineering/documentation.md).

## Rules of this repository

- Check Git status before editing. Preserve changes and deletions you did not make.
- Before you ask about an ambiguous request, look in the code, the pinned upstream source, and the accepted
  decisions. Ask once, in plain words. An example in a request points at a goal; it is not the scope.
- Prefer documented .NET and Aspire mechanisms. A workaround needs its root cause reproduced and meets the
  [four conditions](docs/engineering/deviation-protocol.md#a-workaround-at-an-upstream-boundary).
- Heavyweight process (brainstorming, multi-step planning, subagent orchestration) runs when the maintainer
  asks for it. A harness that injects a process bootstrap is offering a tool, not setting policy.
- Keep secrets, tokens, personal machine paths, and local harness configuration out of commits.
- Deniz, the maintainer, writes Turkish and English interchangeably; reply in kind.

## Task Routing

Read the canon relevant to the work before proposing or changing design. ADRs explain why a
decision exists; dated research supplies evidence and may intentionally contain superseded
positions.

| Task | Read first |
| --- | --- |
| What to build next, whether something belongs here, or any design, plan, or brief | [Vision](docs/VISION.md) and [feature table](docs/feature-table.md) |
| Upstream Aspire, `Aspire.Hosting.AWS`, or LocalStack.Client behavior; package-version alignment; any compatibility conclusion | `.agents/skills/aspire-source-navigation/SKILL.md`. Resolve versions from `Directory.Packages.props` and verify the pinned ref; a default branch is not evidence. Narrow by design: a task merely mentioning Aspire does not qualify. |
| The service catalog, its generator or generated output | [Service catalog](docs/engineering/quality-gates.md#verify-the-pinned-aws-service-catalog) and the relevant [ADRs](docs/adr/) |
| Target frameworks, packages, dependencies, versioning, release or licensing | [Documentation](docs/engineering/documentation.md#document-roles) for the file that owns the value, [ADR 0002](docs/adr/0002-one-package-per-cloud.md) and [publication](docs/engineering/quality-gates.md#trusted-ci-and-publication); a dependency refresh also follows [workflow](docs/engineering/workflow.md) |
| Why a piece of the wiring is shaped the way it is, before changing it | [Hosting model](docs/architecture/hosting-model.md) and the relevant [ADRs](docs/adr/) |
| Hand-written code structure, signatures, composition, layout, or public API | [Coding style](docs/engineering/coding-style.md) |
| Test design or test code, fixtures, or backend coverage | [Testing style](docs/engineering/testing-style.md) |
| Running, filtering, or debugging tests; analyzer, build, CI, formatting, performance, or completion gates | [Quality gates](docs/engineering/quality-gates.md) and the runner notes below |
| Reviewing a change, or recognizing slop and suppressions | [Slop review](docs/engineering/slop-review.md) |
| Findings, commits, delivery, or closing a session | [Workflow](docs/engineering/workflow.md) |
| Documentation, research, ADRs or repository workflow | [Documentation](docs/engineering/documentation.md), [workflow](docs/engineering/workflow.md), and the [ADR guide](docs/adr/README.md) as applicable |
| Consumer guides, README or changelog | [Documentation](docs/engineering/documentation.md#consumer-documentation) |
| Consumer-facing configuration behavior | [Configuration](docs/CONFIGURATION.md), and [its Azure page](docs/CONFIGURATION-AZURE.md) |
| A failure that smells like an upstream defect | [Upstream Watch](docs/upstream-watch.md) for upstream defects and closing triggers; the roadmap for package defects and test gaps. Neither is license to refactor nearby code. |
| Domain terminology | [Glossary](GLOSSARY.md) |
| Contributions and pull requests | [Contribution guide](.github/CONTRIBUTING.md) |
| Security disclosure or support window | [Security policy](.github/SECURITY.md) |
| Current status, queue, open questions, or known gaps | The roadmap; recording a finding follows [workflow](docs/engineering/workflow.md#findings) |
| Dated research, plans, or handoffs | `products/aspire-hosting/` in the private `localstack-dotnet/localstack-internal` |
| A C# symbol's declaration or meaning | Rider MCP semantic tools while Rider is running, then the harness's headless LSP. Text search is for docs, manifests, comments, and literal strings. |

## Quality Gates

- Use the standard .NET restore, build, and test flow for the files you changed. A documentation-only change needs no local check: CI runs `check-repository`. Prove a command that it adds or changes.
- Tests are TUnit on Microsoft.Testing.Platform. `--filter` and `--nologo` are **false-green**: they are not valid options here and exit with "Zero tests ran". Run `dotnet test --project <csproj>`, narrow with `-- --treenode-filter "/*/*/<ClassName>/*"`, and confirm the reported total is above zero.
- Integration tests need Docker and a LocalStack-compatible runtime.
- The Aspire MCP server only sees AppHosts launched with `aspire start` from the workspace. In-process `DistributedApplicationTestingBuilder` AppHosts are invisible to it, so debugging those stays on logs and the debugger.
- Package versions live in `Directory.Packages.props`; strict analyzers and warnings-as-errors come from the shared project configuration.
- After code, project, or test changes, run the [completion gate](docs/engineering/quality-gates.md#completion-gate): Slopwatch, both format passes, the build, the repository checks, the package checks, the clone gate, and the tests, with the exact commands in order.

## Authority

- [`docs/VISION.md`](docs/VISION.md) says what the product is and when it is done. Only the maintainer changes it.
- The feature table is the definition of done for the next release.
- `docs/architecture/` and `docs/engineering/` own current normative project rules; `docs/CONFIGURATION.md` owns
  what a consumer can rely on.
- `docs/adr/` records accepted decision context, trade-offs, consequences, and reversal triggers.
- The roadmap is operational and expected to change and shrink as work lands.
- `GLOSSARY.md` owns current domain vocabulary.
- Versions, target frameworks, and tool pins are read from the file that owns them
  ([documentation](docs/engineering/documentation.md#document-roles)), never from prose.
- Dated research evidence, plans, and session handovers live in the private companion repository. That
  material is non-normative history and reference; contradicting it does not override current canon, and the
  canon here is complete without it.
- `CLAUDE.md` and the skill relay under `.claude/` are adapters that point here; they hold no policy of
  their own. Which skills a harness exposes and how its tools are wired belongs to the harness.

Repository files and current canon beat memory, transient plans, dated research, and handoffs. If
two current canonical sources appear to disagree, do not choose one silently; use the deviation
protocol.
