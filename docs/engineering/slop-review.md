# Slop review

Slop makes a diff harder to trust or maintain without earning that cost. It can look
plausible and pass a build. Review the effect of the change and ask for evidence that
would expose an incorrect result. Deliberate debt has a named trade-off, owner, and
closing condition; an unnecessary or unproven hunk is not debt just because it passes.

## Catalogue

| Signal in the diff | Evidence of a correction |
| --- | --- |
| Target framework lists copied into workflows or the tool | Change the owning MSBuild value in a scratch run and show that consumers follow the evaluated list. |
| A concrete release branch name wired into multiple conditions | Route by the declared release convention and check representative matching and excluded refs against the intended trust boundary. |
| The same runner setup repeated across workflows | Use the shared composite setup and verify each affected caller still receives its prerequisites. |
| A hand-written Aspire CLI setup step alongside a supported manifest or SDK mechanism | Use the declared tool and standard setup path. Show a cold build reaches the supported install or discovery path. If it fails, reproduce the failure before proposing a workaround. |
| A test project declared as an AppHost through `IsAspireHost`, then using `ASPIRE_SUPPRESS_CLI_RUN_HOOK` to silence the resulting hook | Use a fixture whose role matches its purpose. Verify MSBuild's evaluated role, the affected build, and the lifecycle behavior the test exercises. |
| A block of the same attributes repeated on every `ProjectReference` | Determine which metadata is required. Apply common defaults at the owning scope and compare evaluated items and affected build outputs. |
| A test repeats what another test, the compiler, or an API baseline already checks | For a new test: break the behavior once and name the check that fails. If another one fails too, leave the new test out. |
| A plan, task, or question code in a comment or test name | Say the reason itself, in words a reader without the plan understands. |
| Tests disappear with no explanation or an assertion stops checking the outcome | Account for each test by name, show the surviving assertion or replacement execution, and follow the review and approval rules in [workflow](workflow.md#scope-and-review-a-change). |
| An error is swallowed, a fallback hides failed routing, or cancellation is discarded | Show a failure or cancellation reaching its caller and verify that the disallowed side effect never occurs. |
| A new abstraction or public claim has no caller, observable contract, or evidence | Trace it to a real use case and show the exercised behavior. Remove it if it adds no behavior or information. |
| A chain of helpers hides policy, or a new layer has nothing to vary | Find the concept that needs a named contract, or remove the layer that serves no caller. See [coding style](coding-style.md). |
| Unowned background work, or null-forgiving without a proven invariant | Identify the operation owner and fault path, or establish the null guarantee at the owning boundary. |
| A test copies the implementation's output or waits a fixed interval for success | Use an independent expected result and an observable condition. Show that a meaningful negative case fails as intended. |
| Repeated rules in prose or configuration, or comments that only describe the implementation line by line | Link to the fact owner and use comments to explain an invariant or a reason the code cannot express. Public XML summaries describe the consumer contract. |

## Not slop here

Explicit per-backend expectations, a reference-specific metadata override with a real build
effect, and a migration adapter that protects an existing caller can each earn their place.
When an upstream public extension point is missing, a narrow hack is justified only
if it meets all four [level 4 deviation conditions](workflow.md#handle-deviations).

## Rubric

1. **Purpose.** Trace the hunk to the PR's stated behavior or evidence. A helper or
   abstraction should carry an invariant, a needed seam, or a consumer contract.
2. **Ownership.** Trace each value and rule to its owning declaration. Check existing
   code and documented framework mechanisms before accepting a parallel path.
3. **Correctness.** Follow the success, failure, cancellation, and cleanup paths. Check
   scope when state can reach another resource or workload.
4. **Evidence.** Identify the assertion, evaluated setting, or consumer run that would
   fail if the change were wrong. Look for disappearing tests, missing case totals, and
   diagnostics hidden by catch blocks, skips, or suppressions.
5. **Restraint.** Ask what in this diff could go before it merges. A finding that asks for
   one more guard or test names the realistic failure it prevents. A diff that removes or
   weakens a test follows the [gardening](#gardening) rules.

## Gardening

Slop grows back from the instruction that asks for it. After each wave of work, and after
every release, make one pass over the commits, the review findings, and the tests added:

1. A mistake that happened twice is a class. Fix the class, not the instance.
2. Use the strongest means that works: remove the second way of doing it; then a type or an
   analyzer; then a repository check whose message names the fix; then a test. Prose comes
   last, because nothing fails when somebody skips it.
3. Show that a new check fails on the real mistake.
4. Delete the prose that a check now enforces.
5. Find the instruction that asked for the slop (a template, a brief, a rule here) and change it.

The project lead owns this pass and reports how much the tests grew and why.

Tests are pruned under these rules:

- **Published tests stay.** A test that is in the latest published release tag is outside this
  pass, and so is the infrastructure it uses. That another test catches the same defect is
  no reason to remove it. Only the maintainer decides about one.
- **Newer tests are pruned without asking.** One goes when it protects nothing that
  [testing style](testing-style.md#1-a-test-protects-the-product) names. The pull request names it, the defect it
  caught, and what catches that defect now.
- **In bulk, two readers judge each test,** agents from two different model families. Only a
  test that both would remove is a candidate. Then break the behavior it covers with all
  proposed removals applied: when no other check fails, the test stays. Without a second
  model family there is no bulk removal.

## Suppression policy

Fix the code or configuration when the rule found a real issue. When rules conflict or a
tool reports a false positive, show the exact diagnostic and affected scope. Use the
narrowest effective suppression through a single mechanism. Record the rule, rationale,
evidence, and review decision in the PR. Keep a durable reason near the suppression or in
its owning configuration. State the condition that permits removal and remove the
suppression once that condition holds.

Slopwatch checks its own patterns and baseline; the compiler and analyzers check the
diagnostics enabled for each path. Review enforces the rest of the rubric and the
scope and reason of each suppression. There is no separate suppression ledger test.

Changes that skip or weaken tests, lower a repository requirement, or alter publication
trust follow the [approval rules](../../AGENTS.md#autonomy-and-approval). For a temporary
workaround, apply the [deviation rules](workflow.md#handle-deviations).

## Apply the rubric to the diff

Read the complete diff, including deletions, project metadata, CI conditions, and prose.
Run the scanner where called for by the [quality gates](quality-gates.md#run-slopwatch-for-code-changes)
and inspect its findings. Check the rubric directly for failures a scanner cannot detect,
including missing evidence and a rule defined in two places. Report each finding at the
affected file and line, explain its impact, and request the smallest correction that proves
the intended behavior. Follow the [findings rule](workflow.md#record-findings) for any
finding left open.
