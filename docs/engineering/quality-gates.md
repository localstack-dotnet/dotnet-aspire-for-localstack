# Quality gates

## Choose checks for the diff

| Change | Evidence to review |
| --- | --- |
| Documentation | Render changed Markdown and validate links and anchors. Prove any changed executable instruction. |
| Model, options, or API | Restore and build affected projects with the repository analyzers. Run the owning contract tests, including the edge cases the change affects. Verify both target frameworks for shipped code. |
| Lifecycle, endpoint, credential, or backend behavior | Run the affected AppHost scenarios with the real local runtime. Use the shared and backend-specific cases described in [testing style](testing-style.md). |
| Project, package, or CI wiring | Review evaluated MSBuild properties and items and exercise the affected entry points. Verify the declared framework set, tool setup, and package outputs when they are part of the change. |

Use the runner and filters in the [root test instructions](../../AGENTS.md#quality-gates).
Read the reported totals and case names as well as the exit code. Record what ran and
which coverage is still missing. Keep intentional analyzer decisions narrow and visible
under the [suppression policy](slop-review.md#suppression-policy).

## Run Slopwatch for code changes

For changes to code, project files, or tests, restore the tools from the repository
manifest and run the required scan from the repository root:

```sh
dotnet tool restore
dotnet slopwatch analyze --fail-on warning --exclude "external/**,artifacts/**,**/bin/**,**/obj/**"
```

Review any findings using the [slop review rubric](slop-review.md#rubric).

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

Keep failing diagnostics available through the route's report handling. Review the outcome
and the case inventory before signing off. Use [workflow](workflow.md#review-delivery-and-release)
for the delivery decision and [slop review](slop-review.md#apply-the-rubric-to-the-diff) for the diff review.
