# Workflow

## Scope and review a change

State the consumer behavior or engineering problem, the proposed boundaries, and the
evidence the PR supplies. Keep unrelated cleanup out of the diff. Update the owner of any
fact the change affects. See [documentation ownership](documentation.md).

For each deleted test, name the test in the PR and identify the removed contract or the
specific surviving coverage. Restore coverage if the contract survives and no assertion
still protects it. Apply the same scrutiny when an assertion changes or a test is skipped.
Follow the [root approval rules](../../AGENTS.md#autonomy-and-approval) for those actions.

Review the full diff against its stated scope and the [slop review rubric](slop-review.md#rubric).
Report findings by severity with file and line references. Explain the impact and the
smallest correction that would address it. Record the disposition of findings left open.

## Handle deviations

Prefer the documented .NET, Aspire, and repository path. If it fails, reproduce the failure
and identify its root cause before proposing a workaround. In the PR, name the guideline
affected, cite the pinned upstream source or issue where applicable, show the failing path
and the evidence for the workaround, and identify the affected scope. State the condition
that ends the deviation, such as a verified upstream fix, and keep that condition near the
workaround or in [Upstream Watch](../upstream-watch.md) for a tracked upstream defect.

A lasting policy change belongs in the owning document and needs the decision required
by [the root approval rules](../../AGENTS.md#autonomy-and-approval). Keep temporary
exceptions local to the affected path.

## Review delivery and release

- **Checks** provide evidence for a revision. Review which routes and cases executed and
  inspect the artifacts required by [quality gates](quality-gates.md).
- **Merge:** A green check run is not acceptance; merge only after the full diff has passed the slop review rubric.
  Follow the repository's authorization and recheck evidence when
  a revision changes. Record unresolved conditions that affect delivery.
- **Delivery** requires evidence for the accepted consumer contract, including any new
  backend and composition cases. Record status in the roadmap under
  [documentation ownership](documentation.md#companion-repositories).
- **Publication** uses the authorized route and evidence for the candidate revision and
  archive. Use declared release conventions and keep trust decisions with the owner.
  The current routes are documented in [configuration](../CONFIGURATION.md#shared-runtime-validation-and-trusted-ci).
