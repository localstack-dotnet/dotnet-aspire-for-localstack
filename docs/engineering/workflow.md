# Repository Workflow

Date: 2026-12-26

Canonical working agreements for research, implementation, temporary work, verification, and Git
history.

## Collaboration

- Be direct, practical, and clear. Challenge decisions with mechanisms and sources rather than
  convention; do not agree your way into a weaker architecture.
- A question asks for an answer, not an unrequested mutation. When a request is ambiguous, present
  the options, recommend one, and ask.
- Read the canon and the code a change touches before writing. When the request leaves the structure
  open, take the shape the surrounding code already uses and name it in your summary. Prefer the
  smallest correct change over a broad refactor.
- When implementation contradicts current canon, stop the affected work and follow
  `deviation-protocol.md`; never silently code around the contradiction.

## Claims about Aspire, its integrations, and the emulators

This rule covers every new claim that Aspire, its AWS or Azure integration, an SDK, LocalStack or
Floci cannot do something, in any words and in any text: a design, a plan, an issue, a pull request,
a review, a message. It does not cover the limits of .NET, of a target framework or of these
packages.

What one part of them does not offer, another part often does. Check all of these places:

1. the public API in the pinned source, including extension points other than the obvious one:
   resource annotations, lifecycle events, callbacks and hosted services;
2. the configuration: options, environment variables and image settings;
3. the integration packages for one service or language, which can solve it for that one only;
4. the emulator's own API beside the cloud's API, and its other images and editions;
5. the vendor's own integration, samples and tools: how they meet the same need;
6. a real run: try it. If the other places gave nothing to try, say so.

Read the source of the one that the claim is about, at the version that the repository pins:
`Directory.Packages.props` for Aspire, its integrations and the SDKs
(`.agents/skills/aspire-source-navigation/SKILL.md` says how), and the four `*ContainerImageTags.cs`
files for the images of LocalStack and Floci. Where a source is not public, a run at the pin takes
its place.

Where the claim is first made, write the result of each place. Later text links to that record
instead of repeating it. Until every place is checked, write only where you looked, for example "not
found in the public API", and rest no decision on it.

## Repository artifacts and temporary work

All repository-authored artifacts are written in English.

Everything temporary - prototypes, scratch scripts, generated probes, and working notes - lives
outside the checkout. Nothing permanent references it. Validated outcomes move into code or
canonical documentation.

Upstream checkouts under `external/` are read-only evidence. Never hand-edit them.

## Verification and generated output

Verification requirements live in `quality-gates.md`, including the local check a change needs
before its pull request and the full gate CI runs on it. Run the local check, confirm the CI result
before claiming completion, and state honestly what was not run. Generated output changes through
the generator and is reviewed as a complete diff; it is never hand-edited.

## Findings

A finding that the change at hand does not fix gets a record before the work moves on. Where the
record lives depends on who uses it:

- Work an outside person can act on or follow, and work scheduled for a release, is a public issue.
- Other backlog is a row in the
  [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md).
- A finding about process alone, and process records such as plans, handoffs and ledgers, live in
  the private companion repository.

A declined finding gets one line with its reason in the pull request, and only when a later reader
would find the same thing again. A reading without a pull request puts that line where the reading
was asked for. Scratch notes, session messages, and review reports are evidence, not records.

## Dependency refresh

Versions live in `Directory.Packages.props`, the SDK in `global.json`, and repository tools in
`.config/dotnet-tools.json`; the emulator images, the AWS CDK, the clone detector and the tools that
CI installs each stand in the file that pins them (`*ContainerImageTags.cs`, `tools/cdk/`,
`tools/jscpd/`, `.github/actions/setup-build/`). A refresh takes the latest stable versions; a
prerelease arrives only with the work that needs it. It lands as one pull request with one commit
per class, in this order, so a class can be reverted alone, and the pull request passes the full
completion gate:

1. **Servicing and shipped dependencies** — the SDK feature band, the runtime's servicing packages,
   and Aspire with its integrations. The CHANGELOG names every raised dependency floor of a shipped
   package and the security fixes it carries; the entries of `../upstream-watch.md` for that
   dependency are read again: one may close now.
2. **Generator and tooling** — `check-catalog` stays green, and the generated catalog files stay
   byte-identical.
3. **Analyzers** — every new diagnostic is decided per rule under the analyzer policy in
   `quality-gates.md`, never by a blanket suppression.
4. **Test stack** — last, so a test-host regression is the last commit; a snapshot format change is
   reviewed as a complete diff.

## Documentation sessions

Research and decision sessions end with a documentation pass. Current canon or ADR updates when a
decision changes land here as one coherent commit; operational state goes to the roadmap. The
question, the finding, the decision and topic evidence go to the private companion repository, and
canon cites them by date and title (`documentation.md`).

Documentation maintenance follows `documentation.md`, especially its lossless-relocation and
single-owner rules.

## Commits and CI

- Commit on a feature branch, push, open pull requests, dispatch CI and merge into the integration
  branch without asking.
- Use Conventional Commits: `feat`, `fix`, `perf`, `docs`, `test`, `refactor`, `build`, `ci`, or
  `chore`. Commits and pull request descriptions carry no AI-attribution trailers or footers
  (session links, co-author lines, "generated with" notes), even when a tool adds them by default.
- `perf` is distinct from `refactor` because performance work requires before/after benchmark
  evidence.
- A pull request opens once its change is reviewed and, where `quality-gates.md` asks for the local
  check, has passed it, so the CI the pull request triggers runs on finished work.
- Everything lands on the integration branch of the next release, `release/17.0`. `master` holds the
  last release, and only the maintainer moves it. A NuGet.org release is the maintainer's own step.
- A pull request merges once the `CI result` check of its own head is green and an independent
  reviewer has read the complete diff and found nothing blocking. When GitHub had no macOS runner,
  the tests run on a Mac first ([what CI runs](quality-gates.md#what-ci-runs)). A green result from
  an older base is not enough: there is no merge queue, so only the run of the merge commit tests
  the code as it was merged. After the merge, the work is done when that run is green, and a red one
  is fixed or reverted before the next merge. A merge of only Markdown and `LICENSE` runs
  `check-repository` and publishes nothing. Every other merge into `release/17.0` publishes a
  preview to GitHub Packages, once the trusted pair, the macOS tests and the packed-consumer check
  of that run are green.
- CI runs on every pull request to `master` and `release/**`. A change whose paths are all Markdown
  or `LICENSE` passes without the build and test jobs. A push is classified in the same way, against
  the commit that the branch had before it. Never put `[skip ci]` in a pull request's commits: the
  `CI result` check would not report, and the pull request could not merge.

## Rules of this repository

- [`tools/LocalStack.Tools`](../../tools/LocalStack.Tools) owns the reusable build, test and package logic. GitHub Actions
  owns event selection, runners, permissions, credential delivery and artifact transport. A workflow step calls a tool
  command, or one of the standard .NET commands.
- Fix a defect that you find inside your change. When the revision changes after a review or a proof, read the new difference and refresh the evidence that it touches.
- The minimums that a consumer gets do not move with a refresh. Raising one is a decision of the maintainer, and the
  changelog then names it.
- An upstream defect and its closing trigger go to [Upstream Watch](../upstream-watch.md).
- A pull request names the row of the [feature table](../feature-table.md) that it serves, or why it serves none.
- Versions that must move together move together, with the coupling explained. A refresh verifies both package targets and the
  applicable [compatibility evidence](quality-gates.md#package-and-runtime-evidence).
- When a session closes, name what is not committed or not pushed. An open pull request is a valid handoff.

### Delivery and release

- **Delivery** requires evidence for the accepted consumer contract, including any new backend and
  composition cases. Record the status in the roadmap.
- **Publication** uses the authorized route and evidence for the candidate revision and archive. Use
  declared release conventions and keep trust decisions with the owner. The current routes are in
  [quality gates](quality-gates.md#trusted-ci-and-publication).
