# Testing style

Date: 2026-12-26

Binding authorship style for every test in this repository. [Quality gates](quality-gates.md) owns the
completion gate and the evidence for a release. This page governs how tests are written, and applies
[coding style](coding-style.md) to test code: test infrastructure is code and follows every rule there. For
the statics rule, an AppHost, a client, an emulator fixture, or another seam that a test helper receives as
an argument counts as an injected seam.

## 1. A test protects the product

A test protects product behavior or a failure that happened. If nobody can name what would
break unnoticed without it, do not write it, and delete it where it exists. Tests that shipped in a
published release are the exception: they stay ([gardening](slop-review.md#gardening)).

Prove every change, but do not keep every proof as a test. A new test stays only when it catches a
real defect that nothing else catches: not the compiler, an analyzer, the recorded public API and exports,
or another test. "No new test" is a valid result when the pull request says how the change was proven. When
a test is needed:

- extend an existing test, or add a case to it, before writing a new one;
- test a behavior at one layer, the cheapest one that shows the defect;
- test what the package alone decides once, when both backends run the same code;
- test what depends on the emulator once per backend, with the real container. The
  [feature table](../feature-table.md) asks for that proof.

The last test for a distinct failure in one of these always stays, unless another enforced check shows
the same failure:

- the public API, the TypeScript and Go exports, and the package contents;
- the environment variables and connection strings a workload receives;
- that nothing silently reaches the real cloud, also from a test run;
- compatibility with the previous release;
- secrets and their redaction;
- process behavior, cancellation, and the release of what we start;
- a refusal with a message for the user, and a refusal of the generator, because a build accepts whatever
  the generator writes;
- an upstream detail that a workaround relies on, or a limitation that
  [Upstream Watch](../upstream-watch.md) tracks;
- rare data that a consumer can receive, such as an AWS service that an emulator does not list;
- the only proof of a row in the feature table.

Keep a test that alone catches a product regression, whichever folder it lives in. Test a helper
directly only if it can silently give a wrong result, such as a guard that could pass without
checking anything, or has done so before. Otherwise the tests that use the helper fail when it
breaks. The lines of test infrastructure have a
[ceiling](quality-gates.md#repository-checks).

Tests must not persist changes to user or machine environment variables, registry settings,
global tools, or user certificates. Keep the existing .NET CLI home. A fresh profile can make
`dotnet` register its tools directory in the Windows user `PATH` even after the directory is
deleted. When a test must isolate a home, set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` in the
final child environment and test the value there. A parent setting does not survive a child
environment rebuilt from an allowlist.

### Shape of a test

Test setup is designed, reviewed, and refactored like product code, never accumulated
as copy-paste arrange blocks. The canonical shape is a scenario, context, and builder,
sized to need:

- **Inline scenarios are the default for small, one-off variations.** One helper of the class owns the
  assembly; the test supplies only what differs. A one-line variation does not earn a class and file:

  ```csharp
  var emulator = builder.AddLocalStack(configure: options => options.WithRegion("eu-central-1"));
  ```

- **Named scenario classes are promoted, not automatic.** A scenario class earns
  one-concept, one-file status when at least one of these holds: the same arrangement is
  reused across test classes; setup is non-trivial (roughly more than five
  statements, or an embedded fixture plus additional shaping); or the situation carries
  durable domain identity used across slices.
- **Domain-aware fluent builders.** Scenario state is expressed in domain verbs, not raw file writes or
  annotations scattered through test bodies. Builders follow the coding rules (sealed, no tuple returns, no
  concrete collection parameters); where they live follows the test layout below.
- **Grow on demand.** The scenario mechanism, context, and builder are the pattern; named
  scenarios, test hosts, and builder vocabulary grow only when a promotion or reuse signal
  fires. No speculative infrastructure, and no infrastructure duplication either.

A model test builds its own AppHost model and runs no playground entry point. Keep the condition being varied
and its expected outcome visible in the test.

### Test layout

- A test mirrors its subject's source path with every `Internal` segment dropped:
  `Aws/Cdk/X.cs` is tested in `Aws/Cdk/XTests.cs`. Test namespaces follow test folders, so a test folder
  named like a BCL type shadows it there. Two source files never lead to the same test path. A published test
  stays where it is.
- A helper or fixture used by one slice lives in that slice's `Support/` or `Fixtures/`. Helpers and
  fixtures used by several slices stay in the test project's `TestUtilities/` or `TestInfrastructure/`. A
  file that another test project uses is compiled through an explicit link.
- Where a test helper earns its own test (above), the test stands beside it. A subject with several test
  files keeps those files beside the subject.
- A test spanning several features belongs with the scenario or entry point it protects, not duplicated in
  every participating folder.

## 2. Own filesystem state

The commands in `tools/` reach files through `IFileSystem`. Their tests give them the one fake file system of this
repository, `MockFileSystem` of Testably, and the analyzer of `System.IO.Abstractions` refuses `File`, `Directory` and `FileInfo` in both.
Two subjects stay on the disk: the classes that start the runtime test runs and read their reports (`RuntimeRunner`, `RuntimeEvidence`,
`ReportRedaction`, `ProcessRunner`), and the tests of the packages, which are about real profiles, programs and paths. For every test this holds:

- A logic test touches no file. Prefer in-memory input or an existing seam.
- A test whose contract is a path, a profile file, a started process, a report, or a built package writes
  real files, in a temporary directory of its own that it removes. It uses paths relative to that root and
  disposes resources before deleting it.
- A test changes neither the checkout, the user's home, nor another test's output. A check of repository
  artifacts may read checked-in inputs or independently produced packages.
- No second helper for the same kind of file is ever introduced in a project.
- Shipped code carries no filesystem-abstraction dependency.

## 3. Test data policy: no inline dumps

**Raw JSON, XML, or string-literal dumps pasted inline in test methods are forbidden.** A
test body states *intent*; the data it runs on lives in one of three sanctioned homes:

1. **Fixture files**, in the `Fixtures/` folder of the slice that uses them, or the test
   project's own when several slices share them. The default for wire-shaped data: one small file per quirk,
   named for the construct it isolates, reviewable on its own.
2. **Typed builders**, for variation families where files would multiply: red tests
   composing a valid base plus exactly one offending construct through the builder. The
   variation reads as a domain statement in the test body, not as a diff between two
   pasted strings.
3. **Named constants**, for small values. A value that one test class uses is a `private const` or
   `private static readonly` field of that class. A value that several files use, or a family of related
   values, lives in a static `<Domain>Data` class. A field in either place may hold a small JSON wire body:
   one top-level JSON value whose text sits on one source line within the 180-column limit. Nesting
   is allowed, as is composition from the class's own constants on that line; the declaration may
   wrap after `=`. A body spanning several source lines or a wider line goes through 1 or 2. A fragment
   that is not a complete JSON value stays only while something uses it.

A short literal is acceptable only when the literal *is* the subject under test (a service id in a
catalog test). Structured data beyond the boundary in item 3 goes through 1 or 2. The C# or Markdown source
that a tool test reads is such a subject, and stands in the test as a raw string.

A response of an emulator proves what that emulator does, not what the cloud promises. Real observed requests
and responses are promoted into the fixtures when available. Documentation states the observed count
rather than projecting completeness onto it.

## 4. Fakes and mocks

- **Substitute at seams only** (NSubstitute over interfaces, or a small recording double). Records, options,
  and pure classes are constructed, never mocked.
- **Never hand-build types you do not own** where a published contract can be exercised
  instead: a resource comes from Aspire's own builder method, and a client configuration from the SDK's own
  constructor or factory.
- **No giant shared `TestBase`.** Shared behavior lives in scenario bases and small
  single-responsibility helpers; a base class accumulating unrelated conveniences is
  split like any other class ([coding style](coding-style.md#1-the-central-rule) §1 red flags apply to
  test code).
- **If mocking hurts, fix the seam, not the test.** A painful mock setup means the
  production boundary is wrong: redesign the seam instead of layering test helpers
  over it.
- Assert a call when it is part of the behavior, especially the absence of a side effect on rejection.

## 5. TUnit mechanics

- Naming: `{Symbol}_Should_{Expected_Behavior}[_When_{Condition}]`. Symbol names stay intact as one
  token (`AddLocalStack`, `NuGet`); every other word is underscore-separated and starts with a capital.
  Test classes are `{Subject}Tests`, one class per file; promote a subject to a folder with per-area test
  files only when it outgrows comfortable navigation. The pattern holds for new tests; an existing test keeps
  its name.
- TUnit creates a fresh instance per test: setup belongs in the constructor or
  `[Before(Test)]`; no state carried between tests, no shared mutable fields. Await every assertion.
- An assertion about a collection says whether the order counts: `CollectionOrdering.Matching`, or `.Any` when no order is
  promised. TUnit ignores the order by default, so a wrong one would pass.
- An assertion says more than "false" when it fails. `Assert.That(list.Contains(x)).IsTrue()` prints only "found False"; `Assert.That(list).Contains(x)`
  names the missing item. TUnit prints the whole list only for `IsEmpty`. Where a new run is expensive, the test adds it:
  `.Because($"the list holds {string.Join(", ", list)}")`.
- Assertions state intent in the test body. The recorded public API and exports are the only snapshots;
  behavior tests never snapshot.
- Parallel keys and `[NotInParallel]` order tests inside one host only, and their names come from `TestLocks`. The test hosts of two projects or
  target frameworks can run at the same time. A resource that two of them must not use at once takes a lock that
  works between processes and that the operating system releases with a dead process. Prefer independent resources.
  A test whose load a runner cannot carry beside another host's timed tests runs in a pass of its own.
- A test releases every thread, handle, process, and container it starts, directly or through a fixture.
- A test does not block a thread-pool thread on a release that another pool item must perform; it
  holds the blocking side on a dedicated thread, unless the product itself runs that side on the
  pool.
- A proof that a path leaves no handle behind counts only the kinds that path creates, and compares them
  exactly. A whole-process count is never the measure: it moves with the runtime's own thread churn. A
  wait before the count is for an asynchronous release the path starts and names, and for nothing else.
- Use the [runner instructions](../../AGENTS.md#quality-gates) and check the executed case totals.

## 6. Owned emulators are hermetic

A live test runs against an emulator and an AppHost that its fixture owns, and they may read nothing the
fixture did not put there. No request of a test may reach a real cloud. No test, and no developer running
`dotnet test`, exports anything to make that true; the only exception is the LocalStack token, which
activates the current image.

- **One environment policy.** Before its first test, every test host drops the cloud and emulator settings of the shell that
  started it, and gets empty AWS profile files and an empty Azure CLI folder of its own. `ShellEnvironment` does that in one
  file for all four projects ([how](quality-gates.md#keep-integration-tests-off-real-aws)). A variable that can steer a client
  at the developer's account belongs there. A test that changes the environment of its process does so for its own
  duration, prevents conflicting tests from overlapping, and restores it.
- **A child process gets what the test names.** It inherits whatever is not set, so a test that starts one builds the
  child's environment and names what it passes. It prints names, never values.
- **The boundary is checked, not assumed.** `EmulatorEgressGuard` stands in the pipeline of every AWS SDK
  client of the test process and the probe. Just before the request leaves, it rejects a target that is
  neither loopback nor a registered emulator.
- **Bind to local, dynamically allocated ports.** A fixed port is right only when it is the subject.
- **Activation tokens stay in the authorized runtime route.** A test can inject a competing sentinel where
  precedence is the subject.
- **A cleanup that can fail stands in a fixture, an `[After]` hook, or a `using`,** not in `Dispose` or
  `DisposeAsync` of the test class: TUnit drops an exception from there without a word, and the run stays green. The
  cleanup runs also when startup, an assertion, or cancellation fails.
- **An owned container or process never outlives its fixture.** Teardown ends every one that its test
  started and waits until it is finished. Its owner knows its name before the start, so that a start that
  fails halfway leaves nothing behind. A cleanup accepts that something is gone already, and reports every other failure.
- **The event decides a verdict, never the clock.** A test whose verdict rests on a product bound passing,
  or not passing, runs that bound on a controlled time provider and moves it only after the event the
  verdict rests on. A test that needs the bound running first waits for the timer to be created. Every other upper bound in a test is a hang guard: it decides no verdict, and only a
  hang reaches it. It comes from `HangGuard.After`.
- **A wrapper's deadline stays above the bound it wraps.** When a test helper wraps an operation
  that has its own named bound, the wrapper's deadline stays above that bound, so the named failure
  is the one reported.
- **Fail fast, never skip.** A missing Docker engine, a missing token, or a contaminated environment is an
  instructive error, not a skipped test. The runtime suite rejects a skipped result, so every case in it
  must run where that suite runs. A process check for another operating system that needs no emulator belongs
  in the unit suite, which runs on every supported operating system.

### Share scenarios across supported backends

Run the shared contract scenarios on each supported backend, with the same body and assertions. A
capability that only one backend has gets a test of its own; a common assertion is never relaxed for a
backend. LocalStack current and legacy are runtime profiles of one backend; the
[runtime validation](quality-gates.md#run-the-current-and-legacy-pair) covers that pair.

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

The composition design enumerates allowed and forbidden combinations before tests assign
expected outcomes. Include mixed AWS local tools and a cloud emulator, and coexistence of
AWS and Azure emulators in one AppHost.

- Test a combination when it can show a defect that no other test catches. Name that defect. Do not start
  every allowed combination, and do not repeat a rejection for each pair that the same rule refuses.
- A test of an allowed combination starts the AppHost and exercises both sides. Check routing, identities, and
  isolation at the actual callers, including any ordering or readiness guarantee the design makes.
- A test of a forbidden combination asserts the actionable rejection before the application starts, and that
  no provisioning attempt or cloud call occurred.
- Keep network access local for both.

## 7. Anti-patterns (never)

- Inline data dumps (§3).
- Real file I/O in a logic test (§2).
- Count assertions against the service catalog: a count describes one snapshot, and a
  count test turns every legitimate refresh into noise.
- A test that repeats, one key or one argument at a time, what an exact comparison already checks.
- `Skip`. A missing prerequisite is an instructive failure (§6). A platform-gated leg is not a skip: it
  asserts the arm the platform can reach, names the branch it took, and both branches assert. A published
  test that carries a platform attribute keeps it.
- Retrying, widening a bound for, or quarantining a flaky test. A flaky test is fixed at its root
  cause; a test is deleted only with evidence that its subject is gone, that another test proves
  the same thing, or that it protects nothing §1 names. Record a red result before you run it again.
- A second helper for the same job, a resurrected retired helper, or infrastructure kept "just
  in case": deleted code is recoverable from Git.
- Testing library internals (Aspire, an SDK, an emulator, TUnit, the BCL): test our rules at our
  boundaries. A contract test of an upstream detail that this package relies on is such a boundary.
- A test that depends on another test's state, a developer's environment, a fixed sleep, or a live cloud
  account.
- Treating a present resource, a successful exit, or a non-empty payload as proof of a particular outcome.

## 8. Mutation proofs

A change to a rule about permissions, security, data loss, writes to a user's machine, or about work
that never ends or ends with a wrong or incomplete result carries one mutation proof for each rule
that it changes. A request that could leave the emulator for the real cloud is such a result. Other changes
need none. A planted fault that no test notices gets a test only when the behavior is promised; otherwise one
sentence in the pull request says that it is not.

Invert or remove the rule in product code, show that a named test or other check fails for the
asserted reason, then restore it. A proof counts only when:

1. the slice is committed, or the mutated file holds no other uncommitted edit; the restore is by a
   saved copy or `git checkout HEAD --`, and the diff is byte-identical afterwards;
2. the mutated tree builds, and the record says whether it builds under the full analyzer build or
   only with `RunAnalyzers=false`. A mutant the full build rejects for a semantic diagnostic (dead
   code, a tautology, an unused member, a nullable error) is recorded as unreachable through that
   rule ID, not as a kill. A mutant rejected only for its spelling is re-spelled in an analyzer-clean
   form;
3. every binary the test exercises was rebuilt, including the probe's and the workload's own copies;
4. it fails on every target framework the rule ships on;
5. a test run that prints no total, or a total of 0, is not a result.

Mutation-tool scores are advisory. A tool that compiles mutants without the analyzer wall reports
kills that the real build would reject, so its results are replayed through the full build before
anyone relies on them.
