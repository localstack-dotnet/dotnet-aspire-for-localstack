# Testing Style — authoring tests

Date: 2026-12-26

Binding authorship style for every test in this repository. `quality-gates.md` owns the current
assurance posture and completion gates; operational build-out state belongs in the roadmap. This
document governs how tests are written inside that architecture and applies `coding-style.md` to
test code - test infrastructure is code and follows every rule there. For the statics rule, an
AppHost, client, emulator fixture or other seam that a test helper receives as an argument counts as
an injected seam.

## 1. A test protects the product

A test protects product behaviour or a failure that happened. If nobody can name what would break
unnoticed without it, do not write it, and delete it where it exists. The maintainer decided that a
test from a published release stays (`slop-review.md`, Published tests stay).

Prove every change, but do not keep every proof as a test. A new test stays only when it catches a
real defect that nothing else catches: not the compiler, an analyzer, a guard, an approved snapshot
or another test. "No new test" is a valid result when the pull request says how the change was
proven. When a test is needed:

- extend an existing test, or add a case to it, before writing a new one;
- test a behaviour at one layer, the cheapest one that shows the defect.

The last test for a distinct failure in one of these always stays, unless another enforced check shows
the same failure:

- the public API and what a workload receives: environment variables and connection strings;
- secrets;
- process behaviour, cancellation and the release of resources;
- a refusal of the generator, because a build accepts whatever today's generator writes;
- rare data that a consumer can receive, such as an AWS service that an emulator does not list.

Keep a test that alone catches a product regression, whichever folder it lives in. Test a helper
directly only if it can silently give a wrong result, such as a gate that could pass without
checking anything, or has done so before. Otherwise the tests that use the helper fail when it
breaks. `check-repository` caps the lines of test infrastructure. A pull request that raises the
ceiling gives the reason.

Tests must not persist changes to user or machine environment variables, registry settings,
global tools or user certificates. Keep the existing .NET CLI home. A fresh profile can make
`dotnet` register its tools directory in the Windows user `PATH` even after the directory is
deleted. When a test must isolate a home, set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` in the
final child environment and test the value there. A parent setting does not survive a child
environment rebuilt from an allowlist.

Test setup is designed, reviewed, and refactored like product code — never accumulated
as copy-paste arrange blocks. The canonical shape is a scenario, context, and builder,
sized to need:

- **Inline scenarios are the default for small, one-off variations.** The shared scenario mechanism
  owns assembly (the environment, the AppHost builder and the context); the test supplies only a
  domain-aware builder action. A one-line variation does not earn a class and file:

  ```csharp
  var emulator = builder.AddLocalStack(configure: options => options.WithRegion("eu-central-1"));
  ```

- **Named scenario classes are promoted, not automatic.** A `sealed` scenario class earns
  one-concept/one-file status when at least one of these holds: the same arrangement is
  reused across test classes; setup is non-trivial (roughly more than five fluent
  statements, or an embedded fixture plus additional shaping); or the situation carries
  durable domain/landmark identity used across slices. The promoted shape:

  <!-- snippet: fragment -->
  ```csharp
  [InheritsTests]
  [NotInParallel(TestLocks.Emulators)]
  [ClassDataSource<FlociLambdaFixture>(Shared = SharedType.PerTestSession)]
  public sealed class FlociLambdaFunctionalTests(FlociLambdaFixture fixture) : LambdaFunctionalTests(fixture);
  ```

  (`LambdaFunctionalTests` holds the bodies and the assertions, in
  `tests/Aspire.Hosting.LocalStack.Integration.Tests/Playground/Lambda/`.)
- **Domain-aware fluent builders.** Scenario state is expressed in domain verbs (`ProbeWorkload` has
  `AddProbeProject(name)`, `AddProbeExecutable(name)` and `AddProbeSeederProject(name, address)`),
  not raw file writes scattered through test bodies. Builders follow coding-style rules (sealed, no
  tuple returns, no concrete-collection parameters); where they live follows the test layout below.
- **Grow on demand.** The scenario mechanism, context, and builder are the pattern; named scenarios,
  test hosts, and builder vocabulary grow only when a promotion/reuse signal fires. No speculative
  infrastructure, and no infrastructure duplication either. Class promotion follows the rule above
  rather than file-count convention.

### Test layout

- A test mirrors its subject's source path with every `Internal` segment dropped:
  `Aws/Cdk/CdkBootstrapManager.cs` is tested in `Aws/Cdk/CdkBootstrapManagerTests.cs`. Test
  namespaces follow test folders, so a test folder named like a BCL type shadows it there: tests
  under `Environment/` would have to qualify `System.Environment`. Two source types never project
  onto one test path.
- A helper or fixture used by one slice lives in that slice's `Support/` or `Fixtures/`. Helpers and
  fixtures used by several slices stay in the test project's root `TestUtilities/` or
  `TestInfrastructure/`. Files another test project links are compiled through explicit links. There
  is no separate test-support project.
- Where a test helper earns its own test (above), the mirror rule applies: `TestInfrastructure/X.cs`
  is tested in `TestInfrastructure/XTests.cs`. A subject with several test files keeps those files
  beside the subject.

## 2. Filesystem rule

**Testably supplies the repository's only filesystem double** through the shared
`System.IO.Abstractions.IFileSystem` contract (the independent TestableIO analyzer refuses `File`,
`Directory` and `FileInfo` in the tools and in the project that tests them; `Path` touches no file
and stays):

- Tests of the tools: `Testably.Abstractions.Testing.MockFileSystem`, which the test hands to the
  command.
- Three subjects stay on the disk: the classes that start the runtime test runs and read their
  reports (`RuntimeRunner`, `RuntimeEvidence`, `ReportRedaction`, `ProcessRunner`) with their tests;
  `ToolCommandTests`, which runs whole commands; and the tests of the packages, which are about real
  profiles, programs and paths. A test that writes there uses a temporary directory of its own,
  which it removes. `.editorconfig` names each file and folder. A catalog test may read the
  committed files.
- Raw `System.IO` appears in the tools and in their tests at no other place, and no second
  filesystem fake is ever introduced — one canonical fake per repository. Fault injection decorates
  that fake: an NSubstitute `IFileSystem` that delegates to the Testably double and fails the chosen
  calls is the same fake with a failure, not a second one.
- Shipped code carries no filesystem-abstraction dependency: a new file access sits behind an
  internal seam of its own. The places that do not are named in `coding-style.md`.

## 3. Test data policy — no inline dumps

**Raw JSON/XML/string-literal dumps pasted inline in test methods are forbidden.** A
test body states *intent*; the data it runs on lives in one of three sanctioned homes:

1. **Embedded fixture files** — in the `Fixtures/` folder of the slice that uses them, or the test
   project's root `Fixtures/` when several slices share them, loaded through a resource-loader
   helper by name. The default for wire-shaped data: one small file per quirk, named for the
   construct it isolates, reviewable on its own.
2. **Typed builders** — for variation families where files would multiply: red tests composing a
   valid base plus exactly one offending construct through the builder. The variation reads as a
   domain statement in the test body, not as a diff between two pasted strings.
3. **Named constants** — small values. A value that one test class uses is a `private const` or
   `private static readonly` field of that class. A value that several files use, or a family of
   related values, lives in a static `<Domain>Data` class. A field in either place may hold a small
   JSON wire body: one top-level JSON value whose text sits on one source line within the 180-column
   limit. Nesting is allowed, as is composition from the class's own constants on that line; the
   declaration may wrap after `=`. A body spanning several source lines or a wider line goes through
   1 or 2. A fragment that is not a complete JSON value stays only while something uses it.

A short literal is acceptable only when the literal *is* the subject under test (a service id in a
catalog test, or the C# or Markdown source that a tool test reads). Structured data beyond the
boundary in item 3 goes through 1 or 2.

A response of an emulator proves what that emulator does, not what the cloud promises. Real observed
requests and responses are promoted into the fixtures when available. Documentation states the
observed fixture count rather than projecting completeness onto it.

## 4. Fakes and mocks

- **Substitute at seams only** (NSubstitute over interfaces). Records, options, and pure classes are
  constructed, never mocked.
- **Never hand-build types you do not own** where a published contract can be exercised instead: a
  resource comes from Aspire's own builder method, and a client configuration from the SDK's own
  constructor or factory. This is the authorship side of the fakes-only-for-published-contracts
  posture (`quality-gates.md`).
- **No giant shared `TestBase`.** Shared behavior lives in scenario bases and small
  single-responsibility helpers; a base class accumulating unrelated conveniences is split like any
  other class (§1 red flags apply to test code).
- **If mocking hurts, fix the seam, not the test.** A painful mock setup means the production
  boundary is wrong — redesign the seam instead of layering test helpers over it.

## 5. TUnit mechanics

- Naming: a sentence that says what holds, with underscores between its words, such as
  `A_Program_Without_A_Reference_Loses_The_Login_Of_The_Machine_And_Nothing_Else`. A published test
  keeps its name. Symbol names stay intact as one token (`AddLocalStack`, `NuGet`); every other word
  is underscore-separated and starts with a capital. Test classes are `{Sut}Tests`, one class per
  file; promote a SUT to a folder with per-area test files only when it outgrows comfortable
  navigation.
- TUnit creates a fresh instance per test: setup belongs in the constructor or `[Before(Test)]`; no
  state carried between tests, no shared mutable fields.
- Assertions state intent in the test body — snapshot testing is reserved for its three sealed uses
  (the public API surface lock, the recorded TypeScript and Go exports, and the suppression ledger);
  behavior tests never snapshot.
- Parallel keys and `[NotInParallel]` order tests inside one host only, and their names come from
  `TestLocks`; a published test writes the same name as text. The commands of `tools/` run the hosts
  of one run — one per project and target framework — one after the other; a plain `dotnet test`
  does not. A resource two hosts must not use at once takes a lock that works between processes and
  that the operating system releases with a dead holder. A test whose load a runner cannot carry
  beside another host's timed tests runs in a pass of its own (`quality-gates.md`): the suites that
  start containers.
- A test releases every thread, handle, process and container it starts, directly or through a
  fixture.
- A test does not block a thread-pool thread on a release that another pool item must perform; it
  holds the blocking side on a dedicated thread, unless the product itself runs that side on the
  pool.

## 6. Owned emulators are hermetic

A live test runs against an emulator and an AppHost its fixture owns, and they may read nothing the
fixture did not put there. No test, and no developer running `dotnet test`, exports anything to make
that true; the fixture hands the boundary to the process or container it starts.

- **One environment policy.** Before its first test, every test host drops the cloud and emulator
  settings of the shell that started it, and gets empty AWS profile files and an empty Azure CLI
  folder of its own. `ShellEnvironment` does that in one file for all four projects
  ([how](quality-gates.md#keep-integration-tests-off-real-aws)). A variable that can steer a client
  at the developer's account belongs there. A test that changes the environment of its process does
  so for its own duration, prevents conflicting tests from overlapping, and restores it.
- **Machine-wide configuration is switched off.** No variable moves the encrypted profile store of
  the AWS SDK for .NET, which a Windows machine may hold. `ShellEnvironment` switches it off in the
  test process.
- **The host's own environment is scrubbed first.** `ShellEnvironment` does it once per test host. A
  child inherits whatever the fixture does not set, so a test that starts one builds the child's
  environment and names what it passes. It prints no values.
- **A cleanup that can fail stands in a fixture, an `[After]` hook or a `using`,** not in `Dispose`
  or `DisposeAsync` of the test class: TUnit drops an exception from there without a word, and the
  run stays green. A temporary directory that cannot be deleted fails the run.
- **An owned process or container never outlives its fixture.** Teardown ends every one its test
  started and waits for each to be finished before it removes the directories they use. Finished
  means that the process has closed its handles: on Windows the exit code is set before a killed
  process closes its files. Its owner knows its name before the start, so that a start that fails
  halfway leaves nothing behind.
- **The event decides a verdict, never the clock.** A test whose verdict rests on a product bound
  passing, or not passing, runs that bound on a controlled time provider, which moves only when the
  test moves it, and moves it only after the event the verdict rests on. A test that needs the bound
  running first waits for the timer to be created. Every other upper bound in a test is a hang
  guard: it decides no verdict, and only a hang reaches it.
- **A wrapper's deadline stays above the bound it wraps.** When a test helper wraps an operation
  that has its own named bound, the wrapper's deadline stays above that bound, so the named failure
  is the one reported.
- **Fail fast, never skip.** A missing Docker engine, a missing token, or a contaminated environment
  is an instructive error, not a skipped test.
- **Another emulator, the same boundary.** The shared contract scenarios run against each supported
  backend ([how](#share-scenarios-across-supported-backends)).

## 7. Anti-patterns (never)

- Inline data dumps (§3).
- Real file I/O in a unit or contract test, and raw `System.IO` in the tools or their tests, except
  where §2 allows it.
- Count assertions against the service catalog — a count describes one snapshot, and a count test
  turns every legitimate refresh into noise.
- `Skip`, except under a condition of the operating system, when the subject or the program of the
  test exists on that system only. The call names the reason, and `check-repository` refuses a skip
  without a condition. A missing prerequisite is an instructive failure (§6). Where both systems
  have something to show, the test does not skip: it asserts the arm the platform can reach, names
  the branch it took, and both branches assert.
- Retrying, widening a bound for, or quarantining a flaky test. A flaky test is fixed at its root
  cause; a test is deleted only with evidence that its subject is gone, that another test proves the
  same thing, or that it protects nothing §1 names.
- A second filesystem fake, a resurrected retired helper, or infrastructure kept "just in case" —
  deleted code is recoverable from git.
- Testing library internals (Aspire, an SDK, an emulator, TUnit itself, the BCL) — test our rules at
  our boundaries.

## 8. Mutation proofs

A change to a rule about permissions, security, data loss, writes to a user's machine, or about work
that never ends or ends with a wrong or incomplete result carries one mutation proof for each rule
that it changes. Other changes need none. A planted fault that no test notices gets a test only when
the behaviour is promised; otherwise one sentence in the pull request says that it is not.

Invert or remove the rule in product code, show that a named test or other check fails for the
asserted reason, then restore it. A proof counts only when:

1. the slice is committed, or the mutated file holds no other uncommitted edit; the restore is by a
   saved copy or `git checkout HEAD --`, and the diff is byte-identical afterwards;
2. the mutated tree builds, and the record says whether it builds under the full analyzer build or
   only with `RunAnalyzers=false`. A mutant the full build rejects for a semantic diagnostic (dead
   code, a tautology, an unused member, a nullable error) is recorded as unreachable through that
   rule ID, not as a kill. A mutant rejected only for its spelling is re-spelled in an
   analyzer-clean form;
3. every binary the test exercises was rebuilt, including the probe's and the workload's own copies;
4. it fails on every target framework the rule ships on;
5. a test run that prints no total, or a total of 0, is not a result.

Mutation-tool scores are advisory. A tool that compiles mutants without the analyzer wall reports
kills that the real build would reject, so its results are replayed through the full build before
anyone relies on them.

## Rules of this repository

- A contract test of an upstream detail that this repository relies on tests our boundary, not the upstream library.

**The last test for a distinct failure in one of these stays too,** by the rule of §1:

- the TypeScript and Go exports, and the package contents;
- that nothing silently reaches the real cloud, also from a test run;
- compatibility with the previous release;
- a refusal with a message for the user;
- an upstream detail that a workaround relies on, or a limitation that `../upstream-watch.md` tracks;
- the only proof of a row in the feature table.

### How a test is written and run

- A test changes neither the checkout, the home folder nor the output of another test, and does not depend on another test's state.
- **One layer.** Test what the package alone decides once, when both backends run the same code. Test what depends on the
  emulator once per backend, with the real container; the feature table asks for that proof.
- A model test builds its own AppHost model and runs no playground entry point. Keep the condition being varied and its
  expected outcome visible in the test. A test spanning several features belongs with the scenario or entry point it protects.
- Assert a call when it is part of the behaviour, especially the absence of a side effect on rejection.
- **A request of a test never reaches the real cloud.** `EmulatorEgressGuard` stands in the pipeline of every AWS SDK client
  of the AWS container tests and the probe, and rejects a target that is neither loopback nor a registered emulator, unless the SDK sends the request through a proxy that is one. A test that
  breaks the rule in between is a wrong result in the sense of §8.
- **An assertion about a collection says whether the order counts:** `CollectionOrdering.Matching`, or `.Any` when no order is promised. TUnit ignores
  the order by default, so a wrong one would pass.
- **An assertion says more than "false" when it fails.** `Assert.That(list.Contains(x)).IsTrue()` prints only "found False";
  `Assert.That(list).Contains(x)` names the missing item. TUnit prints the whole list only for `IsEmpty`. Where a new run is expensive, the test adds
  it: `.Because($"the list holds {string.Join(", ", list)}")`.
- A limit that only ends a hang comes from `HangGuard.After`. `check-repository` finds the usual forms that break this rule and the two above it; the reviewer holds the rest.
  `test-rules.txt` counts the older places, and the published tests keep theirs.
- A removal with Docker accepts that something is gone already. It may stand in a `finally`: `DockerCli` keeps its failure and reports it after
  the test, beside the failure of the test itself, and the removals after it still run.
- Each class of the two container projects asks Docker before its fixture starts (`DockerCli`). Without an engine its tests end with one error that
  says what to do. The classes in `TestInfrastructure` are not asked.
- The one exception to "exports nothing" in §6 is the LocalStack token, which activates the current image. A test can inject a
  competing sentinel where precedence is the subject.
- Bind to local, dynamically allocated ports. A fixed port is right only when it is the subject.
- The runtime suite rejects a skipped result, so every case in it must run where that suite runs. A process check for another
  operating system that needs no emulator belongs in the unit suite.
- Never: a test that repeats, one key at a time, what an exact comparison already checks; a present resource, a successful
  exit or a non-empty payload taken as proof of a particular outcome.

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
