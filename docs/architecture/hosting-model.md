# Hosting Model

Date: 2026-12-22

How this package attaches itself to an Aspire application, and why its runtime and API boundaries are shaped the way they are. Everything here describes current behavior. It records constraints whose reasoning would otherwise require pull-request comments or commit archaeology; the changelog's API inventory and the XML documentation remain separate.

## Auto-wire rules register deferred callbacks once

`AddLocalStack` creates the container resource and registers the AWS bridge. In
run mode, the bridge wires the model in the builder and DI phases of
`BeforeStartEvent`, then reconciles new workloads just before the orchestrator
starts. Each rule in `Aws/AutoWire/` handles one kind of resource, and the first
applicable rule wins.

- The builder-phase subscriber inserts CDK bootstrap and wires CloudFormation
  templates, imported stacks and CDK stacks before AWS takes its provisioning
  snapshot. The CloudFormation rule makes them wait for the emulator and
  subscribes to the emulator's `ResourceEndpointsAllocatedEvent`. That handler
  assigns a CloudFormation client whose service URL is the emulator's host
  endpoint and, for a CDK stack, a profileless region-pinned AWS SDK
  configuration and the CDK process hooks below. The builder subscriber then
  wires and attaches the identity sentinel to workloads already in the model.
- The DI subscriber runs after all builder-phase subscribers and handles only
  newly seen resources. It rejects a CloudFormation or CDK stack that the builder
  phase did not wire. The bootstrap and the provisioning order are fixed by then,
  and AWS would provision the stack with the developer's identity. Aspire calls DI
  subscribers in registration order, so the package registers this one ahead of
  the AWS integration's when an AWS resource is declared before the emulator.
  When the emulator is declared first, a stack added by a DI subscriber registered
  between the two is rejected only by the pre-orchestrator pass, after AWS may have
  started to provision it.
  The same workload rules apply in every pass: first the
  Lambda tooling's SQS and DynamoDB Streams pollers, which wait for the
  emulator and receive its endpoint, credentials and region; then AWS local
  tools, host processes, and containers with a signal.

Every auto-wired resource is marked, so a second `BeforeStartEvent` on an
unchanged model adds nothing.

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
now come from the workload's first wiring pass. See
[workload callback precedence](../CONFIGURATION.md#conflicting-settings-stop-the-workload).
The emulator is an endpoint resource and has no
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
workarounds and [bootstrap behavior](../CONFIGURATION.md#cdk-bootstrap) for what a
user sees on a persistent emulator.

## Activation is decided in the emulator's environment

Container activation is separate from the AWS identity used by the AppHost and workloads.
The AWS bridge selects the activation source after the composition guard and
disabled-wait cleanup. The backend takes a caller-owned secret parameter or creates
a secret parameter with Aspire's `AddParameterFromConfiguration`. Neither path
resolves the parameter in the backend. Disabled declarations and publish mode do not
read the activation configuration or create automatic activation resources.
Consumer-facing precedence and runtime choices live in
[Configuration](../CONFIGURATION.md#runtime-selection-and-container-activation).

The backend adds at most one environment callback per resource, for parameter
binding or the current-image token guard. It attaches the callback as late as the
resource's start path allows, so that it follows every `WithEnvironment` the AppHost
adds in time and sees a raw `LOCALSTACK_AUTH_TOKEN`. In Aspire 17.0 the paths differ:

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

Without a package source, the backend checks Aspire's rendered image
reference, captured synchronously in a run-mode hosted service's `StartAsync` after
the `BeforeStart` event, pipeline, and all hosted-service `StartingAsync` callbacks.
The capture service uses the same insert-before-orchestrator mechanism as late
workload reconciliation, so it runs before Aspire prepares its DCP container spec. An edit made
during endpoint allocation or before a resource restart does not change the prepared
image or its activation requirement. Only the current image, unqualified or with
the exact `docker.io` or `index.docker.io` prefix, gets a token guard. The backend leaves the environment
callbacks unchanged for legacy and custom images so Aspire preserves settings it
already gathered. The guard throws when
the raw value is missing or blank. Aspire then logs the error to the resource, marks it
`FailedToStart` and creates no container. `StartAsync` returns.
`ActivationGuardStartupTests` exercises that boundary, including a persistent
explicit-start container before any start command, and `ActivationOverrideWarningTests`
checks the warning on a real start and on a restart.

An AppHost that changes the image in another hosted service's `StartAsync` between
capture and DCP preparation can make the prepared image and the activation check disagree.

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

In `Aspire.Hosting.AWS`, CDK file-asset upload runs before CloudFormation and constructs its own STS and S3 clients, separate from the CloudFormation client this package already routes. Those clients resolved real AWS credentials — an expired SSO profile, typically — and broke provisioning.

The fix sets `AWSConfigs.AWSCredentialsGenerators` so those clients receive the emulator's credentials, and pairs it with a runtime-pipeline customizer for their endpoints (`CdkCredentialsOverride` and `CdkAssetUploadRedirect` in `Aws/Cdk/`). The [redirect preserves a non-empty service URL that differs from the SDK's ambient endpoint](../upstream-watch.md#live-cdk-asset-uploads-are-redirected-through-process-global-aws-sdk-hooks). Both hooks are process-global, and the customizer stays in `RuntimePipelineCustomizerRegistry.Instance` for the life of the process, beyond the AppHost that registered it. The rejected alternative, written down in [issue #29](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/29)'s own proposed direction, was to set `AWS_*` process environment variables for the duration of the upload. That would have worked and was discarded deliberately: process-wide environment mutation from inside a hosting integration leaks into every other client in the AppHost, including ones the user configured on purpose, and it cannot be scoped to the two clients that need it.

Origin: `8fd8c99`, closing issues #29 and #30.

## Healthy means the edge responds and the ready stage succeeded

The health check asks LocalStack's edge endpoint whether it is up, then reads `/_localstack/init/ready`. The resource is healthy only when that endpoint reports `completed: true` and every ready-stage script reports `SUCCESSFUL`; an empty script list counts as complete. A `200` from `/_localstack/health` is not enough on its own: on the qualified legacy image, that endpoint can return `200` while scripts are still running or after one fails. A failed script keeps the resource unhealthy and names the script, so `WaitFor(localstack)` dependents keep waiting.

Explicit service readiness on both AWS backends uses the generated `AwsEmulatorService` enum (generated from the vendored AWS Service Ledger pin under `catalog/`) and backend-owned service maps (`LocalStack/LocalStackServiceCatalog.g.cs` and `Floci/FlociServiceCatalog.g.cs`) without referencing `LocalStack.Client`. Undefined enum values fail immediately at the `WithEagerServices` call site on an enabled resource; a disabled handle is a no-op. A nonempty call replaces the previous set, and a subsequent empty call leaves the effective set unchanged. Before startup and provisioning (`ValidateBeforeStart`), each backend matches the effective container image against its cataloged runtime version (rejecting unmatched images rather than guessing), validates every requested identity, and deduplicates mapped external status keys:

- **LocalStack AWS:** selects `localstack-current` (gated on the bound `LocalStackServiceCatalog.CurrentImageTag` from `catalog/localstack-current.binding.json`) or `localstack-legacy` (gated on `LocalStackServiceCatalog.LegacyVersion`) from the effective image, fails closed on any registry mirror, digest-pinned reference, other tag, or custom image, rejects unmapped services before start, emits `EAGER_SERVICE_LOADING=1` and deduplicated `SERVICES=<list>` (rejecting manual `SERVICES` or `EAGER_SERVICE_LOADING` bindings in either order), and requires every mapped status key in `/_localstack/health` to report `running`.
- **Floci AWS:** probes `/_floci/init` and requires `completed.ready == true` with no failed init hooks. When `WithEagerServices` is configured, it writes no service switches (leaving unrelated services enabled), rejects unlisted services and keys hidden from status (`includeInStatus == false` in `catalog/snapshots/floci.json`, such as `Sts`, `Signin`, and `Ec2InstanceConnect`) before start, and after `/_floci/init` succeeds requires every deduplicated external key in `/_floci/health` to report `running` (`available` or absent is never healthy).

[`LocalStackHealthCheckTests`](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/LocalStack/LocalStackHealthCheckTests.cs), [`FlociHealthCheckTests`](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/Floci/FlociHealthCheckTests.cs), [`FlociReadinessTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociReadinessTests.cs), and [`StartupInitScriptTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitScriptTests.cs) pin each outcome. Enabled, preloaded and health-required services need not be identical: backend provider filtering, dependency expansion and strict-loading policy affect the enabled set.

This shape arrived through an outside contribution and was reworked rather than merged as proposed. The alternatives on record in the review of [PR #8](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/8) were a second, separate health check for eager services, Aspire's `WithHttpHealthCheck`, and a hand-rolled `HttpClient` probe; the single-check-with-a-service-list design replaced them so that one resource has one health contract. Original work by Stuart Lang, credited in `42fe397`.

Do not interpret the requested list as an exact cross-image allow-list. Each
resource attaches its own `localstack_health_{resourceName}` check. The
named HTTP client and its log filters are shared per AppHost builder.

## Advertised addresses follow the caller

The package sets `SQS_ENDPOINT_STRATEGY=dynamic` and does not set
`LOCALSTACK_HOST`. In the [qualified legacy image](../../src/Aspire.Hosting.LocalStack/LocalStack/LocalStackContainerImageTags.cs),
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

`AddLocalStack` and `AddFlociForAws` each declare a named resource. Their C# entry
points take an optional hosting-options callback. The TypeScript and Go entries
take an optional options object; omitted properties keep their bound AppHost
values. Region references and container settings use the returned builder.
Polyglot workloads use Aspire's `withReference` dispatcher for both resources.

A disabled declaration returns an Aspire builder for a resource that is not
registered in the application model. The LocalStack builder methods and
`WithReference(emulator)` check `IsEnabled` before applying changes, and the
bridge auto-wires nothing without an enabled emulator.

The resource snapshots the values from the hosting callback and uses the
referenced AWS SDK region only when the snapshot has no region. The
[upgrade guide](../UPGRADING.md) explains the behavior and signature changes.

## Two backends behind one bridge

`AddLocalStack` and `AddFlociForAws` register their resources with `AwsBridge.EnsureRegistered`,
even when disabled. A builder-local singleton records the declared backends. In run mode,
the bridge always registers one builder-phase `BeforeStartEvent` subscription.
It registers the DI subscriber and hosted sentinel once, at the first enabled
declaration. Aspire dispatches the builder-phase subscription before the AWS
provisioner's DI-registered `BeforeStartEvent` handler. The order of ordinary
resource declarations does not affect the composition check. The guard
recognizes the resources that implement the bridge's internal backend contract
(`LocalStackResource` and `FlociAwsResource`). Neither backend folder references
the other; shared health-client registration (`AwsEmulatorHealthClient`) and
identity binding/validation (`AwsEmulatorIdentityBinding`) live in `Aws/`. The
bridge does nothing in publish mode.

Each backend keeps its own readiness predicate and advertised-address settings.
LocalStack probes `/_localstack/health` (plus `/_localstack/init/ready` and any mapped `WithEagerServices` status keys) and sets `SQS_ENDPOINT_STRATEGY=dynamic`.
Floci probes `/_floci/init` and requires `completed.ready == true` with no failed hooks so ready hooks
finish before dependents start, and when `WithEagerServices` is configured also verifies the deduplicated
mapped external keys report `running` in `/_floci/health`; it binds `FLOCI_BASE_URL` to its own `http`
endpoint with `KnownNetworkIdentifiers.LocalhostNetwork`, which Aspire 17.0.0
resolves to the allocated host port even inside the container's own environment
callback (`EndpointReferenceExpression.GetValueAsync` prefers `ContextNetworkID`
over the caller's container network).

In run mode, the guard first selects the single enabled backend in the model
or rejects an unsupported combination. Only after successful validation of
the composition does the bridge remove waits that target disabled emulators
and report any disabled declarations. It then calls the enabled backend's
`ValidateBeforeStart` hook if there is one. The builder phase then inserts CDK
bootstrap and wires CloudFormation before the first workload pass.

Aspire would otherwise wait for a disabled resource that was never added to
the model, even when another emulator is enabled. Other waits and Aspire's
separate display relationships remain untouched. The bridge logs the disabled
declarations and the waits it removed in one entry. Each backend supplies its
own enablement key for the message; the bridge does not use it to make decisions.

## Connection styles are written by one owner

`AwsConnectionSettings` is the only code that writes identity and endpoint
settings into an auto-wired workload. One environment callback writes the settings for the selected style. The style is
chosen once during auto-wiring, from the workload's own annotation, then the backend's
option, then the workload type.

The LocalStack.Client style carries both setting families: the `LocalStack__*`
settings and the standard `AWS_ENDPOINT_URL` and `AWS_REGION`. It is still one
style, because every value names one emulator and one region, and a .NET project
that mixes LocalStack.Client with plain AWS SDK code needs both families to
reach the emulator. What misrouted silently in 13.x was a workload whose two
families named different places: the client's service URL could name one address
while its proxy sent the request to another, and the region settings could
disagree. Which family wins when values differ is LocalStack.Client's contract
([localstack-dotnet-client#27](https://github.com/localstack-dotnet/localstack-dotnet-client/issues/27));
this package does not depend on that precedence.

LocalStack.Client 3.0.0 does not read the standard AWS endpoint or region
settings itself. Its
[`Session`](https://github.com/localstack-dotnet/localstack-dotnet-client/blob/2f19e86b6448095d57a0ee31833d630f56975d33/src/LocalStack.Client/Session.cs#L155-L167)
sets the emulator as the proxy and sets the client's region. The AWS SDK then
fills `ServiceURL` from `AWS_ENDPOINT_URL`. With an explicit endpoint, the SDK
uses `AWS_REGION` for S3 bucket location and to sign requests such as SQS instead
of taking those values from the client. Identical settings keep the proxy, URL,
signing region and bucket location in agreement.

On the LocalStack.Client 3.1 release branch, if the SDK resolves
`AWS_ENDPOINT_URL`, the client goes directly to that endpoint without the
emulator proxy and signs with `RegionName`. The identical endpoint settings
still send requests to the same emulator.

[Upstream Watch](../upstream-watch.md#live-localstackclient-identical-value-contract)
holds the measurements and tracks the identical-value contract test.

The callback first compares what is already in the environment dictionary and
throws for a conflicting credential, a foreign endpoint on the LocalStack.Client
style, or a foreign global endpoint or a LocalStack.Client proxy on the AWS SDK
style. Both styles also reject a setting that makes AWS SDKs ignore configured
endpoints. A throw from an
environment callback fails only that resource's start, before its process or
container exists. It replaces the 13.6 read-only warning: a warning that changed
nothing left the misrouting in place. The values are resolved in the consumer's
own network, the same view Aspire uses for the value that the workload receives.
The callback sees every value set before it, and a callback appended later can
still overwrite its settings; that blind spot is pinned by a test.

Endpoint values are `ReferenceExpression`s on the backend's `Edge`, never a
captured URL, so each consumer resolves its own address. The same host and port
references feed `AWS_ENDPOINT_URL`, `LocalStack__Config__LocalStackHost` and
`__EdgePort`, which is what keeps the two families identical for a host process
and for a container. Every region key comes from one `Identity.Region`, so the
SDK receives the emulator's region alongside any explicit endpoint. Two keys are
needed: the AWS SDK for .NET reads only `AWS_REGION`, and `boto3` only
`AWS_DEFAULT_REGION`.

Every auto-wired workload gets `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=false`, also
one that keeps its own endpoint, unless a `Contained` workload or a local tool chooses for itself. When the variable is `true`, AWS SDKs
skip `AWS_ENDPOINT_URL` and resolve the real AWS host. A host process inherits the
variable from the developer's shell. The Python SDK also reads the
`ignore_configured_endpoint_urls` profile field when the variable is absent, so
omitting it is not enough. .NET configuration has its own form of the same setting,
which wins for a client built from `GetAWSOptions`, so an inherited one is set to
the same value. The AppHost's own CloudFormation client sets its service
URL in code, which the variable does not affect.

A host process inherits the AppHost's environment. Without a session token in the
identity, the callback writes an empty `AWS_SESSION_TOKEN` to host processes, so
that an inherited token is not paired with the emulator's keys; the AWS SDK
treats an empty token as no token. Likewise, auto-wiring writes an empty
`AWS_PROFILE` on host processes and AWS local tools over an inherited one.
Deleting a key from the model alone cannot mask an AppHost environment value.
Without an inherited value it only deletes the key, because `boto3` and the AWS CLI
take an empty name for a profile that does not exist and stop. .NET projects and Aspire's
JavaScript apps always get the empty value: their SDKs read it as no profile, and a
launch profile or a `.env` loader that keeps existing variables, such as `dotenv`, does not
replace it.
A Python app of Aspire gets no exception: `boto3` prefers our keys to an inherited
profile, but not when the code passes the profile's name, and a Node program that the app
starts takes the profile's keys. The package does not guess the language of any other
program from its command. `AWS_DEFAULT_PROFILE`
stays: an empty `AWS_PROFILE` next to it stops the AWS CLI too, and with it alone every
SDK that was tried takes the emulator's keys. The empty `AWS__Profile` is always
written, because a workload can select a profile in its own settings file.
`AwsProfileEnvironment` inspects names only and applies the same
[profile overrides](../CONFIGURATION.md#aws-sdk-style-notes) to host processes,
AWS local tools and both kinds of poller. A poller has a second source: the AWS
integration copies the profile and region of the Lambda function's AWS SDK configuration into
the poller's event-source configuration string. The test tool resolves that
profile ahead of the credential variables, so the poller rule removes both entries.
Containers inherit nothing: without a session token they get no token key, and
every profile selection is removed from the model. Host processes and containers
use the same rule for the .NET configuration keys, which ignore case and accept
`:` or `__`.

## Auto-wire by reach

A workload reaches a real cloud only with an identity, so the rules follow what
can carry one ([ADR 0006](../adr/0006-auto-wire-by-reach-inspect-everything.md)):

- Host processes, every `ProjectResource` and `ExecutableResource`, always get a
  style. They inherit the developer's ambient identity, so leaving one out would
  let it reach the real cloud. They get no wait and no dashboard relationship: a
  wait would couple every process to the emulator's health. A .NET program is
  recognized by `IDotnetProgramResource`, which covers `AddProject`,
  `AddCSharpApp` and Aspire 17's `AddDotnetProject`, whose resource is an
  executable.
- Containers inherit nothing, so a container gets a style only on a signal: an
  emulator reference, a style annotation, an AWS SDK configuration reference, or
  being named as the target of `CloudFormationReferenceAnnotation` on an
  `ICloudFormationResource` (covering templates, imported stacks, and individual
  outputs) or `ConstructReferenceAnnotation` on an `IResourceWithConstruct` (CDK
  constructs). A bare `WaitFor(stack)` adds only a wait relationship and does not
  auto-wire a container; literal text equal to a resolved output does not either.
  Because `Aspire.Hosting.AWS` keeps both annotations and their `TargetResource`
  properties internal, guarded accessors read the target after checking the annotation's
  full name and assembly. A mismatched assembly or invalid accessor result fails closed
  before any workload starts ([Upstream Watch](../upstream-watch.md#live-internal-aws-hosting-types-recognized-by-name)).
  A container that Aspire builds from a Dockerfile is application code and needs
  no signal.
- The Lambda test tool and the API Gateway emulator are recognized by type and
  get credentials and region without an endpoint: their bundled AWS SDK signs
  custom-endpoint requests for `us-east-1`
  ([Upstream Watch](../upstream-watch.md#live-the-lambda-test-tool-bundles-an-aws-sdk-that-signs-custom-endpoint-requests-for-us-east-1)).

All workload passes skip auto-wiring Aspire's dashboard. The hidden rebuilder executable
that Aspire adds for a project is a host process and is auto-wired like any other.

## The identity sentinel

With an enabled emulator in run mode, the bridge runs the sweep to mark the
workloads it auto-wires and then inspects mount annotations on other containers for
credentials-directory mounts. It checks new workloads in both phases of
`BeforeStartEvent` and checks the full model again in a synchronous hosted
`StartAsync`, after every hosted `StartingAsync` and before Aspire's orchestrator
starts DCP. See [Upstream Watch](../upstream-watch.md#live-no-supported-hook-between-hosted-startingasync-and-dcp-start)
for the ordering mechanism and its limits.

The bridge appends one read-only environment callback to each resource that
supports environment variables, excluding the emulator. This callback runs
after the callbacks added by the sweep. The pre-orchestrator pass applies the
same poller-first workload rules to resources added after the DI pass, then
attaches the sentinel to those workloads.
This does not evaluate any environment callback, repeat provisioning, or move
or duplicate callbacks on swept workloads. The sentinel rejects model credential
and profile keys on containers outside auto-wiring, even when a
value is empty. For any workload, it checks AWS endpoint settings in the model
environment that are strings, `Uri` values, or literal-only reference expressions.
For projects and executables, it also checks a shared startup classification of
inherited endpoint settings. An environment violation stops the affected resource
before Aspire creates its container or starts its process.

Bind sources are compared without regard to case on Windows and macOS, and exactly on
Linux. Container targets and volume names are compared exactly.

The inherited endpoint settings are classified once: at the first evaluation of a host
workload's environment that reaches the sentinel, or in the hosted `StartAsync` after
every `StartingAsync` has finished, whichever comes first. All host workloads share the
result, also after a restart. Aspire copies the AppHost environment into DCP's launch
configuration later, during the orchestrator's `StartAsync`, after DCP and the
certificates are prepared. A change between those two reads can make the classification
differ from what a workload inherits. A change after Aspire's copy reaches no workload.

A model setting with the same name wins over an inherited one. An empty string clears the
inherited value. An empty literal reference expression does not, because Aspire drops it.

[What the guarantee covers](../CONFIGURATION.md#what-the-guarantee-covers) has the limits
that a user can meet.

## Azure model classification, caller isolation, and provisioner reuse

`LocalStack.Aspire.Hosting.Azure` is a separate package independent of `LocalStack.Aspire.Hosting` and `Aspire.Hosting.AWS` ([ADR 0002](../adr/0002-one-package-per-cloud.md)). It exposes `AddLocalStackForAzure` (`Aspire:Hosting:LocalStack:Azure`) and `AddFlociForAzure` (`Aspire:Hosting:Floci:Azure`), each returning a non-null resource builder with `IsEnabled` and no connection string ([ADR 0007](../adr/0007-emulators-are-endpoint-resources.md)).

- **Classification and composition guard (active).** In run mode, `AzureBridge` registers a builder-phase `BeforeStartEvent` handler and inserts `AzurePreOrchestratorGuard` before Aspire's `OrchestratorHostService`. `AzureCompositionGuard` enforces at most one enabled Azure cloud emulator per AppHost, rejects the CommunityToolkit Floci Azure resource (`FlociAzureContainerResource`) and its subclasses by exact name without matching the shared `FlociContainerResource` base (so toolkit AWS and GCP emulators remain allowed), and requires sequential hosted-service startup. Disabled waits are dropped after composition passes and logged once per run. Disabled declarations and publish mode add no container, wait, adoption marker, activation parameter, replacement credential/state service, or workload callbacks.
- **Eligibility (active).** `AzureModelClassifier` selects `IAzureResource` instances and resources carrying `AzureBicepResourceAnnotation` that are neither excluded from publish nor container-backed (`!IsContainer()`). Per-service container emulators such as Azurite (`RunAsEmulator()`) keep `IsContainer() == true` and are preserved untouched along with their child references and user health checks. A bare `EmulatorResourceAnnotation` without container backing does not conceal an eligible resource. Eligible resources receive `AzureAdoptedResourceAnnotation` in `BeforeStartEvent`, and `AzurePreOrchestratorGuard` adopts generated `AzureRoleAssignmentResource` children targeting already-adopted resources (`AzureRoleAssignmentResource.TargetAzureResource`) while still rejecting any standalone unadopted Bicep resource before orchestration.
- **Stock Aspire provisioner reuse (active).** Live measurement on both `floci/floci-az:0.20.0` and `localstack/localstack-azure:2026.12.0` confirmed that both emulators answer Aspire 17.0's full stock ARM call sequence (subscription, tenants, resource group, Storage account deployment, and `storage-roles` role assignments with a synthetic principal). Under Q43, `LocalStack.Aspire.Hosting.Azure` reuses Aspire's stock provisioner rather than re-implementing it:
  - **`LocalDeploymentState`:** Decorates public `IDeploymentStateManager` in run mode so `Azure` and `Azure:Deployments:*` stay strictly in memory per run while delegating parameter and other non-Azure sections to Aspire's underlying manager.
  - **`AzureSyntheticCredentialProvider`:** Replaces public `ITokenCredentialProvider` (regardless of declaration order) with an unsigned synthetic JWT carrying a GUID `oid` and `idtyp=app`, strictly allowlisting only the selected backend's local ARM audience and `https://graph.windows.net/.default` (for Aspire's stock `DefaultAzurePrincipalProvider`).
  - **`AzureBicepCompilerPreflight`:** Runs only for adopted Bicep resources before ARM deployment, preferring executable standalone `bicep` on `PATH` and falling back to `az` only when `az bicep version` confirms an existing installation. The probe disables Bicep update checks (`AZURE_BICEP_CHECK_VERSION=false`) and inherits the caller's proxy settings. The discard proxy is test-only. Compilation errors are never retried with the other compiler.
  - **`ArmTargetGuard` and `LocalArmDelegatingHandler`:** Waits for emulator health and backend ARM readiness in `BeforeResourceStartedEvent`, then configures Aspire's internal `DefaultArmClientProvider._options` via .NET 10 `[UnsafeAccessor]` ([Upstream Watch](../upstream-watch.md#live-aspires-azure-arm-client-options-are-internal-to-defaultarmclientprovider)) and verifies fail-closed that `ArmClientOptions.Environment.Endpoint` matches the selected local HTTPS emulator before any ARM request leaves the host. `LocalArmDelegatingHandler` blocks non-local outbound requests, validates redirects with `AzureEndpointTranslator.ValidateRedirectTarget`, and validates/translates URI strings in terminal `Succeeded` deployment outputs, including strings inside objects and arrays, before `BicepProvisioner` publishes outputs or completes `ProvisioningTaskCompletionSource`.
  - **`AzureProvisioningObserver`:** Observes each adopted resource's current `ProvisioningTaskCompletionSource` in `BeforeResourceStartedEvent`. On a fault (attributing dependent faults to the originating deployment owner), it logs only the resource name, backend display name, and sanitized cause (never raw provider `ErrorCode`, response body, headers, or tokens), preserves outputs from earlier successful resources, sets `Environment.ExitCode = 1`, and calls `IHostApplicationLifetime.StopApplication()`. Stopping during an in-flight deployment ends the host promptly with empty outputs ([Upstream Watch](../upstream-watch.md#live-stopping-the-apphost-does-not-cancel-aspires-in-flight-azure-deployment)).
- **Floci Azure workload identity, caller-scoped CA trust, container endpoint translation, health isolation, and sentinel (active).** `AddFlociForAzure` configures `floci/floci-az:0.20.0` with `FLOCI_AZ_TLS_ENABLED=true`, `FLOCI_AZ_PORT=10000` (in `Azure.Storage.Common`'s `PathStylePorts`), `FLOCI_AZ_HOSTNAME=<resourceName>`, and a per-run, per-resource cryptographically random Managed Identity header secret (`FLOCI_AZ_SERVICES_MANAGED_IDENTITY_APP_SERVICE_HEADER_SECRET`). This package never logs the secret; like every Aspire resource secret, it is part of the participating resources' environment in the resource snapshot the dashboard receives, where the dashboard masks environment values by default. `AzureWorkloadAutoWire` (invoked from `AzureBridge` and `AzurePreOrchestratorGuard`) scopes wiring strictly to Azure-path workloads — those with an explicit emulator reference (`WithReference(emulator)`) or a `ResourceRelationshipAnnotation` of type `"Reference"` whose target or any ancestor along a cycle-safe `IResourceWithParent` walk is adopted or the emulator. Azurite-only, wait-only (`WaitFor` without a reference), and unrelated workloads are untouched. A workload that consumes an adopted Azure output only through a deferred `WithEnvironment(ctx => ...)` or `WithArgs(ctx => ...)` callback carries no `Reference` relationship and is not wired automatically; to opt in, call `WithReference(azureEmulator)`.
  - On Floci Azure-path workloads, `AzureWorkloadAutoWire` adds a wait on the Floci container and subscribes to `BeforeResourceStartedEvent`. Because `BeforeStart` hooks run before `ApplicationOrchestrator` subscribes `WaitFor`, the handler explicitly awaits `ResourceNotificationService.WaitForResourceHealthyAsync(floci.Name, WaitBehavior.StopOnResourceUnavailable, ct)` before fetching `/_floci/tls-cert`.
  - Sets `AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential`, `IDENTITY_ENDPOINT` (a `ReferenceExpression` resolving to `https://127.0.0.1:<allocatedPort>/msi/token` on host workloads and `https://<resourceName>:10000/msi/token` on container workloads), and `IDENTITY_HEADER`.
  - **Container-network endpoint translation:** For Floci container workloads, `AzureWorkloadAutoWire` wraps deferred `IValueProvider` entries whose reference graph targets an adopted `AzureBicepResource` with `FlociContainerEndpointValueProvider`, preserving `IValueWithReferences` dependency tracking while rewriting the host-view `https://127.0.0.1:<allocatedPort>` authority to `https://<flociName>:10000`.
  - **Adopted Storage child health check isolation:** `AzureAdoptedHealthCheckPostConfigure` replaces only `<child>_check` registrations belonging to adopted Azure resources — using `FlociStorageChildHealthCheck` (local Floci MSI + scoped CA trust) on Floci Azure and `LocalStackAzureUnsupportedHealthCheck` (non-fallback unhealthy diagnostic) on LocalStack Azure — while preserving Azurite and neighboring user checks.
  - **Caller-scoped CA trust:** Supported Linux host workloads (`ProjectResource` via `AddProject` and `ExecutableResource` via `AddExecutable`/`AddDotnetProject`) receive Floci's `CertificateAuthorityCollection` via `WithCertificateAuthorityCollection`. Attaching Floci's CA puts the workload under Aspire's certificate trust configuration: Aspire then sets `SSL_CERT_DIR` (and `SSL_CERT_FILE` under `Override`/`System`), replacing raw model environment values. On a machine with a trusted Aspire developer certificate, Aspire already does this without the package. To keep custom CA material, add it through `WithCertificateAuthorityCollection` or Aspire's certificate trust callback (`WithCertificateTrustConfiguration`) rather than raw environment values:
    - Default `CertificateTrustScope.Append` appends Floci's CA directory to ambient `SSL_CERT_DIR` (or Linux system directories) and preserves `SSL_CERT_FILE`.
    - Explicit `CertificateTrustScope.Override` and `CertificateTrustScope.System` scopes are preserved and still include Floci's collection, replacing both `SSL_CERT_DIR` and `SSL_CERT_FILE`.
    - Explicit `CertificateTrustScope.None` stays `None`, does not attach Floci's collection, and emits a startup warning that Floci's per-run CA will not be trusted by that workload.
    - Windows `.NET` projects are disabled by Aspire (`CertificateTrustScope.None`); Windows plain `AddExecutable("dotnet", ...)` workloads (Schannel), macOS `.NET` host processes (Apple Keychain/SecTrust), and unsupported non-`ProjectResource`/non-`ExecutableResource` host types are skipped by this package with a one-time startup warning naming the workload and actual reason. Machine and user certificate stores are never modified.
    - Container workloads receive the per-run CA bundle (`0755` directory, `0644` PEM file on Unix so non-root containers can read it) via a read-only bind mount and `SSL_CERT_FILE` (logging a warning if an existing `SSL_CERT_FILE` is replaced); `FlociAzureCaBundleLifetime` removes the temp directory on host stop.
    - All workloads share one CA fetch and one bundle write per Floci start. A cancelled caller does not cancel it for the others, and a failed one is retried by the next caller. The bundle is written to a temporary name and then renamed. Floci's `BeforeResourceStartedEvent` discards the previous CA, because Floci creates a new one each time its container starts. The same event makes the next deployment build a new ARM transport with the new CA. Replaced certificates are not disposed, because Aspire may still be reading them.
  - Masks competing ambient `AZURE_*` identity keys with empty strings on Azure-path host executables/projects and removes them on Azure-path containers while leaving AWS and Azurite settings untouched. On LocalStack Azure-path host executables/projects and containers, empty overrides mask ambient `AZURE_*` keys from the host or the image that are not explicitly set in the model. On every LocalStack Azure-path workload, `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential` is set when the model has no selector or a blank one. It is set after the sentinel ran, so the sentinel still rejects that value when a user selects it. Inherited process environment is masked only on Azure-path host executables/projects where the mask runs.
  - Appends a read-only `AzureIdentitySentinel` environment callback **only** to Azure-path workloads, rejecting `EnvironmentCredential`, `prod`, developer-fallback credential selectors, non-empty `AZURE_CLIENT_SECRET` / ambient Azure identity keys on host and container workloads, and public Azure endpoints. It reads known values and the fixed text of expressions, and never waits for a value ([what it can read](../CONFIGURATION.md#what-the-azure-identity-sentinel-can-read)). For host executables/projects that inherit the AppHost environment, the sentinel also rejects a disallowed inherited `AZURE_TOKEN_CREDENTIALS` unless shadowed by an explicit model key using platform key comparison (ordinal on Linux/macOS, ordinal-ignore-case on Windows).
  - `FlociAzureCaTrust` enforces chain and hostname verification against only Floci's per-run CA via `X509ChainTrustMode.CustomRootTrust` while disabling revocation checking (`X509RevocationMode.NoCheck`) to avoid public revocation lookups and failures on Floci's CDP/OCSP-free self-signed certificate ([Upstream Watch](../upstream-watch.md#live-floci-azure-per-run-certificates-publish-no-crl-or-ocsp-endpoints)).
- **LocalStack Azure container, ARM reuse, sentinel, and known MSI gap.** `AddLocalStackForAzure` configures `localstack/localstack-azure:2026.12.0` on port `4566` with `LOCALSTACK_HOST` set to its host port (the emulator answers ARM only for the authority it advertises), `LOCALSTACK_AUTH_TOKEN` activation (`WithAuthToken` or configuration), health check on `/_localstack/health`, composition guard, stock ARM provisioner reuse (with loopback-dialing HTTPS transport preserving `azure.localhost.localstack.cloud` SNI and standard TLS validation), adopted health-check isolation (`LocalStackAzureUnsupportedHealthCheck`), and read-only `AzureIdentitySentinel` inspection. No workload OAuth or fake Managed Identity endpoint is wired for LocalStack Azure: on `2026.12.0`, `/msi/token` returns `404` and `EnvironmentCredential` performs MSAL instance discovery to `login.microsoftonline.com` with no environment opt-out ([Upstream Watch](../upstream-watch.md#live-azurecore-environmentcredential-performs-msal-instance-discovery-without-an-environment-opt-out)).
