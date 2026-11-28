# Coding style

## Give each decision one owner

Keep framework lists, package and tool pins, release conventions, and configuration keys
at their owning declaration. Consume evaluated MSBuild values where the build owns the
decision. Reuse named members for protocol or configuration literals shared across call
sites. Test data and short diagnostic text can stay beside the code that uses them.

Apply repeated MSBuild metadata at the narrowest shared scope only after checking which
items it affects. Leave a real exception visible on its item. A workflow chooses events
and permissions, invokes repository tooling, and uploads its output. Keep build, test,
and evidence logic in [`tools/LocalStack.Tools`](../../tools/LocalStack.Tools) and share
common runner setup through a composite action.

Keep extension methods readable at the AppHost call site. Reuse existing Aspire and
.NET mechanisms. Extract policy when it has its own invariant, several callers, or a
boundary that tests need to exercise. Keep one-use mechanics close to their caller.

## Build the model before resolving endpoints

Declare resources, references, and dependency intent during model construction. Resolve
allocated endpoint values in the appropriate lifecycle callback. A configured port, an
allocated host port, and a container-network address serve different callers. Choose
the endpoint for the caller's network context and cover dynamic allocation when changing
that choice.

Preserve existing callback ordering and environment precedence unless the change
explicitly revises the contract. Follow the responsibility from the AppHost resource to
provisioning, asset upload, and the workload. Scope identity and endpoint settings to the
intended client or resource so other clients keep their own configuration. Keep activation
bindings separate from AWS credentials and defer secret resolution to their consumer.
See the [hosting model](../architecture/hosting-model.md) for the current wiring and
[configuration](../CONFIGURATION.md) for its public behavior.

## Evolve public APIs deliberately

Start from an actual AppHost call site. Expose a focused contract and keep implementation
state internal. Offer extension points where a consumer needs to supply a distinct behavior.
Prefer additive, opt-in evolution. Keep signatures, parameter names, defaults, nullability,
and documented behavior stable for retained members. Adding an optional parameter to an
existing member changes its binary signature. A new overload can also change source binding,
so check positional `null`, named arguments, lambdas, and neighboring Aspire extension methods
when applicable.

An intentional breaking change is permitted when it is explicitly agreed and assigned to an
appropriate release. Record the old contract, the migration for callers, and the effect on
existing binaries in the [changelog](../../CHANGELOG.md). Check source and binary compatibility
for the retained contract on both target frameworks. See [quality gates](quality-gates.md#package-and-runtime-evidence).

## Keep C# 15 portable across the package targets

Set `LangVersion` explicitly to `15` in [the shared build properties](../../Directory.Build.props).
Keep `latest` and `preview` out of project overrides. Use language features only where the
emitted code and its dependencies work on the target runtime. Keep C# union types and their
runtime contracts out of `net10.0` assets. Code shared with that target must avoid preview
features and assumptions about later runtime APIs. Keep the public contract consistent
across both target frameworks and verify the selected package assets as well as compilation.
