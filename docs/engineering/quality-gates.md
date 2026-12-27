# Engineering Quality Gates

Date: 2026-12-26

Canonical quality policy for product code, generated output, repository tooling, tests, analyzers,
performance evidence, and completion claims.

## Assurance posture

The repository is defensive and fail-closed by default. Guard public preconditions and local
representability, assert internal invariants, and fail loudly rather than guess. Do not turn that
posture into a second validator for rules that Aspire, an SDK or the emulator owns.

Assurance intensity follows blast radius:

1. The shipped packages receive the strongest endpoint, identity, credentials, multi-TFM, and
   behavioral evidence, on every backend.
2. Committed generated output is protected by reviewed diffs, the analyzer wall, regeneration,
   public-API locks, and contract tests.
3. Repository tooling internals receive targeted evidence for their actual consumers and known lossy
   seams. Every additional mechanism must name a consumer or a concrete failure it prevents.

The testing posture is deliberately strict: observation-based gates, deterministic tests, fakes only
for published contracts, TUnit on Microsoft.Testing.Platform, a real AppHost and a real emulator
where they are the product, and three operating systems. A flaky test is fixed at its root cause. It
is never retried, given a wider bound, or quarantined.

## Analyzer policy

The analyzer wall is fail-closed and final. Build owns compiler, SDK CA, third-party analyzer,
source-generator, and build-enforceable IDE diagnostics; the warning-level style formatter owns
Roslyn rules classified `EnforceOnBuild.Never` plus deterministic import organization. Do not
relitigate or broadly weaken either side to make a change pass. Redundant rules are deliberate where
their coverage differs or supplies defense in depth. When a rule misfires on valid code, use a
narrowly scoped per-rule arbitration comment that names the winning rule or contract; never roll
back the policy globally. `.editorconfig` contains the established pattern. A suppression of any
kind follows the suppression policy in `slop-review.md`.

- A rule that cannot fire here but still costs build time is switched off compilation-wide in the
  repository-root `.globalconfig`, with the same winner-naming reason and a removal trigger. A
  file-scoped `.editorconfig` severity hides the diagnostic, but the analyzer still runs: Roslyn
  skips an analyzer only when all its diagnostics are off for the whole compilation.
- `LangVersion` and `AnalysisLevel` in `Directory.Build.props` are deliberate numeric pins, so a new
  SDK does not bring its new rules along. Never replace either with `latest`; raise it in a change
  of its own.
- `GenerateDocumentationFile=true` is load-bearing because CLI builds do not report IDE0005
  consistently without it.
- Analyzer package currency is manual. Since SDK 9, the build does not warn reliably when the pinned
  NetAnalyzers package falls behind the SDK; deliberate analyzer-package updates own that comparison
  explicitly.
- Repository-wide analyzer packages inherit into every project, and global warning escalation has no
  `WarningsNotAsErrors` escape. The few project `NoWarn` rows apply equally to build and format, so
  build mechanically owns enabled warning/error diagnostics from every third-party analyzer.
- MSBuild task warnings escalate too (`MSBuildTreatWarningsAsErrors`): `TreatWarningsAsErrors`
  reaches only the compiler, so a warning a target or task raises, such as SourceLink's missing
  commit, would otherwise pass.
- Product code and tools use `ConfigureAwait(false)`, triple-enforced by CA2007, MA0004, and
  VSTHRD111. Tests are exempt from all three rules.
- `CA1502` attributes local functions declared in top-level statements to the compiler-generated
  `Main`, so a top-level `Program.cs` accumulates every mode's dispatch complexity onto one method.
  Split the dispatch into a named class instead of arbitrating the rule.

## Completion gate

"Builds" and "works" are different claims. A pull request is ready when the CI it triggers is green:
its jobs run every step of the full gate (What CI runs, below). The change is complete when the run
of its merge commit is green too. Which changes skip those jobs, and what a merge requires, are in
`workflow.md`.

Before a pull request opens, run the local check from the repository root. It catches failures
before they cost a CI run. A current handoff may add scope-specific checks but cannot weaken it.

1. The static steps: slopwatch, both format passes and the Release build, the repository checks, the
   package checks, and the clone gate, in the order below.
2. All unit tests.
3. The container suites that the change needs (Choose checks for the diff, below).

```sh
dotnet tools/localstack-tool.cs -- check-source
dotnet restore
dotnet format whitespace --verify-no-changes --no-restore
dotnet format style --verify-no-changes --no-restore --severity warn
dotnet build --configuration Release --no-restore
dotnet tools/localstack-tool.cs -- check-repository
dotnet tools/localstack-tool.cs -- check-export artifacts/gate/export-contract
dotnet tools/localstack-tool.cs -- verify-clones
dotnet tools/localstack-tool.cs -- run-unit artifacts/gate/unit
```

Each output directory must be new or empty.

The full gate runs locally only when a handoff asks for it or a CI failure needs reproducing. Any
local test run, check or gate, runs on an otherwise idle machine: several real-process tests have
wall-clock bounds, and a concurrent build, package install or second gate on the same machine can
turn them red without any change to the code. A red result is recorded before any rerun.

A change limited to Markdown, `LICENSE`, and the files under `.github/` other than build inputs
(workflows, issue and pull request templates) needs no local check (`workflow.md`).

A fresh clone or worktree is prepared once before its first local check or gate.
`dotnet tool restore` makes the repository's local tools, slopwatch among them, available:

```bash
dotnet tool restore
npm ci --prefix tools/jscpd --ignore-scripts
```

The last line installs the clone detector: `verify-clones` runs it.

Then run the container suites that [the diff needs](#choose-checks-for-the-diff). They need Docker, the
[CDK tooling](../../.github/CONTRIBUTING.md#cdk-tooling-and-bootstrap-template), for `run-azure-floci` the Bicep compiler and the
[Azure Functions Core Tools 4](https://github.com/Azure/azure-functions-core-tools), and for the programs in other languages
`python3` with `pip` and `venv` (`python3-venv` on Debian and Ubuntu), version 2 of the AWS CLI, Node.js with `npm`, Go 1.26,
and access to PyPI, the npm registry and the Go module proxy:

```sh
dotnet tools/localstack-tool.cs -- run-azure-floci artifacts/gate/azure-floci
dotnet tools/localstack-tool.cs -- run-azure-localstack artifacts/gate/azure-localstack
dotnet tools/localstack-tool.cs -- run-runtime legacy artifacts/gate/legacy
dotnet tools/localstack-tool.cs -- check-apphosts artifacts/gate/apphosts
```

`run-azure-localstack` and `run-runtime current` need `LOCALSTACK_AUTH_TOKEN` in the environment. LocalStack gives out CI tokens for one product each, so a CI token for AWS does not start the Azure
emulator. In CI the two steps have a token each.

`check-source` compares `catalog/` and the generated files too. This runs that part alone:

```bash
dotnet tools/localstack-tool.cs -- check-catalog
```

Slopwatch excludes upstream checkouts because they are not repository-authored product surface. A
failed, skipped, weakened, or unrun gate must be reported honestly.

Agent sessions also get Slopwatch's verdict while they edit. A Claude Code `PostToolUse` hook in
`.claude/settings.json` and an opencode plugin in `.opencode/plugins/slopwatch-gate.ts` both run the
manifest's Slopwatch in `--hook` mode after each completed edit with the harness's own edit tools (a
file that a shell command changes waits for the next one; opencode has to start in the root of the
repository), and hand its report to the model. That report covers every uncommitted change, so an
earlier violation keeps reappearing until it is fixed. Neither one blocks the edit or replaces the
gate above.

The build is the semantic analyzer wall: compiler diagnostics, build-enforceable IDE rules, SDK CA
rules, third-party analyzers, and source-generator diagnostics run there for every target
compilation. The local gate builds with the wall on. A pull request runs it once, in the lint job's
Linux build; the three OS legs build with `RunAnalyzers=false`. Every OS compiles the same
LF-normalized sources for the same targets. The whitespace pass separately retains UTF-8, LF,
final-newline, trailing-whitespace, and syntax-whitespace enforcement. The warning-level style pass
retains deterministic import organization and every configured Roslyn style error, including rules
classified `EnforceOnBuild.Never`, without rerunning the SDK CA and third-party analyzer set. It
deliberately uses no diagnostic allow-list so future warning/error style rules remain covered
automatically.

Each of the four passes `unit`, `legacy`, `azure-floci` and `azure-localstack` is asserted against
the committed `tests/test-roster.json`: the `verify-test-roster` tool command fails the job unless
every module the roster lists for the pass has a TRX in the pass's results directory that executed
at least one test, with no unexpected or duplicate modules, and with a pass for every `*.Tests`
project. The trusted pair has a validator of its own (`validate-runtime`). The list is deliberately
explicit rather than derived — it cannot shrink together with the coverage it guards — so adding or
removing a test project or a test target framework updates it in the same change.

A test host in which no test finishes for 3 minutes, or 15 minutes in the runtime suite, is taken as
hung. The test platform's hang extension runs in a process of its own. It names the tests that are
still running, ends the host and fails the run. It writes no dump: a dump holds the environment of
the test host, which carries CI credentials, and CI uploads the results.

## Clone gate

Each scope's jscpd run is bounded to 10 minutes and fails the gate naming the scope if exceeded;
cancelling the tool cancels that run.

The detector ignores using directives and three anchored argument-guard lines: the one-field
constructor assignment `_name = name ?? throw new ArgumentNullException(nameof(name));`,
`ArgumentNullException.ThrowIfNull(name);` and `ArgumentException.ThrowIfNullOrWhiteSpace(name);`.
They carry no logic, so a guard prelude alone is never a clone, while a duplicated body around it
still is. jscpd skips an ignore pattern it cannot compile (it rejects backreferences) without
failing, so each pattern needs a test with the pinned detector. We have none yet: until then,
whoever changes a pattern shows in the pull request that it takes effect in a real run. A baseline
entry that matches no clone fails the gate like a new clone does.

The lint job runs `dotnet tools/localstack-tool.cs -- verify-clones`: the pinned jscpd in
`tools/jscpd/`, at a 50-token minimum. Hand-written `src/`, `tools/` and `tests/` are gated against
the committed baselines in `tools/jscpd/`: a clone a baseline does not hold fails the job, and so
does a higher share of duplicated lines in `tools/` or `tests/` than the ceiling in `CloneGate.cs`.
A ceiling is the measurement plus 0.25 points, rounded up to the next 0.5%, and it only ever falls:
a change that removes clones lowers it to that value when it is lower than the current ceiling.
`LocalStackServiceCatalog.cs` is left out: it holds one list for each LocalStack image, and they
look alike because the images do. A failure names each new clone with its two `file:line` ranges.

`verify-clones --update-baseline` rewrites the baselines, mechanically. A pull request whose
baseline gains a fingerprint or a higher count accounts for each gain in its body, the same way a
new suppression is called out. A duplicate that existed before and that the change only moved,
renamed or re-tokened maps to the old fingerprint it replaces, with the fragments' locations before
and after. Any other gain is a new clone: the body names the reason it stays and the change that
will remove it. A shrinking baseline needs no reason. The gate finds copied text, not a copied rule:
when two copies hold one rule, give it one owner.

## Package compatibility

The lint job packs every package with validation on for every code pull request, and the release
workflow's pack is the final check. Cross-asset validation checks compatible target frameworks even
without a baseline. There is no baseline until 17.0.0 is stable. What else holds the packages stands
below (Package and runtime evidence).

## Performance

Performance is a standing concern weighted by artifact. Shipped hot paths target speed and zero
avoidable allocation; tooling also avoids obvious redundant parsing, copying, buffering, and
enumeration. Do not speculate: performance claims are settled by benchmarks with `MemoryDiagnoser`
enabled. The repository has no benchmark project: whoever makes a claim writes the benchmark, and
this section holds for it.

Performance changes carry exact before/after evidence. Intentional contract costs, such as the wait
for the certificate of Floci before a workload starts, are not disguised as optimization
opportunities. A better number never costs a promise to the user.

A claim about allocation quotes exact allocated bytes, not a rounded `KB`. Every `GlobalSetup`
refuses a fixture that does not take the path it claims to measure, such as an AppHost whose
emulator is on and not one whose emulator is off. A cold-start class (its own
`RunStrategy.ColdStart` job, one fresh process per launch) checks its fixture after the measured
call, since setup must not warm the path, and reports first-use time only: BenchmarkDotNet measures
allocation in a later, warm invocation. For a run with `--job short`, its exact allocation columns
are the before/after comparison, and its timings are indicative only — never quoted as evidence.
Before/after runs measure the same operation, path and framework on one machine, and allocation is
the primary comparison. Numbers for a framework come from a run on that framework. Benchmarks run on
the host's own power plan; a host that needs a stable plan for a measurement window sets it itself.

A run with a failed case, or with a case that gave no measurement, is no evidence.

## Rules of this repository

The shared [build properties](../../Directory.Build.props) turn these settings on.
[Central package management](../../Directory.Packages.props) owns the versions of the analyzers: .NET, Visual
Studio Threading, Banned API, Roslynator (including formatting), Sonar, and Meziantou.
[`.editorconfig`](../../.editorconfig) owns rule severity, style, and path overrides. [`.globalconfig`](../../.globalconfig) switches off the few rules that must not run at all. An exception in either file names the
winner: who or what decides there instead of the rule.
[`BannedSymbols.txt`](../../BannedSymbols.txt) supplies the configured banned APIs. The two packages have a second list,
[`BannedSymbols.Clock.txt`](../../BannedSymbols.Clock.txt): a delay, a time limit and a reading of the time take a `TimeProvider` there, so that a test can move it.
A `PeriodicTimer`, the timeout of an `HttpClient` and the wait on the mutex in `CdkBootstrapManager` are not on it.
[Test build properties](../../tests/Directory.Build.props) bring in TUnit and
NSubstitute analyzers through packages. The unit project's
[banned API list](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/BannedSymbols.txt)
also directs AppHost model construction through the isolated test builder.

| Rule area | Mechanical coverage and review responsibility |
| --- | --- |
| Size and shape | `CA1501`, `CA1502`, and `CA1505` flag inheritance depth, complexity, and maintainability. `MA0051` has configured method thresholds; it does not enforce class size or collaborator boundaries. The [repository checks](#repository-checks) limit file size; review enforces the rest. |
| Sealing and static members | `CA1852` and `MA0053` ask for `sealed` on every class without heirs, public ones included. `CA1822` covers private and internal members without instance use. Review enforces the broader sealing rule, deliberate extensibility, and explicit dependencies. |
| Files, namespaces, and formatting | `IDE0130` checks that a namespace follows its folder, and `MA0048` that a file holds one type and has its name. `IDE0055` and the formatting analyzers check the build, and the two `dotnet format` passes of the [completion gate](#completion-gate) check the rest. Review enforces file/type and feature placement, test mirroring, and preservation of shipped namespaces. |
| Validation and state | Nullable analysis, `IDE0044`, and `CA1510`–`CA1513` catch some null, readonly, and guard-helper issues; `CA1062` asks for a guard in the public methods of the packages and the tools. Meziantou's `MA0009` catches regexes missing an explicit timeout in supported forms. Review enforces the actual validation, invariants, tuple and collection shapes, immutability and ownership, and whether a timeout is appropriate. |
| Cancellation and lifetimes | `CA2016`, `CA2213`, and configured threading rules catch some lost tokens, undisposed fields and unsafe task usage. `CA2007`, `MA0004` and `VSTHRD111` require `ConfigureAwait(false)` in `src/` and `tools/`. Review enforces cancellation, observable failures, and end-to-end resource ownership. |
| Tests | TUnit and NSubstitute analyzers check supported framework and substitute usage, such as awaiting assertions or substitutable members; the test runner and runtime validator supply execution evidence. Review enforces naming, layout, hermeticity, filesystem policy, fixture/data quality, and whether assertions would detect the wrong behavior. |

Check the applicable project and path before claiming a diagnostic is enforced.

### Choose checks for the diff

| Change | Evidence to review |
| --- | --- |
| Documentation | Render changed Markdown and validate links and anchors. Prove any changed executable instruction. |
| Model, options, or API | Restore and build affected projects with the repository analyzers. Run the owning contract tests, including the edge cases the change affects. Verify both target frameworks for shipped code. |
| Lifecycle, endpoint, credential, or backend behavior | Run the affected AppHost scenarios with the real local runtime. Use the shared and backend-specific cases described in [testing style](testing-style.md). |
| Project, package, or CI wiring | Review evaluated MSBuild properties and items and exercise the affected entry points. Verify the declared framework set, tool setup, and package outputs when they are part of the change. |

Use the runner and filters in the [root test instructions](../../AGENTS.md#quality-gates).
Read the reported totals and case names as well as the exit code. Record what ran and
which coverage is still missing.

### What CI runs

The [build workflow](../../.github/workflows/ci-cd.yml) runs for every pull request to `master` or `release/**` and for every push to them. When only Markdown files and the root `LICENSE` change, it runs `check-repository` in place of the build and test jobs, and it publishes nothing.

- **Lint** runs the static checks above once, on Linux, and builds with the analyzers. It also packs both packages and runs `verify-consumer` on them.
- **Build & Test** builds without analyzers and runs the unit tests on Windows, Linux and macOS.
  The Linux job also runs the Floci Azure suite and the TypeScript and Go AppHosts.
- **Legacy integration** runs the secret-free legacy profile, one job per target framework.
- **Test report** publishes the results per operating system. For Linux it also checks that the
  legacy suite ran on every target framework.
- **CI result** passes when every job above that the change needs passed. It is the only check that a branch rule needs to require. The trusted pair, the publication and the dependency review stand outside it. When GitHub has no runner for the macOS job, the result passes with a warning,
  and the macOS tests must run on a Mac or in a rerun before the merge. A macOS job that started and did
  not finish fails the result.
- **Trusted current and legacy runtime evidence** runs on trusted revisions only
  ([routes](#trusted-ci-and-publication)).

The automatic preview needs all of them, macOS included. The [manual release workflow](../../.github/workflows/publish-nuget.yml) runs the source check, the build, the unit tests and the trusted pair itself. Its first job stops the release unless "CI result" and "Lint" are green in the newest CI run of the same commit from a push or a manual start. It sends a package to NuGet.org only from `master`, and `pack` refuses a version whose number is not the one of the projects. It prints whether the macOS tests ran, and that stops nothing. The Azure package has no stable version yet, so `pack` refuses one. The secret-free suites and the trusted runtime pair are not
interchangeable. Inspect the evidence of each when the contract calls for it.

The [shared build setup](../../.github/actions/setup-build/action.yml) pins and installs
standalone Bicep on Linux when integration prerequisites are enabled. It adds the
install directory ahead of runner-provided tools on `PATH`, so the secret-free Floci
Azure integration suite exercises the pinned standalone compiler. In the job that runs this suite, it also
installs the pinned Azure Functions Core Tools, about 600 MB to download.

Check the jobs that ran for the actual revision, including any dependency review. A
dependency-review result is not a build or a docs rendering check. Record the revision, commands
or lanes, targets, executed cases, and material omissions in the PR. A failed, skipped, unrun, or
unrelated check is not passing evidence. Review enforces selection and acceptance.

### Repository checks

They are a step of the local check, and CI runs them for a change of only Markdown too:

```sh
dotnet tools/localstack-tool.cs -- check-repository
```

The command reads every file that Git tracks and every new file that is not ignored, builds the two packages,
and prints all findings at once. It needs NuGet, and an error that stops it, such as code that does not
compile, hides the findings. Each finding names the file, the line, and the fix. The committed lists are in
[`RepositoryChecks/`](../../tools/LocalStack.Tools/RepositoryChecks/).

- **File size.** The limit for a C# file is 800 lines. `file-size.txt` lists the files that were longer already, with their exact size, which only falls.
- **Test infrastructure.** `test-infrastructure.txt` holds the ceiling for the lines of C# under `tests/` that
  carry no test of the product: the `TestInfrastructure`, `TestUtilities`, `Fixtures`, and `Support` folders,
  and every other file without a test.
- **Test rules.** The check looks for the usual forms that break three [rules for tests](testing-style.md#rules-of-this-repository): `IsEquivalentTo` without an order, a question about a collection that is asserted as true or false, and a wait or a limit on the real clock. The reviewer holds the rest. `test-rules.txt` holds the number of older places for
  each file and rule. The number has to be exact. A new place with a higher number in the list passes, so the reviewer refuses a number that rises. The tests published in 13.6.0 and the helpers that they call stay on it with their text.
- **Suppression ledger.** `suppressions.txt` lists what lowers, silences, or switches off a diagnostic, by file and rule, in the forms that the check knows: pragmas, attributes, Slopwatch comments and baseline entries, warning lists,
  build switches, generated-code file names and headers, `jscpd:ignore-start`, and severities and rule options of `.editorconfig` and
  `.globalconfig`. Three things hide a suppression and cannot be listed: an `.editorconfig` section that is declared twice, one that names a file or a folder and matches none, and a rule that one file suppresses in two ways. A file that suppresses API breaks and an item that removes a package or an
  analyzer are refused. The reviewer looks for what the check cannot see: a form that it does not know, and a copy of code with other names.
- **Comment residue.** A comment carries no plan, task, question, or finding code and no document path. A link
  to upstream source is allowed. A test name carries no such code.
- **Feature table.** Each row of the [feature table](../feature-table.md) has a valid state for every backend,
  each note is defined and used, a `Proven` backend names its proof, and each named test exists.
- **Switched-off tests.** No test and no row carries `[Skip]`, `[Explicit]`, or `Skip = "..."`, and no method under
  `tests/` calls `Skip.Test` without a condition. The check accepts `Skip.Test` inside an `if`. The rule in [testing style](testing-style.md#7-anti-patterns-never) asks for a condition of the operating system, and the reviewer sees whether it is one.
- **Runtime tests.** `common_runtime_tests.json` names every test of the AWS integration project and no other. Its rows and
  its scenario groups are checked by a complete run only.
- **Documentation examples.** Every `csharp` fence compiles against the packages as they are now, except in the
  changelog and in `.github/`. `<!-- snippet: fragment -->` on the line above keeps a deliberate fragment out; use it only where no complete form exists.
  `<!-- snippet: 13.x -->` does the same for an old example, in the upgrade guide only.

#### Move a committed list

The lists are there to shrink. When a listed file gets shorter, a suppression goes, or an entry matches nothing any more, the check fails until the list says so; its message gives the new line. The ceiling for test infrastructure has to follow when the lines fall more than 100 below it. Raising a file
size and adding a suppression are the maintainer's decisions
([approval rules](../../AGENTS.md#autonomy-and-approval)). A pull request that raises the test infrastructure
ceiling gives the reason.

An example may use the names that [`SnippetCompiler`](../../tools/LocalStack.Tools/RepositoryChecks/Snippets/SnippetCompiler.cs)
declares, such as `builder` and `localStack`, and the packages that
[`LocalStack.Snippets`](../../tools/LocalStack.Snippets/LocalStack.Snippets.csproj) references.

### Verify the pinned AWS service catalog

Run the offline catalog check directly without network access:

```sh
dotnet tools/localstack-tool.cs -- check-catalog
```

`check-catalog` verifies `catalog/catalog.lock.json` against `catalog/ledger.json`, verifies the
vendored Floci visibility chain (`catalog/sources/sources.lock.json` and `catalog/snapshots/floci.json`),
verifies that `catalog/localstack-current.binding.json` matches the default image's registry, name,
and tag, that its hashed health capture reports that same tag as its `version`, and that the capture matches the Ledger's `localstack-current` coverage
revision using the Ledger's rule (at least one coverage key, no unexpected keys other than `pinpoint`; the names of
other clouds and of app emulators, which the image reports too, do not count),
checks schema compatibility, and confirms that the generated files
(`AwsEmulatorService.cs`, `LocalStackServiceCatalog.cs`, and `FlociServiceCatalog.cs`) match fresh
offline generation byte-for-byte. Maintainers refresh the pinned ledger tag over the network with
`dotnet tools/localstack-tool.cs -- update-catalog <tag> [<expected-commit>]`, which peels annotated
tags, verifies `SHA256SUMS` against the commit-addressed blob, validates everything and compares the enum with the
previous pin, and only then writes the first file.

#### Re-binding the current LocalStack image

Repeat this step when the pinned current image's registry, name, or tag changes, or when a Ledger
update changes the `localstack-current` coverage revision. `check-catalog` rejects a stale binding.
`LocalStackContainerTests.Current_Image_Tag_Matches_The_Bound_Service_Catalog` also detects a tag
change without regeneration.

1. **Prerequisites:** Docker and an ambient `LOCALSTACK_AUTH_TOKEN` to start the licensed pinned
   `docker.io/localstack/localstack:<tag>` image (pass `-e LOCALSTACK_AUTH_TOKEN` by name only;
   never print, log, or commit the token).
2. **Capture:** start the exact pinned image, wait for `/_localstack/init/ready`
   (`completed: true`), capture the raw bytes of `GET /_localstack/health`, verify the capture contains
   no license, account, or token material, and save it byte-for-byte to
   `catalog/captures/localstack-current-<tag>-health.json`.
3. **Update the binding and regenerate:** update `catalog/localstack-current.binding.json` with the new
   `imageRegistry`, `imageName`, `imageTag`, `coverageRevision` (matching `ledger.json` and
   `sources/sources.lock.json`), `captureFile`, `captureSha256`, and `capturedAt` (`YYYY-MM-DD`).
   Run `update-catalog` with the Ledger release tag for that revision (reuse the pinned Ledger tag
   if only the image changed). This regenerates `LocalStackServiceCatalog.cs`, including
   `CurrentImageTag`. One test name in `.github/scripts/common_runtime_tests.json` contains the tag; change it there
   too. Run `check-catalog`, the unit test suite and `run-runtime current`.

The capture qualifies the mapping against the exact image using the license available for that
run. It can omit coverage keys. A reported key, including one listed as Ultimate-only in the
coverage index, does not prove plan entitlement, eager-loading success, or operation support.

### Verify compatibility claims

For compatibility-sensitive claims, check the pinned upstream source and reproduce the
consumer behavior at the advertised boundary. Support a public claim with evidence for
the frameworks, runtime profiles, and call paths it covers. Follow the
[sources and routing in `AGENTS.md`](../../AGENTS.md#task-routing).

### Package and runtime evidence

Report which route ran. Secret-free PR checks and the authenticated
[runtime pair](#run-the-current-and-legacy-pair) provide different evidence.

- Image receipts compare the image registry, name and tag with the
  [repository-owned pins](../../src/Aspire.Hosting.LocalStack/LocalStack/LocalStackContainerImageTags.cs).
  Runnable scenarios check the image reference in a DCP-backed resource snapshot
  with a container ID. The composition-rejection scenario records the declared
  image because Aspire must reject it before preparing a container. Each scenario on LocalStack records its image
  under a group of its own; a second use of a name fails in the test itself. Whether `common_runtime_tests.json` lists
  exactly the recorded groups is checked only by a complete run, `run-runtime`.
- Validate clean current and legacy runs for each evaluated target framework at the same
  revision and configuration. Use fresh output directories. Inspect executed totals,
  shared case identities, image receipts, and the validator result. Skips, missing
  credentials, and cancelled runs leave acceptance incomplete.
- Verify the actual packed archive from that revision with the independent consumer check.
  For package or framework changes, check asset selection and retained public API behavior
  on both targets. A consumer run against the project reference exercises a different input.
- For new backend or composition support, provide the executed scenarios required by
  [testing style](testing-style.md). A passing LocalStack pair establishes the LocalStack
  baseline.

**AWS 17.0 acceptance requirement:** Floci AWS tests run alongside legacy LocalStack
on the secret-free PR path. A comparison of the scenarios that the three profiles share is
still missing. Qualify current LocalStack
through trusted runs. Stable requires all three profiles at the candidate revision
on both targets. Compare shared scenario identities and assertions; keep distinct
activation and startup behavior in backend-specific cases. A missing or failing
Floci run blocks stable. A LocalStack image override or Client test cannot replace it.

**17.0 migration gate:** require a [13.x upgrade guide](../UPGRADING.md) with
before/after examples for every removed public API, a key map, changed defaults,
Client dependency guidance and a checklist. Compile the old examples against
their stated baseline and the replacements against the packed candidate. Include
CloudFormation, CDK, Lambda and the Floci alternative. Verify the legacy AppHost
section warns once without applying its values. This breaking release does not
require removed 13.x signatures to keep working.

The complete public API of each package is a reviewed text file:
[AWS](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/Core/PublicApi.approved.txt) and
[Azure](../../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Core/PublicApi.approved.txt).
`PublicApiBaselineTests` compares it with the built assembly on both target frameworks and
prints the difference. For an intended change, copy the received file that the failure
names over the approved file and review the diff. A public API that the accepted
specification does not cover is the maintainer's decision
([approval rules](../../AGENTS.md#autonomy-and-approval)); the approved file only records it. `dotnet pack` also runs package
validation, which rejects an API that one target framework has and a later one lacks.

The [archive check](../../tools/LocalStack.Tools/PackageVerification.cs) verifies the packed
archive: `AllTargetFrameworks` assets, required files, tags and the exact set of dependency IDs, not their versions.
CI runs it for both packages in `check-export`, which packs into a temporary directory and publishes nothing, and on every archive that it
publishes.

The [packed-consumer check](../../tools/LocalStack.Tools/ConsumerVerification.cs) runs the archive check on each of our two packages that lies in the directory. It needs at least one, and refuses two files of the same package. For the Azure package it then builds
[an AppHost](../../tests/compatibility/LocalStack.Aspire.Hosting.Azure.Consumer/Program.cs) on every target framework and does not start it; `check-apphosts` starts
both packages. For the AWS package it builds the
[17.0 consumer fixture](../../tests/compatibility/LocalStack.Consumer/Program.cs) against the
packed candidate with the fixture's own SDK and C# version, checks the resolved assemblies
in `project.assets.json` and the output directory, and runs the consumer against a running
legacy emulator for config- and option-disabled handles, native container APIs,
`WithAwsConnectionStyle` overrides, and an SQS create/send/receive round trip
(`ROUNDTRIP_OK` and `ABI_OK`); its package-checksum and missing-assembly negative controls
must fail. The fixture also declares a typed service requirement (`AwsEmulatorService.Sqs`).
There is no
binary baseline until 17.0.0 is stable, so no check runs a caller compiled against an
earlier release. No check sweeps the entire previous-release surface or exercises
both assets at runtime. Review enforces the extra comparisons needed for broader claims.
Do not call a package compatible with a runtime or consumer path that was not exercised.

Run it on local packages with
`dotnet tools/localstack-tool.cs -- pack all 17.0.0-local.0 <new-package-directory>` and
`dotnet tools/localstack-tool.cs -- verify-consumer <package-directory> <new-output-directory>`.

Run `dotnet tools/localstack-tool.cs -- check-export <new-output-directory>` to verify
the packed archives of both packages and their TypeScript and Go API exports.
It compares every type, function and member that Aspire writes for each language with an
[approved text for each package and language](../../tools/LocalStack.Tools/ApprovedExports) and prints the
difference. For an intended change, or after an Aspire upgrade, copy the file that the failure names over the
approved one and review the difference.

Run `dotnet tools/localstack-tool.cs -- check-apphosts <new-output-directory>` to start the
[TypeScript and the Go AppHost](../../tests/compatibility/AppHosts/) with the packed candidate and the Aspire command
line, once with LocalStack and once with Floci. In each run a CloudFormation template creates a queue, and a program has to find it. The Floci run also writes a blob to Floci Azure. It takes about three minutes and needs
Docker, the Bicep compiler, Node.js with `npm`, Go and version 2 of the AWS CLI. Aspire runs these AppHosts on its own server, so the target
framework makes no difference.

Keep failing diagnostics available through the route's report handling. Review the outcome
and the case inventory before signing off. Use [workflow](workflow.md#delivery-and-release)
for the delivery decision and [slop review](slop-review.md#how-review-uses-this) for the diff review.

#### Run the current and legacy pair

A `current` or `legacy` run executes the whole integration project on each framework in `AllTargetFrameworks`:

```sh
dotnet tools/localstack-tool.cs -- run-runtime legacy artifacts/runtime/legacy
dotnet tools/localstack-tool.cs -- run-runtime current artifacts/runtime/current
dotnet tools/localstack-tool.cs -- validate-runtime artifacts/runtime/current artifacts/runtime/legacy
```

- Use new or empty output directories. To look at one framework only, pass it as the last argument to `run-runtime` and `validate-runtime`. Publication always
  uses the full set.
- `current` needs `LOCALSTACK_AUTH_TOKEN` in the environment of the process, never in an argument.
- Before the tests, the tool pulls the LocalStack image of the profile and the Floci image when they are missing. When the registry refuses one, no test runs.
- Each run writes `profile-run.json` with the revision, whether the source was clean, and the hashes of its results. `validate-runtime` accepts a pair only when
  both runs passed completely, on the same clean revision and configuration, with the same tests, and with files that match the hashes. The hashes prove that one
  folder is consistent. They do not prove who wrote it.
- A canceled run and a run with local changes never count as evidence for a release. A `current` run without a token does not start; a `legacy` run needs none.
- With a token, every report is masked and then checked for the token before it leaves the private folder of the run. If the tool cannot read a report safely, the
  run fails.

#### Trusted CI and publication

The CI and dependency review workflows cover PRs targeting `master` and `release/**`.
The CI build, unit tests and legacy integration suite
run without a LocalStack CI token. The trusted pair runs in the
reusable workflow `.github/workflows/runtime-pair.yml`, in the `localstack-current`
GitHub environment. A release of the AWS package alone skips the Azure suite. The calling workflows pass two LocalStack CI tokens to the reusable workflow, one for each product:

| Secret | Name in the reusable workflow | The only step that gets it, as `LOCALSTACK_AUTH_TOKEN` |
| --- | --- | --- |
| `LOCALSTACK_AUTH_TOKEN` of the organization, for AWS | `LOCALSTACK_CI_AUTH_TOKEN` | `run-runtime current` |
| `LOCALSTACK_AZURE_AUTH_TOKEN` of the repository, for Azure | `LOCALSTACK_CI_AZURE_AUTH_TOKEN` | `run-azure-localstack`; without the secret it fails and names it |

Both kinds of token are made in the LocalStack account, in the section of their product. The log of the emulator shows which one is in use: `activated new license <id>:preview` is a token with the
Azure emulator. With `<id>:freemium`, which our token for AWS activates, every Azure request ends with `The Azure emulator is not part of your LocalStack license.`

The workflow never uses a
developer's personal token or a fork PR checkout. It runs on canonical pushes to `master` or a `release/**` branch,
and on a manual run of the CI workflow or of `publish-nuget.yml` in the canonical
repository whose `trusted_revision` input equals the selected ref's SHA. A SHA
mismatch skips the pair and publication. Every publication path
needs the passing pair for the same SHA, plus a `verify-consumer` pass on the packed
archive:

- the CI workflow's continuous deployment;
- the manual `publish-nuget.yml` workflow, for the package that you choose there, or for both under one version. It needs a green "CI result"
  and a green "Lint" in the newest CI run of the same commit, from a push or a manual start. A push that changes only Markdown does not build the packages, so start a run by hand before you release such a commit.

The trust decision is the owner's: a manual run names the exact SHA, and master
receives only what the owner merges. The environment's protection rules are not an
additional approval gate.

The CI tokens are secrets of the organization and of the repository, so every workflow run in this repository can ask for them, except the run of a pull request from a fork or from Dependabot. Our workflows hand them to the steps in the table only. A pull request from a branch of this
repository runs its own edited workflow files and can therefore read them. The model
assumes that only the owner has write access; giving others write access requires
moving the tokens to environment-only secrets first.

Because only the owner has write access, pushes to a canonical `release/**` branch publish a preview of both packages to GitHub Packages after the same-SHA checks pass, except when only Markdown files or the root `LICENSE` change.
To publish a preview manually, run **CI/CD Pipeline** on the release branch
in the canonical repository. Set `trusted_revision` to the full SHA of the reviewed
commit at the selected branch tip and enable `publish_packages`. The build, both
runtime profiles and the packed-consumer check must pass for that revision before CI
pushes both packages as `<VersionPrefix>-preview.N` to GitHub Packages. `VersionPrefix` is the evaluated MSBuild value of the projects, and the run stops when they
differ; `N` is the workflow run number. The list of packages stands in
[`PackageVerification`](../../tools/LocalStack.Tools/PackageVerification.cs) and nowhere else, except for the choice in the manual workflow. Rerunning
the same run reuses the version, and the package push skips duplicates. Pull requests do not publish previews.

The environment and its protection rules are repository settings, and the CI tokens are
secrets; the owner maintains both.

### Watch for newer LocalStack releases

The [weekly image drift workflow](../../.github/workflows/image-drift.yml) reads Docker
Hub's public tag list and fails when a newer date-based release exists. GitHub runs it from
the default branch only.
It requires HTTP 200 on every page and ignores aliases, prereleases and architecture
suffixes. The workflow has read-only repository permissions and does not change the
pin or qualify the new image.
Run the same check locally with:

```sh
dotnet tools/localstack-tool.cs -- check-image-drift
```

### Keep integration tests off real AWS

A test run never needs real AWS, and the AWS hosting integration can reach for it on its
own: it validates a visible AWS profile against the real STS endpoint when AWS
provisioning or a Lambda function is registered
([Upstream Watch](../upstream-watch.md#live-the-aws-hosting-integration-validates-a-visible-aws-profile-against-real-sts)).
A developer's own `~/.aws` files must stay invisible to every test run.

- **Session.** [`ShellEnvironment`](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/TestUtilities/ShellEnvironment.cs)
  runs in all four test projects before the first test. It drops every variable that begins with `AWS_`, `AZURE_`, `ARM_`,
  `OTEL_` or `LOCALSTACK_`, except the token and the `LOCALSTACK_TEST_` settings of a run. It then
  points `AWS_SHARED_CREDENTIALS_FILE` and `AWS_CONFIG_FILE` at an empty file, and `AZURE_CONFIG_DIR` at an empty folder, in a
  directory that the test session owns, and keeps requests to this machine away from a proxy. It also selects the credentials file through
  `AWSConfigs.AWSProfilesLocation` and turns off the SDK's legacy persistence store, an
  encrypted store that only Windows fills. It runs
  before the first test, because the SDK keeps the locations it reads first. The after-hook deletes the directory.
- **Runtime command.** `run-runtime` starts the test process with both variables pointing
  at an empty file in the run's own scratch directory, after it removes every inherited
  `AWS_*` variable. Nothing before the session hook sees a developer profile either.
- **Guard.** [`ShellEnvironmentTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/ShellEnvironmentTests.cs)
  fail when either variable is unset, names a non-empty file or names another file than the
  session's own, when the SDK's profiles location is another file, or when the
  SDK lists any profile. The messages name the variable and the defect and never print a
  path. `RuntimeToolingTests` pins the runtime command's side.
- **Scenarios that need a profile**, such as the connection-style scenarios under the
  ambient identity, replace both variables for their own duration and restore the
  session's files afterwards. They never register AWS provisioning or a Lambda function
  while they do.

#### Stop traffic that leaves for another host

The empty profile files close one known path to AWS. The in-process guard checks
AWS SDK requests before they leave the process.

- **In-process guard.**
  [`EmulatorEgressGuard`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/EmulatorEgressGuard.cs)
  sits in the pipeline of every AWS SDK client that the test process creates, directly
  before the SDK's HTTP handler, whether a test or the AppHost builds the client. A
  direct request needs loopback or a registered emulator endpoint. An SDK proxy or
  a .NET default proxy used for that request must itself be a registered emulator.
  The guard pins the default proxy once per SDK client configuration, even when clients
  share it. The SDK caches its transport, so changing the proxy requires a new SDK client.
  Registrations cover a scheme, host and effective port and last until their fixture or
  session releases them. Host consumer checks compare their settings with the AppHost's
  allocated emulator endpoint before creating an SDK client. The guard refuses unknown
  custom transports. Its own tests explicitly admit offline stubs. The SDK transport
  runs with automatic redirects disabled, so it cannot follow a redirect below the
  guard. A blocked request throws `EgressBlockedException` before any network I/O
  and identifies the client, operation and host without including credentials. The
  test assembly installs the guard in a module initializer.
  The probe workload links and installs its own copy of the guard first in its `Program.cs`.
  Guard coverage is limited to AWS SDK clients in the test process and the probe workload:
  other processes, such as projects the orchestrator starts and functions in the Lambda
  Test Tool, are not guarded and rely on auto-wiring and empty profile files.
  [`EmulatorEgressGuardTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/EmulatorEgressGuardTests.cs)
  and [`ProbeEgressGuardTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/ProbeEgressGuardTests.cs)
  decide with stub transports and loopback servers only, so a missing guard fails them
  without a packet leaving the machine. Code that catches the exception hides it: the AWS
  integration's profile validation does. The empty profile files therefore stop that
  call from being attempted, and the guard stops it from leaving if they fail.
