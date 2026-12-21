# Coding style

Use this guide for hand-written C# in the package, tools, tests, and playgrounds. Follow
the [public API rules](#evolve-public-apis-deliberately) before changing a shipped contract.

## 1. Keep mechanics local and give policy a name

Keep a private helper when a descriptive name makes the caller easier to read and the
helper performs one small local operation or maintains an invariant owned by that class.
A good helper has clear inputs and effects, needs little surrounding state, and can be
tested through its caller. A method used once can earn its place; a wrapper that just
renames a call without adding clarity or policy usually does not.

Extract a cohesive collaborator when the code owns a rule, calculation, traversal,
or independently meaningful sequence. Name what it does, such as an endpoint selector
or report validator. A chain of private calls, a long list of arguments, changes to
several fields in a fixed order, and a need to test the method directly are reasons to
look for that boundary, not quotas that justify a mechanical split.

### Give each decision one owner

Keep framework lists, package and tool pins, release conventions, and configuration keys
at their owning declaration. Consume evaluated MSBuild values where the build owns the
decision. Reuse named members for protocol or configuration literals shared across call
sites. Test data and short diagnostic text can stay beside the code that uses them.

Apply repeated MSBuild metadata at the narrowest shared scope only after checking which
items it affects. Leave a real exception visible on its item. A workflow chooses events
and permissions, invokes repository tooling, and uploads its output. Keep build, test,
and evidence logic in [`tools/LocalStack.Tools`](../../tools/LocalStack.Tools) and share
common runner setup through a composite action.

## 2. Make dependencies and extension points explicit

- Use an interface for a real substitution point: an external service, a dependency that
  needs a test double, a replaceable composition choice, or a supported extension point.
  Check for a BCL or framework abstraction first. Construct pure collaborators directly.
- Seal new concrete classes unless inheritance is an intentional contract or the host
  requires another shape. A pure stateless policy may be static. Keep extension methods
  easy to read at the call site; put policy or I/O behind a named collaborator when it
  needs its own contract or dependencies.
- Wire dependencies at the host or tool entry point. Use constructor injection for
  stateful collaborators; manual composition is fine when it is simpler than a
  container. Keep lookups in the composition or framework boundary instead of burying
  service location in logic. Let samples show the consumer call site rather than
  requiring production-grade DI scaffolding. Pass the caller's cancellation token and
  make the owner of any task, process, or disposable explicit.

### Build the model before resolving endpoints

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

## 3. Make signatures carry the contract

- Keep tuples local to the implementation, with element names that describe their roles.
  Across classes use a named result or value type instead of returning, accepting, or
  hiding a tuple inside a collection, task, or callback signature. Give meaningful names
  to the members and state the invariants on the named type.
- Do not take concrete `List<T>` or `Dictionary<TKey, TValue>` inputs on non-private
  members. Accept the narrowest contract the caller needs to supply: enumeration,
  indexing, keyed lookup, or explicit mutation. Use a domain type when it adds an
  invariant. Preserve the caller's existing contract when the signature is shipped or
  imposed by an interface, override, or framework.
- When a group of arguments travels and changes together, give it a cohesive named
  record or value type. Group by meaning and ownership, not by parameter count. Keep
  cancellation and unrelated dependencies separate.
- Validate caller input at public and external boundaries with BCL guard helpers where
  appropriate. Use `Debug.Assert` for an internal invariant already established by the
  code, not for a check required in Release. If a runtime failure must stop the operation,
  check it at runtime and surface a useful error. Do not use a null-forgiving operator
  instead of establishing the guarantee.
- Prefer immutable values and read-only state. Use `init` and `required` where they
  express construction rules; an `IReadOnlyList<T>` is not a frozen snapshot. Copy
  caller-owned data or use immutable collections when the lifetime or concurrency
  contract needs it. Keep mutation with its owner; mutable builders and options can be
  the right contract at a configuration boundary.
- Give regexes over external input or with potentially excessive backtracking a finite
  timeout. An unlimited timeout needs both bounded, controlled input and a pattern with
  predictable cost. Keep that rationale at the regex; compilation or source generation
  alone is not a bound.

### Evolve public APIs deliberately

Start from an actual AppHost call site. Expose a focused contract and keep implementation
state internal. Offer extension points where a consumer needs to supply a distinct behavior.
Prefer additive, opt-in evolution. Keep signatures, parameter names, defaults, nullability,
and documented behavior stable for retained members. Adding an optional parameter to an
existing member changes its binary signature. A new overload can also change source binding,
so check positional `null`, named arguments, lambdas, and neighboring Aspire extension methods
when applicable.

An intentional breaking change is permitted when it is explicitly agreed and assigned to an
appropriate release. Record the old contract, the migration for callers, and the effect on
existing binaries in the [changelog](../../CHANGELOG.md). This also applies to sealing a
shipped type or changing an interface existing consumers implement. Check source and
binary compatibility for the retained contract on both target frameworks. See
[quality gates](quality-gates.md#package-and-runtime-evidence).

### Access non-public upstream members through guarded accessors

On .NET 10 and later, use `UnsafeAccessor` with `UnsafeAccessorType` for an inaccessible
declaring type. Do not use reflection or a suppression to read the member. Before each
accessor call on an instance, check its exact ordinal type name and that its assembly is
the assembly of a known public type from the dependency. The accessor does not check that
the instance has the required type.

Fail closed on a matching name from another assembly, an unavailable member, or an invalid
result. Map only the accessor's own failures to that error: `MissingFieldException` or
`MissingMethodException` for the accessor kind, and `TypeLoadException` except
`DllNotFoundException` and `EntryPointNotFoundException`. Let every other exception
propagate. Test the accessor against objects created by the real public upstream API and test
the failure paths. Record the pinned dependency and the removal condition in
[Upstream Watch](../upstream-watch.md).

### Keep C# 15 portable across the package targets

Set `LangVersion` explicitly to `15` in [the shared build properties](../../Directory.Build.props).
Keep `latest` and `preview` out of project overrides. Use language features only where the
emitted code and its dependencies work on the target runtime. Keep C# union types and their
runtime contracts out of `net10.0` assets. Code shared with that target must avoid preview
features and assumptions about later runtime APIs. Keep the public contract consistent
across both target frameworks and verify the selected package assets as well as compilation.

## 4. Lay out code by feature

- Keep a feature's entry points, data, and collaborators together. Use a slice-local
  `Internal/` when public and implementation files need separation; keep its implementation
  types non-public. Put genuinely shared machinery in a shared location. Avoid repository-wide
  buckets of helpers, interfaces, or models; use local subfolders when they help readers find
  related types.
- Use one primary type per file, named for that type. Keep small dependent types nested
  only when their owner is the only useful entry point. Match folders and namespaces for
  new implementation code; do not change a shipped namespace merely to move a file.
- Mirror a subject's layout in the owning test project as described in
  [testing style](testing-style.md#test-layout).
- Split before it hurts: extract when a class has several reasons to change or a folder
  has too many unrelated siblings to navigate. A long file or crowded folder is a prompt
  to find a real boundary, not a reason to scatter it into unrelated helpers.

## 5. Avoid private-method soup and enterprise cosplay

**Private-method soup** hides multiple responsibilities in one class and threads state
through a chain of helpers. Give each independent policy an explicit input, output, and
owner. **Enterprise cosplay** adds interfaces, factories, or layers with no real
substitution, invariant, or consumer. Keep a direct call or concrete type when it is
enough. A useful extraction makes the call site or the owned behavior clearer, without
making both harder to find.

## 6. Enforcement

See the [analyzer policy](quality-gates.md#analyzer-policy) for what the build checks.
Review enforces placement, decomposition, seams and composition, class-size judgment,
tuple and collection contracts, parameter records, real input validation, state and
resource ownership, and regex timeout choices where analyzers do not cover them.
Review also verifies single ownership of build policy and requires behavior and
compatibility evidence rather than assuming a clean build proves them.
