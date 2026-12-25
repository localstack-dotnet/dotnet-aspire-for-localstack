# Workflow

Review enforces this workflow. CI supplies evidence for the checks it actually runs;
it does not approve scope, exceptions, findings, or publication.

## Scope and review a change

State the consumer behavior or engineering problem, the row of the
[feature table](../feature-table.md) it serves or why it serves none, the proposed boundaries, and the
evidence the PR supplies. Keep unrelated cleanup out of the diff. Update the owner of any
fact the change affects. See [documentation ownership](documentation.md).

Read the relevant guidance and source before editing. Prefer the smallest change that
proves the intended outcome. Leave prototypes and diagnostic probes out of the tracked
tree; promote only the durable result to source or its documentation owner.

For each deleted test, name the test in the PR and identify the removed contract or the
specific surviving coverage. Restore coverage if the contract survives and no assertion
still protects it. Apply the same scrutiny when an assertion changes or a test is skipped.
Follow the [root approval rules](../../AGENTS.md#autonomy-and-approval) for those actions.

Review the full diff against its stated scope and the [slop review rubric](slop-review.md#rubric).
Report findings by severity with file and line references. Explain the impact and the
smallest correction that would address it. Record the disposition of findings left open.

## Check before you say it cannot be done

What one part of a dependency does not offer, another part often does. Before a design,
plan, or message says that Aspire, its AWS or Azure integration, an SDK, LocalStack, or
Floci cannot do something, check:

1. the pinned source, including extension points other than the obvious one;
2. the configuration: options, environment variables, and image settings;
3. how the vendor's own integration or samples meet the same need;
4. a real run. If the other places gave nothing to try, say so.

Write the result of each place where the claim is first made, and link to it later. Until
then, write only where you looked, and rest no decision on the claim.

## Record findings

Fix a defect you find in the change in progress. Record only what you truly leave open, and why, before handing the work back.
Record the impact, evidence, disposition, and what would close the finding. Use the
PR for a decision about that diff; put ongoing package work in the roadmap or its
tracked issue. Put upstream defects and their closing triggers in
[Upstream Watch](../upstream-watch.md), and durable process evidence with its
[documentation owner](documentation.md). When you decline a finding that a later reader
would raise again, give the reason in one line of the pull request. Any other declined
finding needs no record. Follow root approval for outward-facing actions.

## Refresh dependencies deliberately

Change the owning pin, not a consumer's copy. Prefer stable releases unless a named
compatibility goal needs a prerelease. Where versions must move together, explain the
coupling; otherwise keep shipped dependencies, build tools, analyzers, and test
infrastructure reviewable and reversible as separate groups. Check what changed in the
dependency or tool, the resulting package dependency floor, and any new diagnostics
or test behavior. Verify both package targets and the applicable
[compatibility evidence](quality-gates.md#package-and-runtime-evidence).
Dependency Review checks dependency risk on its selected PRs; it does not verify SDK
compatibility, analyzer changes, or caller behavior.

## Handle deviations

When implementation contradicts a documented path, approved constraint, or decision,
classify it before acting. Use the higher level when unsure. No level grants approval
that [the root rules](../../AGENTS.md#autonomy-and-approval) reserve.

| Level | Trigger | Action |
| --- | --- | --- |
| 0 — Implementation detail | The choice is below the scope of current guidance and the agreed change; the contract and trust boundaries stay the same. | Choose the small, conventional implementation. Note it in the PR if a reviewer would reasonably ask why. |
| 1 — Recorded fallback | The documented path fails and the owning decision already names a fallback for this exact trigger. | Verify the trigger and use the recorded fallback. Record what fired in the PR and update any affected current documentation in the same change. |
| 2 — Incorrect guidance or blocking assumption | Source, runtime behavior, or build evidence contradicts a current fact or an approved implementation constraint; no fallback applies. | Capture source or reproduction evidence, correct the owner in the same change, and continue. Record the correction and its evidence in the pull request. When the correction would change a maintainer decision, treat it as level 3. |
| 3 — Accepted decision at risk | Proceeding would change the vision, an accepted architecture, compatibility contract, engineering requirement, or publication boundary. A plan that silently leaves out a row of the feature table is this level too; one that names what it postpones is not. | Stop that slice. Bring impact, evidence, and options to the maintainer. Continue only after the decision is explicitly confirmed or replaced in its owner. |
| 4 — Pragmatic hack at an upstream boundary | A required behavior has no supported public extension point. | Keep the exception narrow and meet **all four** conditions below. |

1. Cite the pinned upstream code that owns the behavior and show why its public API cannot express it.
2. Track the missing extension point under W9 in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) with an upstream issue or PR. Until the owner authorizes filing, retain the draft there or link to its owner; do not describe a draft as filed.
3. Add a contract test that fails if the relied-on upstream detail changes, and run it on every upgrade of that dependency. For example, [AwsUpstreamTypesTests](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsUpstreamTypesTests.cs) resolves the internal AWS types this package recognizes and checks the shapes it needs.
4. Record the specific removal condition in [Upstream Watch](../upstream-watch.md), such as a released public extension point that passes the same contract test.

Delegated work reports a contradiction to its lead rather than resolving levels 2–4
locally. Unaffected work can continue. For a workaround, reproduce the root cause,
prefer the supported .NET or Aspire path, cite pinned upstream evidence where
applicable, and keep the exception scoped. Record the affected rule, evidence, scope,
and removal condition in the PR; keep the condition near the workaround or in Upstream
Watch. Apply the [suppression policy](slop-review.md#suppression-policy) if a diagnostic
is involved.

## Commits and CI

Commit, push, and open a PR as [`AGENTS.md`](../../AGENTS.md#autonomy-and-approval)
allows. Use its Conventional Commit types
and no AI attribution trailers. Before requesting review, run the applicable
[local checks](quality-gates.md#completion-gate). Read the CI result for
the revision reviewed. If the revision changes, check the new diff and refresh
affected evidence; do not pass off an earlier result as current. Do not skip required
CI or treat a path-filtered job as executed.

## Review delivery and release

- **Checks** provide evidence for a revision. Review which routes and cases executed and
  inspect the artifacts required by [quality gates](quality-gates.md).
- **Merge:** A green check run is not acceptance; merge only after the full diff has passed the slop review rubric.
  Apply the [rubric](slop-review.md#rubric), follow the
  repository's authorization and record unresolved conditions that affect delivery.
- **Delivery** requires evidence for the accepted consumer contract, including any new
  backend and composition cases. Record status in the roadmap under
  [documentation ownership](documentation.md#companion-repositories).
- **Publication** uses the authorized route and evidence for the candidate revision and
  archive. Use declared release conventions and keep trust decisions with the owner.
  The current routes are in [quality gates](quality-gates.md#trusted-ci-and-publication).
- **After a stable release,** the first change writes the new tag into
  [`published-tests.txt`](../../tools/LocalStack.Tools/RepositoryChecks/published-tests.txt) and deletes its lines. Until
  then `check-repository` fails for every pull request.

## Close a work session

Check all three documentation owners: this repository's public canon, the Aspire Hosting
roadmap in `localstack-dotnet/.github`, and the evidence **and inventory** in
`localstack-dotnet/localstack-internal`. For each checkout, fetch its remote, inspect
its working tree (including untracked files), its upstream and any unpushed commits.
Confirm that every document produced or changed in the session is committed and pushed
to its intended branch. An open documentation PR is a valid handoff; an untracked note
or a commit that exists only locally is not.

If the checkout's branch has already merged, move any outstanding work to a branch
based on the current target, then leave the checkout on a current branch. Preserve
unrelated edits. If permission or someone else's work blocks closure, name the repo,
branch and outstanding document instead of declaring the session closed.
