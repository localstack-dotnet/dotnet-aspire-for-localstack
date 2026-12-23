# Testing style

## 1. A test protects the product

A test protects product behavior or a failure that happened. If nobody can name the defect
that would go unnoticed without it, do not write it.

This rule decides about new tests and about tests added since the last published release.
Tests that shipped in a release stay ([gardening](slop-review.md#gardening)).

Prove every change, but do not keep every proof as a test. A new test stays only when it
catches a real defect that nothing else catches: not the compiler, an analyzer, the recorded
public API and exports, or another test. "No new test" is a valid result when the pull request says
how the change was proven. When a test is needed:

- extend an existing test, or add a case to it, before writing a new one;
- test a behavior at one layer, the cheapest one that shows the defect;
- test what the package alone decides once, when both backends run the same code;
- test what depends on the emulator once per backend, with the real container. The
  [feature table](../feature-table.md) asks for that proof.

The last check for one of these always stays:

- the public API, the TypeScript and Go exports, and the package contents;
- the environment variables and connection strings a workload receives;
- that nothing silently reaches the real cloud;
- secrets and their redaction;
- cancellation and the release of what we start;
- a refusal with a message for the user;
- an upstream detail that a workaround relies on, or a limitation that
  [Upstream Watch](../upstream-watch.md) tracks;
- the only proof of a row in the [feature table](../feature-table.md).

Do not test Aspire, the AWS SDK, or an emulator for their own sake. Do not pin a known
limitation in a new test unless Upstream Watch tracks it: it fails only when behavior improves. Test a test
helper only if it could silently give a wrong result, such as a guard that passes without
checking anything.

### Treat test infrastructure as code

Use TUnit on Microsoft.Testing.Platform. Name a scenario for the consumer behavior it
protects. Derive expected endpoints, identities, errors, and side effects from the contract.
Assert the outcome and include enough context in a failure to identify the resource, backend,
and setting involved.

Review builders, fixtures, and assertions like product code. Use a small inline arrangement
for a one-off case. When setup repeats, share a domain-named builder operation or fixture;
promote a scenario to a named type when it is reused across classes, has substantial setup,
or represents a scenario worth recognizing by name. Fixtures own plumbing and cleanup.
Keep the condition being varied and its expected outcome visible in the test. A model
test builds its own AppHost model without running a playground entry point.

### Test layout

In the owning test project, mirror the subject's feature path and name the class
`<Subject>Tests`. Keep related scenario classes together when one file is no longer easy
to navigate. Keep a suite's `Fixtures/` or `Support/` files near that suite; use
project-level support only when multiple suites share it. Keep tests of a fixture with
that fixture's area. A test spanning several features belongs with the scenario or entry
point it protects, not duplicated in every participating folder.

## 2. Own filesystem state

For logic tests, prefer in-memory input or an existing I/O seam. Use real files when
paths, packaging, report parsing, or on-disk behavior are the contract. Give each test
or intentional fixture scope its own temp directory, use paths relative to that root,
and dispose resources before deleting it. Do not change the checkout, the user's home,
or another test's output. Avoid adding a filesystem abstraction for one local read;
reuse the existing seam when there is one. Repository artifact tests may read
checked-in inputs or independently produced packages without modifying them.

## 3. Keep test data readable

Keep short literals inline when they are the behavior under test. Put bulk JSON, XML,
HTML, or other structured samples in named fixture files, or use a typed builder for
families of related cases. Share stable small values within the suite when they express
one fact. Name fixture files for the behavior or boundary they isolate. Use a valid
baseline plus one changed input for a rejection test; do not hide the change in two
pasted payloads. Derive expected values independently of the implementation.

## 4. Substitute only at a real seam

Construct records, pure classes, and framework objects through their supported
construction paths. Use a small fake, recording adapter, or NSubstitute for an owned
seam or a published dependency contract. Assert meaningful calls when they are part of
the behavior, especially the absence of side effects on rejection. Avoid mocking the
entire interaction graph or reflecting over private state to force a setup. If the
double needs a script of internal steps, simplify the seam rather than creating a
shared base class full of unrelated test conveniences.

## 5. Use TUnit lifecycle and parallelism deliberately

Use one primary test class per file and name each test for the outcome and relevant
condition, such as `Resolve_Should_Use_Explicit_Region_When_Ambient_Region_Differs`.
Await TUnit assertions. Use a constructor or TUnit's test-scoped hooks for setup,
and dispose owned state at the matching scope. Share immutable data or an explicitly
owned fixture whose lifetime and concurrency are clear.
Keep test instances independent. Use TUnit parallel constraints only for resources that
really need them: a constraint in one test host does not serialize other target
frameworks or processes. Prefer independent resources over a shared lock. Use the
[runner instructions](../../AGENTS.md#quality-gates) and check the executed case totals.

## 6. Own and isolate live infrastructure

- Start a real AppHost or a minimal application graph for lifecycle, networking, and
  provisioning. A project reference, model snapshot, or image receipt alone does not
  prove behavior. A test fixture owns its process or container, configuration, temp
  state, unique resource names, and endpoint selection. It disposes what it starts
  even when startup, an assertion, or cancellation fails.
- Bind to local endpoints, use dynamically allocated ports where supported, and pass
  controlled settings at the point of launch. Prevent ambient credentials, proxies
  and configuration from selecting a developer resource or real cloud endpoint.
  Keep activation tokens inside the authorized runtime route; tests can inject a
  competing sentinel where precedence is the subject. If a fixture must change
  process-wide state, scope it, prevent conflicting tests from overlapping, and
  restore it in teardown.
- The event decides the result, never the clock. Wait for observable readiness and outcomes.
  Give each wait a hang guard that only a hang reaches; it decides nothing.
  If elapsed time is the behavior under test, drive it through a clock the test owns.
  A helper's deadline stays above the bound it wraps, so the named failure is the one reported.
  Capture diagnostics on failure. When a selected live case lacks a prerequisite,
  report an actionable failure or missing evidence; never count it as verified.

### Share scenarios across supported backends

Run the shared contract scenarios on each supported backend, including LocalStack and
Floci. Keep backend-specific capabilities, configuration, and
assertions in dedicated cases. Scope each exception to the particular expected behavior.
LocalStack current and legacy are runtime profiles of one backend. The checked-in
[runtime validation](quality-gates.md#run-the-current-and-legacy-pair) covers
that pair. Floci and composition coverage are delivery requirements for the corresponding
support work.

Cover both success and concrete failure paths where relevant to a scenario:

| Behavior | Evidence to capture |
| --- | --- |
| Identity | Observe the identity used by provisioning, asset upload, and workloads as applicable. Supply a competing ambient identity and prove the intended client still uses the configured local identity. |
| Region and network | Check precedence with distinct region values. Exercise host and container consumers with dynamically allocated ports and assert that each reaches its designated endpoint. |
| Gating | Test enabled, disabled, missing or invalid required settings, and run versus publish where applicable. Assert the promised failure point or no-op, including absence of side effects. |
| Isolation | Use distinct resource names and settings within one graph. Assert each workload reaches its intended resource and another resource or unreferenced workload keeps its own settings. |
| Secrets | Use a test sentinel and verify the intended binding while checking unrelated environments, manifests, logs, and published reports for leakage. Keep real activation credentials in the trusted route. |
| Cancellation | Cancel while readiness, provisioning, or a deferred binding is pending. Bound the wait and verify termination, cleanup, and the reported outcome. |

### Prove the composition matrix

The composition design must enumerate allowed and forbidden combinations before tests assign
expected outcomes. Include mixed AWS local tools and a cloud emulator, and coexistence of
AWS and Azure emulators in one AppHost. Record the selected combinations in the design and
document supported behavior when it ships. See [documentation ownership](documentation.md).

- Test a combination when it can show a defect that no other test catches. Name that defect. Do not start every allowed combination,
  and do not repeat a rejection for each pair that the same rule refuses.
- A test of an allowed combination starts the AppHost and exercises both sides. Check routing, identities, and isolation at the
  actual callers, including any ordering or readiness guarantee the design makes.
- A test of a forbidden combination asserts the actionable rejection before the application starts, and that no provisioning
  attempt or cloud call occurred.
- Keep network access local for both.

Check the executed totals and identities for the selected frameworks, runtime profiles, and
backend cases. A skip or an empty run leaves that case unverified. See
[quality gates](quality-gates.md#choose-checks-for-the-diff).

The runtime suite rejects a skipped result, so every case in it must run where that suite runs.
A process check for another operating system that needs no emulator belongs in the unit suite,
which runs on every supported operating system.

## 7. Never accept false evidence

- No test that repeats, one key or one argument at a time, what an exact comparison
  already checks.
- No bulk inline fixture dumps, expected values harvested from the code under test,
  or assertions that only report `false` when the actual value would explain the failure.
- No test that depends on another test's state, a developer's environment, fixed sleeps
  for readiness, or a live cloud account.
- No retry, quarantine, skip, or larger timeout just to make a flaky test green. Find the
  race or the wrong wait. Record a red result before you run it again. An intentional coverage
  change follows the [root approval rules](../../AGENTS.md#autonomy-and-approval).
- No assertion on private implementation shape, upstream internals, or framework behavior
  unless it is evidence for our own contract. Do not auto-accept snapshots or treat a
  present resource, successful exit, or non-empty payload as proof of a particular outcome.

## 8. Show that a test detects the wrong behavior

This is how you prove a change. The proof belongs in the pull request; only a test that
section 1 justifies stays in the repository.

For a critical rule that changes, run a named test against the pre-fix implementation
or a small intentional mutation, then against the real change. Alter the behavior
the assertion is meant to detect, such as reversing configuration precedence or
allowing provisioning after rejection, not an unrelated setup step. Characterization
tests can use the same technique to show that the behavior they preserve matters.

A proof counts only when:

1. the mutation is made in an isolated copy, and none of it remains in the diff;
2. the changed code compiles, and every binary the test loads was rebuilt;
3. the named test fails for the asserted reason, on each shipped target the rule affects;
4. the run reports a total above zero, and the unmodified change passes.

Report the case, target frameworks, changed behavior, and exact assertion failure. Review enforces proof
quality; the repository does not require a mutation runner or score.
