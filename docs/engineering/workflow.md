# Workflow

Date: 2026-12-26

Canonical working agreements for research, implementation, temporary work, verification, and Git
history. Review enforces them. CI supplies evidence for the checks it runs; it does not approve scope,
exceptions, findings, or publication.

## Collaboration

- Be direct, practical, and clear. Challenge decisions with mechanisms and sources rather than
  convention; do not agree your way into a weaker architecture.
- A question asks for an answer, not an unrequested mutation. When a request is ambiguous, present
  the options, recommend one, and ask.
- Read the canon and the code a change touches before writing. When the request leaves the structure
  open, take the shape the surrounding code already uses and name it in your summary. Prefer the
  smallest correct change over a broad refactor.
- When implementation contradicts current canon, stop the affected work and follow the
  [deviation protocol](deviation-protocol.md); never silently code around the contradiction.

## Claims about Aspire, its integrations, and the emulators

This rule covers every new claim that Aspire, its AWS or Azure integration, an SDK, LocalStack, or Floci
cannot do something, in any words and in any text: a design, a plan, an issue, a pull request, a review,
a message. It does not cover the limits of .NET, of a target framework, or of this package.

What one part of them does not offer, another part often does. Check all of these places:

1. the public API in the pinned source, including extension points other than the obvious one: resource
   annotations, lifecycle events, callbacks, and hosted services;
2. the configuration: options, environment variables, and image settings;
3. the integration packages for one service or language, which can solve it for that one only;
4. the emulator's own API beside the cloud's API, and its other images and editions;
5. the vendor's own integration, samples, and tools: how they meet the same need;
6. a real run: try it. If the other places gave nothing to try, say so.

Read upstream source at the version that `Directory.Packages.props` pins; the
[source navigation skill](../../.agents/skills/aspire-source-navigation/SKILL.md) says how.

Where the claim is first made, write the result of each place. Later text links to that record instead of
repeating it. Until every place is checked, write only where you looked, for example "not found in the
public API", and rest no decision on it.

## Repository artifacts and temporary work

All repository-authored artifacts are written in English.

Everything temporary (prototypes, scratch scripts, generated probes, and working notes) lives outside
the tracked tree, in a folder that Git ignores. Nothing permanent references it. Validated outcomes move
into code or canonical documentation. Upstream checkouts under `external/` are read-only evidence; never edit
them by hand.

## Scope and review

State the consumer behavior or engineering problem, the row of the [feature table](../feature-table.md)
the change serves or why it serves none, the boundaries, and the evidence the pull request supplies. Keep
unrelated cleanup out of the diff, and update the owner of every fact the change affects
([documentation](documentation.md)).

For each deleted test, name it in the pull request with the contract that was removed or the coverage that
survives ([gardening](slop-review.md#gardening)). Apply the same scrutiny when an assertion changes.

Review the full diff against its stated scope and the [rubric](slop-review.md#rubric). Report findings by
severity, with file, line, impact, and the smallest correction.

## Verification and generated output

Verification requirements live in [quality gates](quality-gates.md), including the local check a change
needs before its pull request and the checks CI runs on it. Run the local check, confirm the CI result
before claiming completion, and state honestly what was not run. Read the CI result for the revision
reviewed: when the revision changes, check the new diff and refresh the affected evidence. Generated output
changes through its generator and is reviewed as a complete diff; it is never hand-edited.

[`tools/LocalStack.Tools`](../../tools/LocalStack.Tools) owns the reusable build, test, and package logic.
GitHub Actions owns event selection, runners, permissions, credential delivery, and artifact transport. A
workflow step calls a tool command.

## Findings

A finding that the change at hand does not fix gets a record before the work moves on. Fix a defect you
find inside your change. Where the record lives depends on who uses it:

- Work an outside person can act on or follow, and work scheduled for a release, is a public
  [issue](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues).
- Other backlog is a row in the
  [Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md).
- An upstream defect and its closing trigger go to [Upstream Watch](../upstream-watch.md).
- A finding about process alone, and process records such as plans, handoffs, and ledgers, live in
  the private companion repository.

A declined finding gets one line with its reason in the pull request, and only when a later reader
would find the same thing again. A reading without a pull request puts that line where the reading
was asked for. Scratch notes, session messages, and review reports are evidence, not records.

## Dependency refresh

Versions live in `Directory.Packages.props`, the SDK in `global.json`, and repository tools in
`.config/dotnet-tools.json`. Change the owning pin, not a consumer's copy. A refresh takes the latest
stable versions; a prerelease arrives only with the work that needs it. It lands as one pull request with
one commit per class, in this order, so a class can be reverted alone, and the pull request passes the
full completion gate:

1. **Servicing and shipped dependencies**: the SDK feature band, the runtime's servicing packages, Aspire
   and its integrations. Versions that must move together move together, with the coupling explained. The
   minimums that a consumer gets do not move with a refresh; raising one is a decision of the maintainer,
   and the changelog then names it and the security fixes it carries. Every entry of
   [Upstream Watch](../upstream-watch.md) for that dependency is read again: one may close now.
2. **Generator and tooling**: the generated output stays byte-identical, or its difference is the subject
   of the commit.
3. **Analyzers**: every new diagnostic is decided per rule under the
   [analyzer policy](quality-gates.md#analyzer-policy), never by a blanket suppression.
4. **Test stack**: last, so a test-host regression is the last commit.

Verify both package targets and the applicable
[compatibility evidence](quality-gates.md#package-and-runtime-evidence). Dependency Review checks
dependency risk on the pull requests it selects; it does not verify compatibility, analyzer changes, or
caller behavior.

## Documentation sessions

Research and decision sessions end with a documentation pass. Current canon or ADR updates when a
decision changes land here as one coherent commit; operational state goes to the roadmap. The
chronological research log (question, finding, decision) and topic evidence go to the private companion
repository, and canon cites them by date and title ([documentation](documentation.md#references)).

Documentation maintenance follows [documentation](documentation.md), especially its lossless-relocation
and single-owner rules.

## Commits and CI

- Commit on a feature branch, push, open pull requests, and dispatch CI as
  [`AGENTS.md`](../../AGENTS.md#autonomy-and-approval) allows; it also lists what only the maintainer
  decides.
- Use Conventional Commits: `feat`, `fix`, `perf`, `docs`, `test`, `refactor`, `build`, `ci`, or
  `chore`. Commits and pull request descriptions carry no AI-attribution trailers or footers
  (session links, co-author lines, "generated with" notes), even when a tool adds them by default.
- `perf` is distinct from `refactor` because performance work requires before and after benchmark
  evidence. The list of types in `AGENTS.md` does not name `perf` yet; the maintainer decides about it.
- A pull request opens once its change is reviewed and, where [quality gates](quality-gates.md) asks for
  the local check, has passed it, so the CI the pull request triggers runs on finished work.
- New work goes to the integration branch of the next release (`release/17.0`). `master` holds the last
  release, and only the maintainer moves it.
- A pull request may be merged into the integration branch once the "CI result" check of its own head is
  green and an independent reviewer has read the complete diff and found nothing blocking. A green check
  run is not acceptance. The push publishes a preview to GitHub Packages. After the merge, the work is done
  when the CI the merge commit triggers is green: a green result from an older base is not enough. A merge
  of only Markdown and `LICENSE` triggers no run, and its pull request result stands.
- CI runs on every pull request. A change whose paths are all Markdown or `LICENSE` skips the build and
  test jobs. A push that starts CI is never classified: only a full run covers the code it holds. Never put
  `[skip ci]` in a pull request's commits: the "CI result" check would not report. Do not treat a job that
  a path filter left out as executed.

## Delivery and release

- **Delivery** requires evidence for the accepted consumer contract, including any new backend and
  composition cases. Record the status in the roadmap.
- **Publication** uses the authorized route and evidence for the candidate revision and archive. Use
  declared release conventions and keep trust decisions with the owner. The current routes are in
  [quality gates](quality-gates.md#trusted-ci-and-publication).

## Close a work session

Check all three documentation owners: this repository, the roadmap in `localstack-dotnet/.github`, and the
evidence **and inventory** in `localstack-dotnet/localstack-internal`. For each checkout, fetch its remote
and inspect its working tree (including untracked files), its upstream, and any unpushed commits. Every
document produced or changed in the session is committed and pushed to its intended branch. An open
documentation pull request is a valid handoff; an untracked note or a commit that exists only locally is
not.

If the checkout's branch has already merged, move any outstanding work to a branch based on the current
target, then leave the checkout on a current branch. Preserve unrelated edits. If permission or someone
else's work blocks closure, name the repository, branch, and outstanding document instead of declaring the
session closed.

## Where this repository differs from its model

The rules in `docs/engineering/`, `docs/adr/README.md`, `AGENTS.md`, and the contribution guide are those of
the [OpenCode SDK for .NET](https://github.com/opencode-dotnet/opencode-sdk-dotnet), with this repository's
names, tools, and examples. The maintainer decided three differences:

- Agents commit without asking.
- Tests that shipped in a published release stay outside gardening.
- A hung test host writes no memory dump, because the dump would hold tokens.
