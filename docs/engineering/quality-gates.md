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
the SDK analyzer set and build-enforceable code style, and escalate compiler warnings
and code-analysis warnings. `AnalysisLevel` follows the selected SDK; read
[`global.json`](../../global.json) for SDK selection rather than assuming a separate
numeric analysis-level pin. The project imports bring in .NET analyzers, Visual Studio
Threading, Banned API, Roslynator (including formatting), Sonar, and Meziantou analyzers;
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

Record the revision, commands or lanes, targets, executed cases, and material omissions
in the PR. A failed, skipped, unrun, or unrelated check is not passing evidence.
Review enforces selection and acceptance, including the full diff review in
[workflow](workflow.md#review-delivery-and-release).

## Run Slopwatch for code changes

For changes to code, project files, or tests, restore the tools from the repository
manifest and run the required scan from the repository root:

```sh
dotnet tool restore
dotnet tools/localstack-tool.cs -- check-source
```

Review any findings using the [slop review rubric](slop-review.md#rubric).
The [tool entry point](../../tools/localstack-tool.cs) gives local runs and the CI source
step one command. The reviewed baseline covers Slopwatch findings, not every rule in
the rubric.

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

**AWS 17.0 acceptance requirement, pending CI implementation:** run Floci AWS
alongside legacy LocalStack on the secret-free PR path. Qualify current LocalStack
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

The [public API contract tests](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/Core/PublicApiCompatibilityTests.cs)
check selected signatures and metadata, including that the 13.x APIs removed in 17.0
stay removed. The
[packed-consumer check](../../tools/LocalStack.Tools/ConsumerVerification.cs) builds the
[17.0 consumer fixture](../../tests/compatibility/LocalStack.Consumer/Program.cs) against the
packed candidate with the fixture's own SDK and C# version and runs it on the candidate
graph; its package-checksum and missing-assembly negative controls must fail. There is no
binary baseline until 17.0.0 is stable, so no check runs a caller compiled against an
earlier release. Neither check sweeps the entire previous-release surface or exercises
both assets at runtime. Review enforces the extra comparisons needed for broader claims.
Do not call a package compatible with a runtime or consumer path that was not exercised.

Keep failing diagnostics available through the route's report handling. Review the outcome
and the case inventory before signing off. Use [workflow](workflow.md#review-delivery-and-release)
for the delivery decision and [slop review](slop-review.md#apply-the-rubric-to-the-diff) for the diff review.

## Measure performance claims

Use comparable before-and-after runs on the affected path, with inputs, runtime, and
environment recorded. Measure the property claimed: elapsed time, allocations, startup,
or another specific cost. Do not trade away a contract to improve the number. Review
enforces the quality and scope of this evidence; there is no standing benchmark CI gate.
