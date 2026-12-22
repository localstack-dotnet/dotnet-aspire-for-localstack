# Quality gates

## Assurance posture

Reject invalid boundary inputs and surface failures rather than guessing or returning a
valid-looking default. Keep internal assumptions explicit without duplicating validation
owned by a dependency. Match the evidence to the consequence: a tooling change needs a
check at its real consumer; a change that crosses a network, credential, package, or
publication boundary needs proof at that boundary on the affected targets. Review
enforces that the selected checks match the risk and the claim.

## Analyzer policy

The shared [build properties](../../Directory.Build.props) turn on nullable analysis,
the SDK analyzer set and build-enforceable code style, and escalate compiler,
code-analysis and MSBuild warnings. `AnalysisLevel` is a number, so a new
major SDK does not bring its new rules along; raise it in its own change. The project imports bring in .NET
analyzers, Visual Studio Threading, Banned API, Roslynator (including formatting), Sonar,
and Meziantou analyzers;
[central package management](../../Directory.Packages.props) owns their versions.
[`.editorconfig`](../../.editorconfig) owns rule severity, style, and path overrides.
[`BannedSymbols.txt`](../../BannedSymbols.txt) supplies the configured banned APIs.
[Test build properties](../../tests/Directory.Build.props) bring in TUnit and
NSubstitute analyzers through packages. The unit project's
[banned API list](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/BannedSymbols.txt)
also directs AppHost model construction through the isolated test builder.

| Rule area | Mechanical coverage and review responsibility |
| --- | --- |
| Size and shape | `CA1501`, `CA1502`, and `CA1505` flag inheritance depth, complexity, and maintainability. `MA0051` has configured method thresholds; it does not enforce class size or collaborator boundaries. Review enforces both. |
| Sealing and static members | `CA1852` covers eligible internal types; `MA0053` is disabled. `CA1822` covers private and internal members without instance use. Review enforces the broader sealing rule, deliberate extensibility, and explicit dependencies. |
| Files, namespaces, and formatting | `IDE0130` checks namespace placement where enabled. `MA0048` is a suggestion, not a failing one-type-per-file gate. `IDE0055` and the formatting analyzers enforce configured build checks, not a separate full `dotnet format` pass. Review enforces file/type and feature placement, test mirroring, and preservation of shipped namespaces. |
| Validation and state | Nullable analysis, `IDE0044`, and `CA1510`–`CA1513` catch some null, readonly, and guard-helper issues; `CA1062` is a suggestion. Meziantou's `MA0009` catches regexes missing an explicit timeout in supported forms. Review enforces the actual validation, invariants, tuple and collection shapes, immutability and ownership, and whether a timeout is appropriate. |
| Cancellation and lifetimes | `CA2016`, `CA2213`, and configured threading rules catch some lost tokens, undisposed fields and unsafe task usage. `CA2007` is a suggestion and `MA0004` and `VSTHRD111` are disabled; there is no blanket `ConfigureAwait(false)` gate. Review enforces cancellation, observable failures, and end-to-end resource ownership. |
| Tests | TUnit and NSubstitute analyzers check supported framework and substitute usage, such as awaiting assertions or substitutable members; the test runner and runtime validator supply execution evidence. Review enforces naming, layout, hermeticity, filesystem policy, fixture/data quality, and whether assertions would detect the wrong behavior. |

Check the applicable project and path before claiming a diagnostic is enforced. Fix the
cause of a valid diagnostic; handle real conflicts one rule at a time under the
[suppression policy](slop-review.md#suppression-policy).

## Choose checks for the diff

| Change | Evidence to review |
| --- | --- |
| Documentation | Render changed Markdown and validate links and anchors. Prove any changed executable instruction. |
| Model, options, or API | Restore and build affected projects with the repository analyzers. Run the owning contract tests, including the edge cases the change affects. Verify both target frameworks for shipped code. |
| Lifecycle, endpoint, credential, or backend behavior | Run the affected AppHost scenarios with the real local runtime. Use the shared and backend-specific cases described in [testing style](testing-style.md). |
| Project, package, or CI wiring | Review evaluated MSBuild properties and items and exercise the affected entry points. Verify the declared framework set, tool setup, and package outputs when they are part of the change. |

Use the runner and filters in the [root test instructions](../../AGENTS.md#quality-gates).
Read the reported totals and case names as well as the exit code. Record what ran and
which coverage is still missing.

## Complete the applicable gates

Run the local checks chosen above before requesting acceptance. In CI, check the
workflows and jobs that were selected for the actual revision, including any dependency
review. The [build workflow](../../.github/workflows/ci-cd.yml) filters out Markdown-only
changes for ordinary PR builds; a dependency-review result is not a build or a docs
rendering check. For code changes, inspect the build and test jobs and the Linux
source check. The Linux secret-free integration route and the trusted runtime pair are
not interchangeable. Inspect their evidence when the contract calls for it.

The [shared build setup](../../.github/actions/setup-build/action.yml) pins and installs
standalone Bicep on Linux when integration prerequisites are enabled. It adds the
install directory ahead of runner-provided tools on `PATH`, so the secret-free Floci
Azure integration suite exercises the pinned standalone compiler.

Record the revision, commands or lanes, targets, executed cases, and material omissions
in the PR. A failed, skipped, unrun, or unrelated check is not passing evidence.
Review enforces selection and acceptance, including the full diff review in
[workflow](workflow.md#review-delivery-and-release).

## Run Slopwatch for code changes

For changes to code, project files, catalog inputs, or tests, restore the tools from the repository
manifest and run the required scan from the repository root:

```sh
dotnet tool restore
dotnet tools/localstack-tool.cs -- check-source
```

`check-source` runs the manifest-pinned Slopwatch scan followed by the offline catalog verification
(`check-catalog`). Review any findings using the [slop review rubric](slop-review.md#rubric).
The [tool entry point](../../tools/localstack-tool.cs) gives local runs and the CI source
step one command. The reviewed baseline covers Slopwatch findings, not every rule in
the rubric.

## Verify the pinned AWS service catalog

Run the offline catalog check directly without network access:

```sh
dotnet tools/localstack-tool.cs -- check-catalog
```

`check-catalog` verifies `catalog/catalog.lock.json` against `catalog/ledger.json`, verifies the
vendored Floci visibility chain (`catalog/sources/sources.lock.json` and `catalog/snapshots/floci.json`),
verifies that `catalog/localstack-current.binding.json` matches the default image's registry, name,
and tag, that its hashed health capture reports that same tag as its `version`, and that the capture matches the Ledger's `localstack-current` coverage
revision using the Ledger's rule (at least one coverage key, no unexpected keys other than `pinpoint`),
checks schema compatibility, overrides, and enum identity continuity, and confirms that the generated files
(`AwsEmulatorService.g.cs`, `LocalStackServiceCatalog.g.cs`, and `FlociServiceCatalog.g.cs`) match fresh
offline generation byte-for-byte. Maintainers refresh the pinned ledger tag over the network with
`dotnet tools/localstack-tool.cs -- update-catalog <tag> [<expected-commit>]`, which peels annotated
tags, verifies `SHA256SUMS` against the commit-addressed blob, stages and validates offline before
replacing the previous pin.

### Re-binding the current LocalStack image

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
   if only the image changed). This regenerates `LocalStackServiceCatalog.g.cs`, including
   `CurrentImageTag`. Run `check-catalog` and the unit test suite.

The capture qualifies the mapping against the exact image using the license available for that
run. It can omit coverage keys. A reported key, including one listed as Ultimate-only in the
coverage index, does not prove plan entitlement, eager-loading success, or operation support.

## Review duplication

There is no automated clone gate. Review enforces this check: compare new or changed
logic to nearby owners and sibling slices, including workflow conditions and fixture
arrangements. If two copies encode one policy, give it one owner. If similar-looking
code needs to evolve independently or is fixed by a compatibility contract, explain
why it stays separate. Slopwatch does not establish that duplication is absent.

## Verify compatibility claims

For compatibility-sensitive claims, check the pinned upstream source and reproduce the
consumer behavior at the advertised boundary. Support a public claim with evidence for
the frameworks, runtime profiles, and call paths it covers. Follow the
[sources and routing in `AGENTS.md`](../../AGENTS.md#task-routing).

## Package and runtime evidence

The [runtime procedure and CI routes](../CONFIGURATION.md#shared-runtime-validation-and-trusted-ci)
own command syntax, credential handling, report formats, and publication triggers. Keep
those details at their owner. Report which route ran. Secret-free PR checks and the
authenticated runtime pair provide different evidence.

- Image receipts compare the image registry, name and tag with the
  [repository-owned pins](../../src/Aspire.Hosting.LocalStack/LocalStack/LocalStackContainerImageTags.cs).
  Runnable scenarios check the image reference in a DCP-backed resource snapshot
  with a container ID. The composition-rejection scenario records the declared
  image because Aspire must reject it before preparing a container.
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
CI runs it for the AWS package in `check-export` and on the archive it publishes. It runs it
for the Azure package with `check-azure-package`, which packs into a temporary directory and
publishes nothing.

The [packed-consumer check](../../tools/LocalStack.Tools/ConsumerVerification.cs) runs the
archive check, builds the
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

Run `dotnet tools/localstack-tool.cs -- check-export <new-output-directory>` to verify
the packed candidate's archive and its TypeScript and Go API exports.
The check compares the public C# graph with each language's projected API,
including foreign enum declarations and the options on each entry point. It
also compares the exact set of capability IDs and each generic extension's exported
targets with the [approved snapshot](../../tools/LocalStack.Tools/ExportContractTargets.json).
When an Aspire upgrade or an export change alters the snapshot, review the
actual export and list the snapshot changes in the pull request.

Keep failing diagnostics available through the route's report handling. Review the outcome
and the case inventory before signing off. Use [workflow](workflow.md#review-delivery-and-release)
for the delivery decision and [slop review](slop-review.md#apply-the-rubric-to-the-diff) for the diff review.

## Watch for newer LocalStack releases

The [weekly image drift workflow](../../.github/workflows/image-drift.yml) reads Docker
Hub's public tag list and reports a warning if a newer date-based release exists.
It requires HTTP 200 on every page and ignores aliases, prereleases and architecture
suffixes. The workflow has read-only repository permissions and does not change the
pin or qualify the new image.
Run the same advisory check locally with:

```sh
dotnet tools/localstack-tool.cs -- check-image-drift
```

## Keep integration tests off real AWS

A test run never needs real AWS, and the AWS hosting integration can reach for it on its
own: it validates a visible AWS profile against the real STS endpoint when AWS
provisioning or a Lambda function is registered
([Upstream Watch](../upstream-watch.md#live-the-aws-hosting-integration-validates-a-visible-aws-profile-against-real-sts)).
A developer's own `~/.aws` files must stay invisible to every integration run.

- **Session.** [`AwsProfileIsolation`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/AwsProfileIsolation.cs)
  points `AWS_SHARED_CREDENTIALS_FILE` and `AWS_CONFIG_FILE` at empty files in a directory
  that the test session owns. It also selects the credentials file through
  `AWSConfigs.AWSProfilesLocation` and turns off the SDK's legacy persistence store, an
  encrypted store that only Windows fills; only Linux has exercised that setting. It runs
  before the first test, because the SDK keeps the locations it reads first. The after-hook
  restores the previous values and deletes the directory.
- **Runtime command.** `run-runtime` starts the test process with both variables pointing
  at an empty file in the run's own scratch directory, after it removes every inherited
  `AWS_*` variable. Nothing before the session hook sees a developer profile either.
- **Guard.** [`AwsProfileIsolationTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/AwsProfileIsolationTests.cs)
  fail when either variable is unset, names a non-empty file or names a file outside the
  session's own directory, when the SDK's profiles location is another file, or when the
  SDK lists any profile. The messages name the variable and the defect and never print a
  path. `RuntimeToolingTests` pins the runtime command's side.
- **Scenarios that need a profile**, such as the connection-style scenarios under the
  ambient identity, replace both variables for their own duration and restore the
  session's files afterwards. They never register AWS provisioning or a Lambda function
  while they do.

### Stop traffic that leaves for another host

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

## Measure performance claims

Use comparable before-and-after runs on the affected path, with inputs, runtime, and
environment recorded. Measure the property claimed: elapsed time, allocations, startup,
or another specific cost. Do not trade away a contract to improve the number. Review
enforces the quality and scope of this evidence; there is no standing benchmark CI gate.
