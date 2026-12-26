# Coding style

Date: 2026-12-26

Binding authoring style for every hand-written line in this repository: product code, the tools under
`tools/`, tests, and playgrounds. Generated output is governed by the generator that writes it. This page
governs what no tool can see: how code is decomposed, composed, and shaped.

## 1. The central rule

**Private methods are for local mechanics and narrative flow. Code that carries
behavior, policy, an algorithm, or a concept that deserves a name is extracted into a
named collaborator class.**

Private methods are right for:

- **Narrative helpers**: keeping a public method readable as a short story.
- **Local invariants**: internal state handling no other class needs.
- **Small technical details**: repeated mechanics with no domain meaning.

Red flags that demand extraction:

1. Private methods calling each other in chains: a workflow engine hiding in a class.
2. A private method containing a business rule, a policy, or a branching algorithm.
3. Five or more parameters: the parameter list is a class asking to exist.
4. Mutating three or more fields: temporal coupling.
5. The urge to unit-test a private method independently: extract it and test the class.
6. Generic, meaningless names on privates: `Process`, `Handle`, `Do`, `Execute`, `Run`.

Extraction targets by what the code *is*: a rule → `*Policy` / `*Validator`; an
algorithm → `*Classifier` / `*Calculator` / `*Normalizer`; a traversal → `*Walker` /
`*Projector`; an assembly job → `*Builder` / `*Composer`. Name the concept, not the
mechanism. A class is a unit of *meaning* with a testable contract, not a namespace
for a pile of static steps.

### Give each decision one owner

Keep framework lists, package and tool pins, release conventions, and configuration keys
at their owning declaration. Consume evaluated MSBuild values where the build owns the
decision. Reuse named members for protocol or configuration literals shared across call
sites.

Apply repeated MSBuild metadata at the narrowest shared scope only after checking which
items it affects. Leave a real exception visible on its item.

## 2. Interfaces, sealing, and dependency injection

- **Interfaces exist at seams**: filesystem, process, network, console, clock,
  environment, any external system, and cross-module boundaries: the places a test
  substitutes (NSubstitute) or a composition swaps. A seam's interface lives in the folder of the
  feature that owns it, next to what it abstracts.
- **Everything else is a `sealed class`.** Pure logic a test can construct directly
  gets no interface ceremony: no `IThing` for a single implementation nobody
  substitutes. A resource type that a consumer may derive from is an intentional contract.
- **One exception: stateless policy is a `static class`.** A policy that is a pure function over
  the data it is given (no I/O, no collaborator, no mutable state) is a static class with static
  methods, because CA1822 and S2325 make a member that touches no instance state static, and an
  instance the type would never use earns nothing. The moment a policy needs a collaborator, I/O, or
  state, it becomes a sealed class that receives its collaborators through its constructor: from the
  AppHost's services in the packages, and from the `ServiceCollection` in an executable.
- **Two homes are static because the language puts them there:** native interop declaration
  holders and extension-method containers. They hold declarations and thin forwarding only; any policy or
  I/O lives in a sealed class behind a seam. A static class that performs I/O or takes a
  collaborator outside these two homes is a defect to fix, not a pattern to follow.
- **DI-first composition.** Every executable has exactly one composition root: a
  `ServiceCollection` that registers each collaborator behind its seam. Commands and services receive
  dependencies through constructors: no service locators, no static mutable state, and no behavior on
  static classes beyond the stateless policies above. The composition root is wiring only: it may
  construct and register concrete adapters but performs no I/O itself. The packages register what they
  need in the services of the AppHost, and look a service up only inside a callback that Aspire hands its
  service provider to. A `playground/` app shows the shape a consumer writes, with the package's calls in
  view: a sample is exempt from this composition rule, and an app keeps its host's DI but need not extract
  policies for readability's sake.
- **CLI composition is full-battery, not skeletal.** The single root owns configuration and the invocation
  options, every external seam (files, console, processes, network), logging, and the application
  services. Tests start from the same production registration path and replace seams after composition;
  they never reproduce the registration list in a parallel test-only root.
- **Cross-cutting CLI options live in one place**, never copy-pasted per command. One handler owns refusal
  output and exit codes; commands do not catch refusals.
- **Statics never perform outside-world operations.** The composition root may instantiate
  and register adapters; actual filesystem, console, time, environment, process, and network
  work occurs only through injected seams.

Some code breaks these rules today. It is open work, decided class by class, and new code does not add to it:

- **The tools.** `tools/LocalStack.Tools` has no `ServiceCollection`, and most of its commands are static classes
  that read files, write to the console, or start processes.
- **The packages.** These static classes do outside work:
  - They send requests: `AwsCommands`, `AzureCommands`, `EmulatorCommands`, `EmulatorRequest`, `EmulatorDetails`,
    `LocalStackInventory`, `FlociInventory`, `AzureInventory`, `FlociAzureCaTrust`, and
    `LocalStackAzureIdentityForwarder`.
  - `CdkBootstrapManager` writes a file.
  - `AzureIdentitySentinel` and `WorkloadIdentity` read the environment of the AppHost.

## 3. Signature hygiene

- **No tuple returns** across class boundaries: a result worth returning is worth a
  named record. Tuples are tolerated only inside a method body.
- **No concrete collection parameters** (`List<T>`, `Dictionary<K,V>`) on non-private
  members: accept `IReadOnlyList<T>` / `IReadOnlyDictionary<K,V>` /
  `IEnumerable<T>` or a domain type. A shipped signature, an interface, an override, or a callback of
  Aspire can impose another shape. Collaborators that own mutable private state return a snapshot or a
  read-only view appropriate to that ownership boundary.
- **A parameter cluster traveling together is a record asking to exist**: the same
  three values on four signatures means the domain grew a concept the code has not
  named yet.
- **Guard public inputs** with BCL throw-helpers; assert internal invariants with
  `Debug.Assert`, the repository's defensive-programming default. If a runtime failure must stop the
  operation in a release build, check it at runtime and surface a useful error.
- Immutability by default: records with `required`/`init`; name actual collection ownership
  rather than treating `IReadOnly*` as a deep-immutability guarantee. Mutable builders and options are
  the right contract at a configuration boundary.
- **Regular expressions:** a regex whose pattern matches in linear time and whose input is
  repository-pinned or test-local passes `Timeout.Infinite` (`matchTimeoutMilliseconds:`), or
  `Regex.InfiniteMatchTimeout` where the API takes a `TimeSpan`. A regex over untrusted input, or
  one whose pattern can backtrack superlinearly, keeps a finite timeout with its reason beside it.
  The match timeout is wall-clock: on a linear pattern over pinned input it guards nothing and fails
  on a stalled runner.
- **Cancellation and ownership are visible.** Pass the caller's cancellation token on, and make the owner
  of any task, process, or disposable explicit.

## 4. Layout

- **Vertical feature slices as folders**: a feature's types live together under its
  folder, never in horizontal type-kind buckets spanning the project.
- **Within a slice, conventional groups**: `Models/` for data shapes, `Abstractions/` for its seams,
  `Internal/` for the slice's implementation where the slice also has a public surface. Similar things sit
  together; a reader predicts where a type lives before opening the tree.
- **Machinery used by one slice lives in that slice; only what several slices share lives above them.** What
  both packages share is source in `src/Shared/`, compiled into each.
- **Namespaces are API surface and folders are placement**: a public type keeps the namespace that a
  release gave it, wherever its file lives.
- **A test project mirrors the layout of the project under test**: the folder path of a
  subject predicts the folder path of its tests ([testing style](testing-style.md#test-layout) owns the
  rule).
- File = type (MA0048). Folder = namespace is the default for every type that no release published. This page
  adds the *placement* discipline analyzers cannot see. `MA0048` is a suggestion here today, because some files
  still hold several types; splitting them is open work, and a new file holds one.
- **Split before it hurts:** a class approaching a few hundred lines, or a folder
  flattening into dozens of siblings, is a slice asking to be verticalized. Growth is
  handled by extraction and sub-foldering at the moment of pressure, not by a rewrite
  after the pain.

## 5. Simplicity, calibrated

Take from minimalist ecosystems the product discipline: small surface, few concepts,
no speculative abstraction. Do not take their function-soup idiom into C#: this
repository writes classicist .NET: classes and interfaces, DI, detailed tests against
seams. Both failure modes are named so neither wins:

- **Private-method soup**: one giant class, dozens of private or static steps, `List`
  parameters and tuple returns threading state through a hidden workflow, untestable
  except end-to-end. A known failure mode of generated code; review rejects it on sight.
- **Enterprise cosplay**: interfaces, factories, and layers wrapped around code with
  one caller and one shape. Extraction needs a *reason* from §1's red flags; a seam
  needs a *substitution* someone actually performs.

Every mechanism names a concrete failure or a user. Without one, it is not built.

## 6. Enforcement

The analyzer wall already carries part of this page; the [analyzer policy](quality-gates.md#analyzer-policy)
says which rules, and the [repository checks](quality-gates.md#repository-checks) hold the size of a file.
Review enforces what this page states and neither measures. In agent-driven development, the executing
agent's plan carries these rules as constraints, so violations are defects, not style preferences.

## 7. This package

- **Build the model before resolving endpoints.** Declare resources, references, and dependency intent
  during model construction. Resolve allocated endpoint values in the appropriate lifecycle callback. A
  configured port, an allocated host port, and a container-network address serve different callers: choose
  the endpoint for the caller's network context, and cover dynamic allocation when you change that choice.
- **Preserve callback ordering and environment precedence** unless the change explicitly revises the
  contract. Follow the responsibility from the AppHost resource to provisioning, asset upload, and the
  workload.
- **Scope identity and endpoint settings** to the intended client or resource, so that other clients keep
  their own configuration. Keep activation bindings separate from AWS credentials, and defer secret
  resolution to their consumer. The [hosting model](../architecture/hosting-model.md) describes the current
  wiring, and the [configuration guide](../CONFIGURATION.md) its public behavior.
- **A line reads in one step.** A nested or awaited expression gets its own variable, an empty line stands
  before an `if`, and a `using` directive replaces a qualified type name, unless two types share the name.

### Evolve public APIs deliberately

Start from an actual AppHost call site. Expose a focused contract and keep implementation
state internal. Offer extension points where a consumer needs to supply a distinct behavior.
Prefer additive, opt-in evolution. Keep signatures, parameter names, defaults, nullability,
and documented behavior stable for retained members. Adding an optional parameter to an
existing member changes its binary signature. A new overload can also change source binding,
so check positional `null`, named arguments, lambdas, and neighboring Aspire extension methods.

An intentional breaking change is permitted when it is explicitly agreed and assigned to an
appropriate release. Record the old contract, the migration for callers, and the effect on
existing binaries in the [changelog](../../CHANGELOG.md). This also applies to sealing a
shipped type or changing an interface existing consumers implement. Check source and
binary compatibility for the retained contract on both target frameworks
([quality gates](quality-gates.md#package-and-runtime-evidence)).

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
the failure paths. The [four conditions for a workaround](deviation-protocol.md#a-workaround-at-an-upstream-boundary)
apply.

### Keep C# 15 portable across the package targets

Set `LangVersion` explicitly to `15` in [the shared build properties](../../Directory.Build.props).
Keep `latest` and `preview` out of project overrides. Use language features only where the
emitted code and its dependencies work on the target runtime. Keep C# union types and their
runtime contracts out of `net10.0` assets. Code shared with that target must avoid preview
features and assumptions about later runtime APIs. Keep the public contract consistent
across both target frameworks and verify the selected package assets as well as compilation.
