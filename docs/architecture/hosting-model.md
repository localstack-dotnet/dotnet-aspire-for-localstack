# Hosting Model

Date: 2026-11-30

How this package attaches itself to an Aspire application, and why its runtime and API boundaries are shaped the way they are. Everything here describes current behavior. It records constraints whose reasoning would otherwise require pull-request comments or commit archaeology; the changelog's API inventory and the XML documentation remain separate.

## Auto-wire rules register deferred callbacks once

`AddLocalStack` creates the container resource and registers the AWS bridge. In
run mode the bridge's `BeforeStartEvent` handler runs one auto-wire sweep over the
final model. Each rule in `Aws/AutoWire/` handles one kind of AWS resource, and the
first rule that applies wins:

- The event-source poller rule recognizes the Lambda tooling's SQS and DynamoDB
  Streams pollers by their internal type names, makes them wait for the emulator,
  and adds one environment callback that writes the standard AWS endpoint,
  credentials and region.
- The CloudFormation rule covers templates, imported stacks and CDK stacks. It
  makes them wait for the emulator and subscribes to the emulator's
  `ResourceEndpointsAllocatedEvent`. That handler assigns a CloudFormation client
  whose service URL is the emulator's host endpoint and, for a CDK stack, a
  profileless region-pinned AWS SDK configuration and the CDK process hooks below.

Every auto-wired resource is marked, so a second `BeforeStartEvent` on an
unchanged model adds nothing.
Workloads that reference the emulator, or read outputs of a CloudFormation
template, then receive the `LocalStack__*` settings from one environment callback.

The emulator's host port is allocated late and, under the default session
lifetime, dynamically, so nothing is computed from it while the model is built.
Values that a workload reads are `EndpointReference` expressions on the backend's
`Edge`, resolved in each consumer's own network context. Only the AppHost-side
CloudFormation client needs a concrete URL, and it reads `Edge.Url` when the
endpoints are allocated. Aspire raises that event once per run, after every
`BeforeStartEvent` subscriber and before any resource is created or provisioned,
so a restart does not run the handlers again.

In 13.6.0, the package did this work in a `ConnectionStringAvailableEvent` callback,
which made its environment callbacks run after everything else. Those callbacks
now come from the bridge's `BeforeStartEvent` handler. A `WithEnvironment` added
while the model is built runs before them; one added from a later `BeforeStart`
handler runs after them and wins. The emulator is an endpoint resource and has no
connection string ([ADR 0007](../adr/0007-emulators-are-endpoint-resources.md)).

The `Aws/` layer takes the endpoint and identity only from the backend contract
(`Edge` and `Identity`). It makes no assumption about how a backend advertises
addresses or ports; LocalStack-specific code stays in `LocalStack/`.

## Aspire.Hosting.AWS deploys the CDK bootstrap

A CDK stack's file assets go to the staging bucket that the CDK bootstrap stack
creates. With an enabled emulator and an official CDK stack, the run-mode sweep
extracts the embedded template and calls `AddAWSCloudFormationTemplate` through
an isolated builder. There is no public detached factory, and the real service
collection is read-only by then. The adapter collects the redundant registrations
in its own service collection and returns a resource builder without adding the
template to the model. The official CDK factory already registered the provisioner.

The sweep marks the resulting template as package-owned, excludes it from the
manifest after the factory has added its publishing callback, and inserts it
before the first AWS resource. The AWS subscriber snapshots that order and
provisions sequentially; appending the bootstrap could leave the worker waiting
on a stack it has not reached yet. The normal CloudFormation rule makes the
bootstrap wait for the emulator and sets its emulator client when endpoints
are allocated. Every CDK stack waits for the same bootstrap. If the model changes
between sweeps, the next sweep rechecks stack name conflicts and connects any
new CDK stacks to the existing bootstrap.

Each CDK wait uses `WaitBehavior.StopOnResourceUnavailable`. The AWS subscriber
reports `Failed to Provision`, which Aspire does not recognize as terminal.
A one-shot observer translates that state to `FailedToStart`, exits on success,
and stops on host shutdown. See [Upstream Watch](../upstream-watch.md) for both
workarounds and [bootstrap behavior](../CONFIGURATION.md#cdk-bootstrap) for the
upstream persistence rules.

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
  start, a restart and a later explicit start, that event precedes the environment
  evaluation. The emulator raises no `ConnectionStringAvailableEvent` of its own;
  handlers that Aspire runs at that point of the start, such as another resource's
  connection-string handlers, come before it.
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
  handler registered after the backend's. A value written after endpoint
  allocation, for example from a `BeforeResourceStartedEvent` handler or from
  another resource's `ConnectionStringAvailableEvent` handler, misses the first
  creation: Aspire evaluates that container at application start, and the later
  explicit start only starts it. The package's token stays until the
  environment is evaluated again, for example on a restart, and then the late
  value wins.
- On a non-persistent explicit-start resource, Aspire creates the container only
  at its explicit start, after `BeforeResourceStartedEvent`. Because every
  explicit-start resource binds at endpoint allocation, a value written after
  allocation, from that event or from another resource's
  `ConnectionStringAvailableEvent` handler, is too late here as well. The conservative choice exists because
  Aspire 17.0 has no public, non-experimental API for a resource's effective
  lifetime.

Tests pin the later start handler, the later allocation handler, and a value
written at the connection-string point of a start on a persistent explicit-start
creation and restart.

## The CDK asset uploader is redirected through AWS SDK hooks, not process environment

With `Aspire.Hosting.AWS` 13.x, CDK file-asset upload runs before CloudFormation and constructs its own STS and S3 clients, separate from the CloudFormation client this package already routes. Those clients resolved real AWS credentials — an expired SSO profile, typically — and broke provisioning.

The fix sets `AWSConfigs.AWSCredentialsGenerators` so those clients receive the emulator's credentials, and pairs it with a runtime-pipeline customizer for their endpoints (`CdkCredentialsOverride` and `CdkAssetUploadRedirect` in `Aws/Cdk/`). Both hooks are process-global, which is safe because the composition guard allows one AWS cloud emulator per AppHost. They are on the [hack policy](../upstream-watch.md#live-cdk-asset-uploads-are-redirected-through-process-global-aws-sdk-hooks) until upstream offers a scoped endpoint seam. The rejected alternative, written down in [issue #29](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/29)'s own proposed direction, was to set `AWS_*` process environment variables for the duration of the upload. That would have worked and was discarded deliberately: process-wide environment mutation from inside a hosting integration leaks into every other client in the AppHost, including ones the user configured on purpose, and it cannot be scoped to the two clients that need it.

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

## `WithReference(emulator)` is the reference signal and the dashboard edge

The package declares `WithReference<TDestination>(this IResourceBuilder<TDestination>, IResourceBuilder<LocalStackResource>)` in the `Aspire.Hosting` namespace, next to Aspire's own reference family. The parameter type is the package's own resource, so no call that binds one of Aspire's overloads changes meaning. The call adds a wait, a reference relationship for the dashboard and a marker the bridge reads; it adds no connection string. On a disabled emulator it does nothing, which lets an AppHost keep the call while the emulator is switched off.

It was named `WithLocalStack` first. The rename to `WithReference` was declared a breaking change in `9300539`. The 17.0 overload replaces the 13.x one that took `IResourceBuilder<ILocalStackResource>?` and a null argument.

## One entry, never null

`AddLocalStack` declares the emulator through one named resource entry with an
optional hosting-options callback. Region references and container settings
use the returned builder. A single declaration avoids overload-resolution
differences between C# and polyglot AppHosts.

A disabled declaration returns an Aspire builder for a resource that is not
registered in the application model. The LocalStack builder methods and
`WithReference(emulator)` check `IsEnabled` before applying changes, and the
bridge auto-wires nothing without an enabled emulator.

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
disabled-wait cleanup, backend validation, auto-wire rules, connection styles,
and identity sentinel. Connection styles and the identity sentinel do not run
yet. Until they do, the bridge writes the `LocalStack__*` settings only to
workloads that reference the emulator or read CloudFormation outputs.

Aspire would otherwise wait for a disabled resource that was never added to
the model, even when another emulator is enabled. Other waits and Aspire's
separate display relationships remain untouched. The bridge logs the disabled
declarations and the waits it removed in one entry. Each backend supplies its
own enablement key for the message; the bridge does not use it to make decisions.

## The endpoint-conflict warning reads an ordered environment snapshot

The bridge registers the warning for each workload it gives `LocalStack__*` settings, right after the settings callback, so `LocalStackEndpointConflictWarning` inspects the shared dictionary after the package's own proxy setting is in it. It only logs: it adds, removes, and overwrites no environment values. The upstream signing limitation and its version-dependent evidence live in [Upstream Watch](../upstream-watch.md).

The callback captures a logger from `ResourceLoggerService` instead of using `EnvironmentCallbackContext.Logger`, because Aspire's container dependency discovery can evaluate environment callbacks with `NullLogger`. A warning that depends on the context logger can disappear during that evaluation.

Ordering bounds detection. Environment callbacks appended after the warning, for example from a later `BeforeStart` handler, can add conflicting values too late for the detector to observe. `LocalStackEndpointConflictWarningTests` pins both read-only behavior and this late-callback blind spot; absence of a warning is not proof that the final environment is conflict-free.
