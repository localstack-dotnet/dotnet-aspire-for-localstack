# Hosting Model

Date: 2026-11-28

How this package attaches itself to an Aspire application, and why its runtime and API boundaries are shaped the way they are. Everything here describes current behavior. It records constraints whose reasoning would otherwise require pull-request comments or commit archaeology; the changelog's API inventory and the XML documentation remain separate.

## Wiring is deferred to the connection-string callback

`AddLocalStack` creates the container resource and registers the AWS bridge. The work that needs the container's real endpoint — emitting `LocalStack__*` to referencing workloads, pointing the CloudFormation client at LocalStack, overriding CDK credentials, customizing the asset-upload endpoint — is still registered as a single callback keyed on `ConnectionStringAvailableEvent` (`Internal/LocalStackConnectionStringAvailableCallback.cs:19`). The callback fires once the container's endpoint is allocated, and dispatches per resource kind from there.

The endpoint is the reason. Aspire assigns the host port late, and under the default session lifetime it is dynamic, so nothing downstream can be computed at model-construction time. Registering at event time also gives this package a property it quietly depends on: **its environment callbacks always run last**, because they are added after everything else has registered its own.

That property is the cost as well as the benefit. Annotations added after a target's environment has already been computed are silently ignored, which makes event-time model mutation fragile beyond the obvious. Moving registration to construction time — using deferred `WithEnvironment(context => ...)` callbacks that resolve the endpoint lazily, and leaving only non-annotation side effects in the event — is tracked as a design-quality item in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) (W2). It requires an explicit precedence policy first, because it gives up the run-last property.

Origin: PR #2 (`e1537db`, `82a9d33`).

## Activation is decided in the emulator's environment

Container activation is separate from the AWS identity used by the AppHost and workloads.
The AWS bridge selects the activation source after the composition guard and
disabled-wait cleanup. The backend takes a caller-owned secret parameter or creates
a secret parameter with Aspire's `AddParameterFromConfiguration`. Neither path
resolves the parameter in the backend. Disabled declarations and publish mode do not
read the activation configuration or create automatic activation resources.
Consumer-facing precedence and runtime choices live in
[Configuration](../CONFIGURATION.md#runtime-selection-and-container-activation).

The binding and the current-image check are one environment callback. The backend
adds it once per resource, as late as the resource's start path allows, so that it
follows every `WithEnvironment` the AppHost adds in time and sees a raw
`LOCALSTACK_AUTH_TOKEN`. In Aspire 17.0 the paths differ:

- Most resources take it from their first `BeforeResourceStartedEvent`. On a normal
  start, a restart and a later explicit start, that event follows
  `ConnectionStringAvailableEvent` and precedes the environment evaluation.
- An explicit-start resource takes it from its `ResourceEndpointsAllocatedEvent`.
  Aspire creates a persistent explicit-start container, and evaluates its
  environment, at application start without a start event. The allocation event is
  raised once per run, after every `BeforeStartEvent` subscriber, and its handlers
  finish before Aspire creates any container. Aspire has no public API for a
  resource's effective lifetime, so every explicit-start resource takes this path,
  not only persistent ones.

`BeforeStartEvent` itself cannot see a raw value: Aspire keeps a literal in an
internal annotation's private fields, and the parameter and expression overloads
keep only a callback. The configured `{name}-auth-token` parameter is still created
at `BeforeStartEvent`, because it has to be in the model before start.

With a package source, the callback replaces a raw value and writes one warning per
start to the resource's own log through `ResourceLoggerService`. It does not use the
callback context's logger: the first evaluation on a start is Aspire's dependency
discovery, which runs without a logger and caches the result for the later pass. A
`BeforeResourceStartedEvent` handler resets the once-per-start flag, because a restart
clears Aspire's cached environment results and evaluates the callback again.

Without a package source, the backend checks the last image annotation, not a preset
flag. Only the qualified current identity requires a token. The callback throws when
the raw value is missing or blank. Aspire then logs the error to the resource, marks it
`FailedToStart` and creates no container. `StartAsync` returns.
`ActivationGuardStartupTests` exercises that boundary, including a persistent
explicit-start container before any start command, and `ActivationOverrideWarningTests`
checks the warning on a real start and on a restart.

The remaining blind spot is a `WithEnvironment` added after the callback. When
Aspire evaluates the environment with such a value already on the resource, the
outcome depends on the package's sources. With `WithAuthToken` or configuration,
the callback binds the package's token and the later value then overwrites it. On
the current image without a package source, the callback fails the start before
the later value is applied, so the value does not count. What counts as after, and
when that evaluation happens, depends on the path:

- On a resource that is not explicit-start, a `BeforeResourceStartedEvent` handler
  registered after the backend's.
- On a persistent explicit-start resource, a `ResourceEndpointsAllocatedEvent`
  handler registered after the backend's. A value written from
  `ConnectionStringAvailableEvent` or `BeforeResourceStartedEvent` handlers misses
  the first creation: Aspire evaluates that container before both events, and the
  later explicit start only starts it. The package's token stays until the
  environment is evaluated again, for example on a restart, and then the late
  value wins.
- On a non-persistent explicit-start resource, Aspire creates the container only
  after `ConnectionStringAvailableEvent` and `BeforeResourceStartedEvent`. Because
  every explicit-start resource binds at endpoint allocation, a value written from
  either event is too late here as well. The conservative choice exists because
  Aspire 17.0 has no public, non-experimental API for a resource's effective
  lifetime.

Tests pin the later start handler, the later allocation handler, and the
`ConnectionStringAvailableEvent` value on a persistent explicit-start creation and
restart.

## The CDK asset uploader is redirected through AWS SDK hooks, not process environment

With `Aspire.Hosting.AWS` 13.x, CDK file-asset upload runs before CloudFormation and constructs its own STS and S3 clients, separate from the CloudFormation client this package already routes. Those clients resolved real AWS credentials — an expired SSO profile, typically — and broke provisioning.

The fix sets `AWSConfigs.AWSCredentialsGenerators` so those clients receive LocalStack session credentials, and pairs it with a runtime-pipeline customizer for their endpoints (`Internal/LocalStackCdkCredentialsOverride.cs:16`, `Internal/LocalStackCdkAssetUploadEndpointCustomizer.cs`). The rejected alternative, written down in [issue #29](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/29)'s own proposed direction, was to set `AWS_*` process environment variables for the duration of the upload. That would have worked and was discarded deliberately: process-wide environment mutation from inside a hosting integration leaks into every other client in the AppHost, including ones the user configured on purpose, and it cannot be scoped to the two clients that need it.

Origin: `8fd8c99`, closing issues #29 and #30.

## Healthy means the edge responds, unless eager loading narrows it

By default the health check asks LocalStack's edge endpoint whether it is up. With `WithEagerServices`, the package emits `EAGER_SERVICE_LOADING=1` and `SERVICES=<list>` and requires each requested service to report running. Enabled, preloaded and health-required services need not be identical: backend provider filtering, dependency expansion and strict-loading policy affect the enabled set.

This shape arrived through an outside contribution and was reworked rather than merged as proposed. The alternatives on record in the review of [PR #8](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/8) were a second, separate health check for eager services, Aspire's `WithHttpHealthCheck`, and a hand-rolled `HttpClient` probe; the single-check-with-a-service-list design replaced them so that one resource has one health contract. Original work by Stuart Lang, credited in `42fe397`.

Do not interpret the requested list as an exact cross-image allow-list. Each
resource attaches its own `localstack_health_{resourceName}` check. The
named HTTP client and its log filters are shared per AppHost builder.

## Advertised addresses follow the caller

The package sets `SQS_ENDPOINT_STRATEGY=dynamic` and does not set
`LOCALSTACK_HOST`. In the qualified legacy image, `localstack/localstack:4.14.0`,
`SqsQueue.url` takes the scheme and host from the request for that strategy.
Local endpoint tests check the host and container views and send a signed message
to the returned `QueueUrl`. The configuration setting also exists in the
qualified current image; see [advertised addresses](../CONFIGURATION.md#advertised-addresses)
for the limit on other advertised URLs.

Aspire [`v17.0.0`](https://github.com/microsoft/aspire/blob/v17.0.0/src/Aspire.Hosting/Dcp/DcpExecutor.cs#L848-L879)
allocates and persists the public port of a proxyless persistent endpoint
through the AppHost's secrets store when ports are not randomized. The package
does not fix that port. A restart test uses a test-owned store and checks the
persisted port, container identity, and CloudFormation stack identity.

## `WithReference` deliberately overloads Aspire's own extension

The package declares `WithReference<TDestination>(this IResourceBuilder<TDestination>, IResourceBuilder<ILocalStackResource>?)` in the `Aspire.Hosting` namespace — the same method name Aspire uses for its own reference family. It is an overload of a framework extension method, chosen so that referencing LocalStack reads exactly like referencing anything else in an AppHost, and it delegates to Aspire's own overload after adding this package's annotation.

Two properties make it safe to live beside the framework's: the parameter type is this package's own `IResourceBuilder<ILocalStackResource>`, so no call that previously bound Aspire's overload changes meaning; and a null or disabled argument makes the call a no-op rather than an error, which is what lets an AppHost keep its wiring intact while LocalStack is switched off.

It was named `WithLocalStack` first. The rename to `WithReference` was declared a breaking change in `9300539`.

## One entry, never null

`AddLocalStack` declares the emulator through one named resource entry with an
optional hosting-options callback. Region references and container settings
use the returned builder. A single declaration avoids overload-resolution
differences between C# and polyglot AppHosts.

A disabled declaration returns an Aspire builder for a resource that is not
registered in the application model. The integration's references,
`UseLocalStack`, and the CDK bootstrap helper check `IsEnabled` before applying
changes. They still accept a null reference from older call sites. They require a
resource created by `AddLocalStack` when given a non-null reference.

The resource snapshots the values from the hosting callback and uses the
referenced AWS SDK region only when the snapshot has no region. The
[upgrade guide](../UPGRADING.md) explains the behavior and signature changes.

## Auto-wire registration runs from AddLocalStack; the composition guard runs first

`AddLocalStack` calls `AwsBridge.EnsureRegistered` even when the declaration is
disabled. A builder-local singleton records the declared backends and gives the
bridge one builder-phase `BeforeStartEvent` subscription. Aspire dispatches it
before the AWS provisioner's DI-registered `BeforeStartEvent` handler. It reads
the final application model, so the order of the resource declarations does
not affect the composition check. The guard recognizes the resources that
implement the bridge's internal backend contract; LocalStack is the only such
backend today. The bridge does nothing in publish mode.

In run mode, the guard first selects the single enabled backend in the model
or rejects an unsupported combination. Only after successful validation of
the composition does the bridge remove waits that target disabled emulators
and report any disabled declarations. It then calls the enabled backend's
`ValidateBeforeStart` hook if there is one. The full bridge order is guard,
disabled-wait cleanup, backend validation,
auto-wire rules, connection styles, and identity sentinel. The last three
steps do not run in the bridge yet; `UseLocalStack` and explicit references
still supply the existing AWS wiring.

Aspire would otherwise wait for a disabled resource that was never added to
the model, even when another emulator is enabled. Other waits and Aspire's
separate display relationships remain untouched. The bridge logs the disabled
declarations and the waits it removed in one entry. Each backend supplies its
own enablement key for the message; the bridge does not use it to make decisions.

## The endpoint-conflict warning reads an ordered environment snapshot

`UseLocalStack()` registers the warning during `BeforeStartEvent`. For each LocalStack-enabled workload, `LocalStackEndpointConflictWarning` appends an environment callback that inspects the shared dictionary when that callback runs. The package adds a referenced workload's `LocalStack__*` settings later, when the LocalStack connection string becomes available, so at that point it moves the warning callback behind them; otherwise the warning would never see the package's own proxy setting. It only logs: it adds, removes, and overwrites no environment values. The upstream signing limitation and its version-dependent evidence live in [Upstream Watch](../upstream-watch.md).

The callback captures a logger from `ResourceLoggerService` instead of using `EnvironmentCallbackContext.Logger`, because Aspire's container dependency discovery can evaluate environment callbacks with `NullLogger`. A warning that depends on the context logger can disappear during that evaluation.

Ordering bounds detection. Environment callbacks appended after the warning's last position can add conflicting values too late for the detector to observe: after the package adapts a referenced workload, or, for a workload the package does not adapt, after the `BeforeStartEvent` registration. `LocalStackEndpointConflictWarningTests` pins both read-only behavior and this late-callback blind spot; absence of a warning is not proof that the final environment is conflict-free.
