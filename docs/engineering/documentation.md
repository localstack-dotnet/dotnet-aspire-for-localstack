# Documentation ownership

Date: 2026-12-22

This repository must explain current behavior and accepted decisions without access to a private archive. Each current fact has one owner. Other documents may summarize a fact for their own reader and link to that owner; they must not become a second place to maintain the rule.

## Owners

| Question | Current owner |
| --- | --- |
| What is the product, and when is it done? | [Vision](../VISION.md); only the maintainer changes it |
| Which capability works on which backend, and what proves it? | [Feature table](../feature-table.md) |
| How do agents work here, and where do they look first? | [`AGENTS.md`](../../AGENTS.md); `CLAUDE.md` and native skill relays only point to it |
| How do we write hosting and build code or evolve the public API? | [Coding style](coding-style.md) |
| What should a test prove, including backend and composition scenarios? | [Testing style](testing-style.md) |
| What evidence is required for a change or a package candidate? | [Quality gates](quality-gates.md) |
| How do we review unnecessary complexity, weakened evidence, and suppressions? | [Slop review](slop-review.md) |
| How do we scope and review a PR, handle deviations, and decide delivery readiness? | [Workflow](workflow.md) |
| Why is the hosting wiring shaped the way it is? | [Hosting model](../architecture/hosting-model.md) |
| Which hard-to-reverse decisions were made, and why? | [Architecture decisions](../adr/README.md) |
| How does a consumer configure the package? | [Configuration](../CONFIGURATION.md) and the [root README](../../README.md) |
| How do I move an AppHost between major versions? | [Upgrade guide](../UPGRADING.md) |
| Which upstream defects affect this package, and what closes them? | [Upstream Watch](../upstream-watch.md) |
| Which words mean what? | [Glossary](../../GLOSSARY.md) |
| What changed in a release? | [Changelog](../../CHANGELOG.md) |
| Which package, SDK, framework, image, and CI values apply now? | `global.json`, `Directory.Build.props`, `Directory.Packages.props`, project files, `LocalStackContainerImageTags.cs`, and workflows. Prose does not copy these values. |
| What is in progress, next, deferred, or undecided? | The [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) in `localstack-dotnet/.github` |
| What did a past investigation observe, and what did a plan propose? | Dated evidence under `products/aspire-hosting/` in the private `localstack-dotnet/localstack-internal` |

## Companion repositories

Documentation is part of the change, not follow-up work. Aspire Hosting's documentation spans three repositories, and a change keeps each of them current:

- **This repository** holds current canon and consumer documentation. Update it in the same pull request as the behavior, topology, package support, or agent expectation it describes.
- **`localstack-dotnet/localstack-internal`** (private) holds dated research, design and implementation plans, handoffs, and roadmap snapshots under `products/aspire-hosting/`, with an `inventory.md`. Add new evidence there, under that repository's ingestion policy, in the same working session as the change it supports. Archived text is evidence: it is never current policy, open work, or approval.
- **`localstack-dotnet/.github`** holds the [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) and the organization roadmap. When a workstream starts, lands, or is deferred, update the roadmap in a companion pull request.

Pushing to or opening a pull request in a companion repository follows the same approval rule as this one.

At session close, [check all three repositories](workflow.md#close-a-work-session) for uncommitted or unpushed documentation and checkouts left on merged branches.

Canon here cites private evidence by date and title, for example: internal evidence, 2026-10-16, "Aspire/AWS evolution research". Evidence that was public before 2026-11-05 may instead be cited by a permalink pinned to its last public revision. Never link a private repository path from canon, and never move a fact that canon needs into the private archive.

## Lifecycles

- **Current architecture, configuration, and Upstream Watch** describe the checked-in behavior and change with it. A `Date:` line is the latest substantive update.
- **Research** is dated evidence and may describe superseded states. Name it `YYYY-MM-DD-<topic>.md` in the archive.
- **Plans and handoffs** are temporary. Retire them after their durable outcome reaches canon, the changelog, or the roadmap.
- **Release history** belongs to the changelog. A merged change is not a published package.

## Writing rules

- Prefer the existing natural owner to a new document.
- Moving documentation is relocation, not summarization: keep unique claims, dates, commits, measurements, and rejected alternatives in their new owner or in dated evidence before deleting the old text.
- References point one way: documents may cite code, but code never cites a document. Comments, XML docs, project files, and workflows explain the current state on their own, without a spec, plan, phase, task code, or document path. A message to a user may name a guide. The [repository checks](quality-gates.md#repository-checks) enforce this for comments.
- A sentence that must change when a task ends belongs in the roadmap or a handoff, not here.
- Write short, plain sentences. Describe the current state, not its history. Keep a table cell to a phrase; a paragraph belongs below the table.
- Write for the reader who needs the fact. Explain consumer-visible behavior and
  migration in the README, configuration guide, or changelog as appropriate. Do not
  ask consumers to read upstream source to know how this package behaves.
- Render changed Markdown and check the links, anchors, and changed commands under
  [quality gates](quality-gates.md#choose-checks-for-the-diff). Review enforces ownership,
  factual currency, and the examples' claims. The [repository checks](quality-gates.md#repository-checks)
  compile the C# examples.
- When current owners disagree, surface the contradiction using the
  [deviation ladder](workflow.md#handle-deviations) instead of silently choosing one.
