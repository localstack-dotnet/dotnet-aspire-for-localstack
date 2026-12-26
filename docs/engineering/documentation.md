# Documentation

Date: 2026-12-26

Canonical rules for documentation ownership, authority, lifecycle, references, and lossless
maintenance.

## Document roles

| Role | Homes | Meaning |
|---|---|---|
| Agent entry point | `AGENTS.md` | Universal operating rules and task-to-canon routing only |
| Vision | `docs/VISION.md` | What the product is, who it is for and when it is done; only the maintainer changes it |
| Current architecture | `docs/architecture/` | Normative current technical decisions |
| Current engineering practice | `docs/engineering/` | Normative current authoring, quality, workflow, and documentation rules |
| Decision rationale | `docs/adr/` | Accepted decision context, trade-offs, consequences, and reversal triggers |
| Domain vocabulary | `GLOSSARY.md` | Current terms and explicitly avoided synonyms |
| Operational state | The [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) | What is done, next, open, and known to be incomplete; shrinks as work lands |
| Definition of done | [`docs/feature-table.md`](../feature-table.md) | Which capability works on which backend, and what proves it |
| Upstream defects | [`docs/upstream-watch.md`](../upstream-watch.md) | Which upstream defects affect this package, and what closes them |
| Consumer documentation | [`README.md`](../../README.md), [`docs/CONFIGURATION.md`](../CONFIGURATION.md) for AWS and what both packages share, [`docs/CONFIGURATION-AZURE.md`](../CONFIGURATION-AZURE.md), [`docs/UPGRADING.md`](../UPGRADING.md), [`CHANGELOG.md`](../../CHANGELOG.md) | How to use the shipped packages, complete on its own (Consumer documentation, below) |
| Package, SDK, framework, image and CI values | `global.json`, `Directory.Build.props`, `Directory.Packages.props`, the project files, `LocalStackContainerImageTags.cs`, the workflows | The value itself, never a copy in prose |

Dated research evidence and session operations live in a private companion repository
(`localstack-dotnet/localstack-internal`); the canonical documentation here is complete
without it.

Repository files and current canonical documents beat memory, dated research, transient plans, and
handoffs. If two current canonical sources appear to disagree, do not pick a winner silently; use
the [deviation protocol](deviation-protocol.md).

## One canonical home

Every current fact has one canonical owner. Other appearances are short relays that link to the
owner instead of restating the full rule. Change-prone values are read from their mechanical source
instead of copied into prose.

Documentation refactors are lossless relocations, not summarization exercises. Preserve useful,
unique information in an appropriate canonical, rationale, evidence, or operational home. Delete a
passage only after proving it is an exact duplicate, obsolete without historical value, or retained
in a more authoritative source. Git history is not a substitute for accessible, useful canon.

Current-state documents describe the status quo rather than narrating their amendment history.
Dated research preserves the history and may state decisions later superseded; it must never be
used as current policy without following its links to current canon. ADRs record decision rationale,
not work-queue state.

## Dates and lifecycle

Every hand-written document under `docs/` carries a `Date:` line.

- In current-state and operational documents, `Date:` is the latest substantive update.
- In ADRs, `Date:` is the date of the decision represented by the current record; a material
  decision revision moves it, while an editorial link correction does not.
- Where a `Date:` records a historical snapshot rather than a current state, an editorial
  correction does not rewrite it.

A sentence that must change when a task completes belongs in the roadmap or a temporary
handoff, not in evergreen architecture or engineering canon. Keep affected documentation current in
the same change as code; documentation is not follow-up work.

## References

References point one way: documentation may cite code, but code artifacts never cite documentation.
Comments in source, project files, `.editorconfig`, workflows, and generated files explain the
status quo locally; they do not point to movable prose or narrate decision history.
Two log messages of the AWS package that name a guide are open debt.

Canonical documents — architecture, engineering, ADRs, and `GLOSSARY.md` — never point at the
private companion repository's paths or numbering (research-log questions, sessions, document
numbers) or at the roadmap's content, which moves as work lands. Dated evidence is cited inline
by date and title, for example: internal evidence, 2026-10-16, "Aspire/AWS evolution
research". Naming the roadmap as the home of operational state, as the table above and `AGENTS.md`
do, is routing, not a reference.

Audience decides placement. Knowledge for consumers of the packages belongs in the consumer
documentation; knowledge shared by maintainers and agents belongs in architecture, engineering,
ADR, domain, or operational documents; guidance needed only by coding agents belongs in
`AGENTS.md` or the private companion repository.

ADRs are created lazily under the criteria in the [ADR guide](../adr/README.md). Handovers are consumed against
live Git and GitHub, then deleted when the follow-up ships or a newer handoff supersedes them.

## Consumer documentation

`README.md`, the configuration guides, the upgrade guide and `CHANGELOG.md` speak to people using the packages.

- A change that alters what a consumer sees updates the guide or README section that describes it,
  in the same pull request.
- Every `csharp` fence in the README and the guides compiles in CI (`check-repository`), except a deliberate
  fragment, which carries `<!-- snippet: fragment -->` on the line directly above its fence; use it only where
  no complete form exists.
- `CHANGELOG.md` gets an entry under "Unreleased" for every user-facing change, in the same pull
  request. A released section is the delta from the previous published package: it states the
  status quo a consumer upgrading from that package meets, never the order of intermediate commits
  or previews. A break stands under "Breaking changes" and nowhere else.
- The README shows the project's status through BadgeSmith
  (`api.localstackfor.net`): one test-result badge per CI operating system, and one nuget.org badge
  and one GitHub Packages badge per package a consumer installs, each with `?prerelease=true` while
  its feed carries only prereleases. CI posts each operating system's test counts from `master`
  pushes through BadgeSmith's pinned `update-test-badge` action, and a failed post never fails CI;
  the workflow's comments own the mechanics. Each badge URL is checked live before it is committed.
- Consumer documentation names upstream where its behaviour matters, but never sends a
  reader to upstream's code, issues or documentation to learn how this package behaves; what a consumer
  needs is stated here.

## Rules of this repository

- `CLAUDE.md` and native skill relays only point to `AGENTS.md`.
- Keep a table cell to a phrase; a paragraph belongs below the table.
- An old example in the upgrade guide carries `<!-- snippet: 13.x -->` in place of the fragment mark, because it
  compiles only against 13.x.
- Evidence that was public before 2026-11-05 may be cited by a permalink pinned to its last public revision.
- A change that makes the roadmap untrue corrects it there, in the same working session. The roadmap is in
  another repository, so it cannot move in the same pull request.
- A merged change is not a published package. Check the actual package feed before claiming that a version is
  published.

### Companion repositories

- **`localstack-dotnet/localstack-internal`** (private) holds dated research, plans, handoffs, and roadmap
  snapshots, with an inventory; [`AGENTS.md`](../../AGENTS.md#task-routing) says where. Add new evidence there, under
  that repository's ingestion policy, in the same working session as the change it supports. Name it
  `YYYY-MM-DD-<topic>.md`. Archived text is evidence: it is never current policy, open work, or approval.
- **`localstack-dotnet/.github`** holds the Aspire Hosting roadmap and the organization roadmap.

Pushing to a companion repository, or opening a pull request there, follows the same approval rule as this
one.
