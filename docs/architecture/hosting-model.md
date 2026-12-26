# Hosting Model

Date: 2026-12-23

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

**What happens to a resource that is added late.** Most AppHosts declare everything before `Build()`, and the order does not matter. A resource that an event
handler adds is seen in a later pass:

| Added | A workload | A CloudFormation or CDK stack |
| --- | --- | --- |
| by a handler of `BeforeStartEvent` on the builder that is registered after the emulator | wired in the DI phase | refused, and the AppHost stops |
| after the DI phase, before the orchestrator starts | wired in the last pass | refused, and the AppHost stops. When the emulator is declared before the first AWS resource, AWS may have started on this stack already |

A stack cannot be wired late, because AWS takes its list of stacks, and the CDK bootstrap has its place in the order, in the builder phase. AWS would provision a
stack that we missed with the developer's identity.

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

The current LocalStack image does not run without a token. The package stops the emulator before a container exists and says what to do. The
[guide](../CONFIGURATION.md#where-to-put-the-activation-token) has the three places for a token and their order.

### Why the token check is so late

One of the three places is `WithEnvironment` on the emulator, and nobody can read it while the model is built. Aspire keeps a literal value in a private field, and
for a parameter or an expression it keeps only a callback. The value exists when Aspire evaluates the environment of the container. So the check is itself an
environment callback, and it has to run after the callbacks of the AppHost. The package adds one per emulator, as late as the start of the resource allows:

- **Most resources:** at their first `BeforeResourceStartedEvent`. On a normal start, a restart and a later explicit start, this event comes before the evaluation.
- **A resource with explicit start:** at its `ResourceEndpointsAllocatedEvent`. For a *persistent* one, Aspire creates the container and evaluates the environment
  when the application starts, without a start event. The allocation event comes once per run, after every `BeforeStartEvent` subscriber and before any
  container. Aspire 17.0 has no public API that says whether a resource is persistent in the end, so every resource with explicit start takes this way.

Only the parameter `<name>-auth-token` is created earlier, at `BeforeStartEvent`, because it has to be in the model before the start.

### What the callback does

**With `WithAuthToken` or configuration,** it writes that token. When the environment already holds a value from `WithEnvironment`, it replaces it and writes one
warning per start to the log of the resource. It uses `ResourceLoggerService` for that, because the first evaluation of a start is Aspire's search for
dependencies, which has no logger and whose result Aspire keeps. A restart evaluates again, so a `BeforeResourceStartedEvent` handler lets the warning
appear again.

**Without them,** it looks at the image. Only the current image, without a registry or with `docker.io` or `index.docker.io`, needs a token. If there is none, the
callback throws. Aspire logs the error, marks the resource `FailedToStart` and creates no container; `StartAsync` returns. For the legacy image and other
images the package adds no callback at all, so that Aspire keeps the settings that it has already collected.

The image that counts is the one that Aspire prepares. A hosted service reads it after `BeforeStart` and after every `StartingAsync`, directly before the
orchestrator. A change during the allocation of endpoints or before a restart changes neither the prepared container nor the answer.

### What the check cannot see

- **A `WithEnvironment` value that is added after our callback.** With `WithAuthToken` or configuration, this value then overwrites the token of the package.
  Without them, on the current image, the start fails before the value is applied. "After" means:
  - without explicit start: a `BeforeResourceStartedEvent` handler that was registered after ours;
  - with explicit start: anything after the endpoints are allocated, such as a later handler of the allocation event, a `BeforeResourceStartedEvent` handler, or the
    `ConnectionStringAvailableEvent` handler of another resource. For a persistent one, the container exists by then, so the late value counts only at the next
    evaluation, for example a restart.
- **An image that another hosted service changes** in its `StartAsync`, between our reading and Aspire's preparation.

[`ActivationGuardStartupTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/ActivationGuardStartupTests.cs) and
[`ActivationOverrideWarningTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/ActivationOverrideWarningTests.cs) hold this on real starts.

## The CDK asset uploader is redirected through AWS SDK hooks, not process environment

In `Aspire.Hosting.AWS`, CDK file-asset upload runs before CloudFormation and constructs its own STS and S3 clients, separate from the CloudFormation client this package already routes. Without our code, those clients take real AWS credentials, or an expired SSO profile that breaks the deployment.

In `Aspire.Hosting.AWS` 17.0.0 the upload [finds no files](../upstream-watch.md#live-aspirehostingaws-does-not-upload-the-files-of-a-cdk-stack), so the redirect has nothing to do until that is fixed.

The fix sets `AWSConfigs.AWSCredentialsGenerators` so those clients receive the emulator's credentials, and pairs it with a runtime-pipeline customizer for their endpoints (`CdkCredentialsOverride` and `CdkAssetUploadRedirect` in `Aws/Cdk/`). The [redirect preserves a non-empty service URL that differs from the SDK's ambient endpoint](../upstream-watch.md#live-cdk-asset-uploads-are-redirected-through-process-global-aws-sdk-hooks). Both hooks are process-global, and the customizer stays in `RuntimePipelineCustomizerRegistry.Instance` for the life of the process, beyond the AppHost that registered it. The rejected alternative, written down in [issue #29](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/29)'s own proposed direction, was to set `AWS_*` process environment variables for the duration of the upload. That would have worked and was discarded deliberately: process-wide environment mutation from inside a hosting integration leaks into every other client in the AppHost, including ones the user configured on purpose, and it cannot be scoped to the two clients that need it.

Origin: `8fd8c99`, closing issues #29 and #30.

## Healthy means the edge responds and the ready stage succeeded

The health check asks LocalStack's edge endpoint whether it is up, then reads `/_localstack/init/ready`. The resource is healthy only when that endpoint reports `completed: true` and every ready-stage script reports `SUCCESSFUL`; an empty script list counts as complete. A `200` from `/_localstack/health` is not enough on its own: on the qualified legacy image, that endpoint can return `200` while scripts are still running or after one fails. A failed script keeps the resource unhealthy and names the script, so `WaitFor(localstack)` dependents keep waiting.

Both AWS backends also support required services (`WithEagerServices`). The values of `AwsEmulatorService` and the names that each emulator uses for them are
generated from the AWS Service Ledger under `catalog/`, so the package does not need LocalStack.Client for them. Before the start, the backend

- compares the image with the version that the generated map is for. A mirror, a digest, another tag or a custom image is refused, because the map could be wrong
  for it;
- refuses a service that this version does not have, or whose state Floci does not report.

After the start, every required service has to report `running`. LocalStack gets the list in `SERVICES` with `EAGER_SERVICE_LOADING=1`, and switches off every service that is
neither in the list nor needed by one of them. Floci gets nothing, because its services run already.

[`LocalStackHealthCheckTests`](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/LocalStack/LocalStackHealthCheckTests.cs), [`FlociHealthCheckTests`](../../tests/Aspire.Hosting.LocalStack.Unit.Tests/Floci/FlociHealthCheckTests.cs), [`FlociReadinessTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociReadinessTests.cs), and [`StartupInitScriptTests`](../../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitScriptTests.cs) pin each outcome.

One check with a list of services was chosen over a second check for them, Aspire's `WithHttpHealthCheck` and an `HttpClient` of our own, so that one resource has one health contract ([PR #8](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/8), original work by Stuart Lang).

Each resource has its own check, `localstack_health_{resourceName}`. The named HTTP client
and its log filters are shared per AppHost builder.

## The dashboard asks the emulator what it holds

`EmulatorInventoryRows` is a hosted service that asks every five seconds, and only while the emulator is healthy. It waits for nothing and nothing waits for it, so a listing that hangs or
fails changes neither the start of an app nor the health of the emulator. It ends with the AppHost. In publish mode, with the emulator off or with `ShowResources=false`, it is not registered.
[ADR 0008](../adr/0008-emulator-inventory-and-command-access.md) says why there is one row for each service.

- **The two emulators need two ways.** Floci lists everything through AWS Resource Explorer, but only in its default region and with the resources of all regions in the answer. LocalStack does
  not have Resource Explorer, so `LocalStackInventory` asks seven services one by one. A question starts a service on LocalStack, so it asks only services that `/_localstack/health` reports
  as `running`.
- **The requests are plain HTTP.** AWS clients for seven services would be seven more packages for every user. The emulators read the region and the account from the `Authorization` header and
  do not check the signature, so the header has none.
- **Only list operations are called.** They return names, never the value of a secret or a parameter.
- **Azure needs one way for both emulators.** ARM lists the resources, but on Floci not the queues and tables of a storage account. So `AzureInventory` asks each account itself, with a token
  of the emulator's managed identity and over the transport that reaches only the emulator.
- **The seven services are resources in the model.** The command line and agents see only those. Rows for other Floci services exist only in the dashboard, because Aspire takes no new
  resource into the model after the start.

## A warning stands in the log of a resource

`aspire run` does not show the log of the AppHost: it goes into a file under `~/.aspire/logs`. With the CLI installed, `dotnet run` on an AppHost does the same. So a warning for the
developer goes into the log of the resource that it is about, and also into the log of the AppHost for everybody who starts without the CLI.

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
the other; shared health-client registration (`AwsEmulatorHealth`) and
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
takes the S3 bucket location and the region to sign with from `AWS_REGION` and not
from the client, in `AWSSDK.Core` 4.0.100.5 and later. Older versions
[can differ](../CONFIGURATION.md#aws-sdk-style-notes). Identical settings keep the proxy, URL,
signing region and bucket location in agreement.

On the LocalStack.Client 3.1 release branch, if the SDK resolves
`AWS_ENDPOINT_URL`, the client goes directly to that endpoint without the
emulator proxy and signs with `RegionName`. The identical endpoint settings
still send requests to the same emulator.

[Upstream Watch](../upstream-watch.md#live-localstackclient-identical-value-contract)
says what happened in our measurements when the values differed.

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
treats an empty token as no token.

A host process also inherits the developer's AWS profiles, through its environment and through
`~/.aws`. Hiding the selected name is not enough: a program can name another profile, and
`boto3` and the AWS CLI stop at an empty name. So `EmulatorAwsFiles` writes a config and a
credentials file with one profile, `default`, that holds the emulator's identity, and
`AwsProfileEnvironment` points every host process, AWS local tool and poller at them. The rule
does not depend on the language of the program. Both `AWS_PROFILE` and `AWS_DEFAULT_PROFILE`
are written, because `boto3` prefers the second one. The files are in Aspire's store, which
names them by their content: the same identity gives the same file, so nothing has to be deleted. The
store does not look into a file that exists, so the package restores one that a program has changed. Two AppHosts
that start at the same moment [take turns](../upstream-watch.md#live-two-apphosts-cannot-create-the-same-generated-file-at-once),
because the store has no lock. A folder for each run would need none, but its new path would restart a program that Aspire keeps with
`WithPersistentLifetime` at every start of the AppHost.

A workload that names one of the files itself is refused, because a profile that a program
names wins over the keys in the environment. Only `Contained` keeps such a file; it has no endpoint of
the emulator, so [a program that needs a real account](../CONFIGURATION.md#your-own-aws-profiles)
can use it. The package then writes no region either: the AWS tools prefer `AWS_REGION` over the region of a profile, so a real deployment
would go to the region of the emulator. The keys of the emulator stay, because real AWS refuses them when the program forgets to name its profile. An empty `AWS__Profile` is always
written too, because a .NET workload can select a profile in its own settings file, and on Windows
the .NET SDK looks for it in the store of the AWS Toolkit first. A poller has a second source: the AWS
integration copies the profile and region of the Lambda function's AWS SDK configuration into
the poller's event-source configuration string. The test tool resolves that
profile ahead of the credential variables, so the poller rule removes both entries.
Containers inherit nothing: without a session token they get no token key, and
every profile selection is removed from the model. Host processes and containers
use the same rule for the .NET configuration keys, which ignore case and accept
`:` or `__`.

## Auto-wire by reach

A workload reaches a real cloud only with an identity, so the rules follow what
can carry one ([ADR 0006](../adr/0006-auto-wire-by-reach-inspect-everything.md)). `AwsWorkloadAutoWire` applies them, and each rule is a class of its own in
`Aws/AutoWire/`:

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
  full name and assembly. A mismatched assembly or invalid accessor result stops the
  AppHost before any workload starts ([Upstream Watch](../upstream-watch.md#live-internal-aws-hosting-types-recognized-by-name)).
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

## Azure: Aspire deploys, and the package aims it at the emulator

`LocalStack.Aspire.Hosting.Azure` is a package of its own, without a dependency on the AWS package ([ADR 0002](../adr/0002-one-package-per-cloud.md)). It does not
deploy anything itself. Aspire has a provisioner for Azure, and the package makes it work against the emulator
([ADR 0004](../adr/0004-adopt-azure-resources.md)). `AzureBridge` is the entry point. It does nothing when you publish. When the emulator is off, it only removes the waits for it and
logs that.

Aspire's provisioner, the health checks of Storage and the apps each have a way to real Azure of their own. The sections below take them one by one.

### Which resources the emulator takes over

**Without our code,** Aspire deploys every Azure resource of the model to real Azure.

In the builder phase of `BeforeStartEvent`, the package marks each Azure resource that Aspire would deploy (`AzureModelClassifier`). Two kinds are left alone: a resource
that is not published, and one that already runs in a container, such as Storage on Azurite. Aspire's `EmulatorResourceAnnotation` alone does not count, because it
does not prove that a container exists.

**A resource that is added late** gets a second look directly before the orchestrator starts (`AzurePreOrchestratorGuard`):

- Aspire itself adds role assignments after our first pass. One that belongs to a marked resource is marked too.
- Any other Azure resource without a mark stops the AppHost.
- An app that was added late is wired like the others.

**What must stay true:** when the orchestrator starts, every Azure resource that Aspire would deploy has the mark. This is also why the package refuses hosted services
that start concurrently: Aspire could start before this check has finished.

There can be only one Azure emulator ([ADR 0003](../adr/0003-one-emulator-per-cloud-no-hybrid.md)). The CommunityToolkit's Azure emulator is recognized by its exact name,
because its base class is shared with the toolkit's AWS and GCP emulators, which are allowed.

### What stops a deployment from reaching real Azure

**Without our code,** Aspire's provisioner calls `management.azure.com` with the login of the developer. The package replaces four things:

1. **The login.** `AzureSyntheticCredentialProvider` takes the place of Aspire's public credential provider. It makes an unsigned token on the machine. It answers only
   for the emulator and for the one other scope that Aspire asks for, to find out who is signed in. Every other scope is an error.
2. **The address.** Aspire has no public option for it, so `ArmTargetGuard` sets an
   [internal field](../upstream-watch.md#live-aspires-azure-arm-client-options-are-internal-to-defaultarmclientprovider). It then reads the address back and compares it
   with the emulator, again before every deployment. If a new Aspire version has no such field, there is no deployment.
3. **Every request.** `LocalArmDelegatingHandler` sits in the transport. It lets a request pass only to the host and port of the emulator, and no redirect to anywhere else.
   **What must stay true:** the transport below it does not follow redirects itself (`AllowAutoRedirect = false`). Otherwise the handler sees only the last answer.
4. **The results.** The outputs of a deployment become the connection strings of your apps. The same handler reads them before Aspire publishes them, also inside objects
   and lists, and every address inside a connection string. **An address passes only when we can say why it ends at the emulator.** LocalStack gives out names under its own one, and the port
   has to be the one of this emulator. No service is named there, so a service on another port is refused. Floci gives out the public names of Azure. `AzureEndpointTranslator` turns those
   of Storage and of each service in its table into Floci's address, and the name has to be the one of the deployed resource. A service gets into the table together with a container test
   that uses it. Every other address ends the deployment.

**It does not check every output.** It checks one when the name ends in `Endpoint`, `Uri` or `Url`, or when the text contains `://` or one of the four parts of Azure host
names in `LocalArmDelegatingHandler`. That includes bare host names under `windows.net`, such as the address of a SQL server. A bare host name of another Azure service passes, for example `myregistry.azurecr.io` or
`myhub.service.signalr.net`, and an app that gets it calls that address.

`AzureProvisioningObserver` checks four things before each deployment, in this order: is there a Bicep compiler, is the emulator healthy, can we
reach it (on Floci its certificate is read, on LocalStack only the port has to be known), is the address right. After a restart of the emulator it builds a new transport, because Floci has a new certificate then.

**The saved state of real deployments stays out of it.** Aspire keeps the state of Azure deployments in the user secrets. Reading it could make a local run skip a
deployment, and writing it would damage the developer's real one. `LocalDeploymentState` keeps the two sections for Azure in memory. Parameters and everything
else still go to Aspire's store.

### Why a failed deployment ends the AppHost

Aspire starts the deployment after `StartAsync` has returned, so nobody can catch the failure. The observer watches the task of each deployment. When one fails, it logs the
resource and the cause, sets the exit code to 1 if it was 0, and stops the host. For a refused request, the
cause has only the status code or a sentence of our own, because the answer can hold a secret. For a refused address, it names the output or the redirect, with host, port and path. Aspire's own log of the
resource can hold more.
When a deployment fails only because another one did, only the first is reported. Outputs that were published before stay published.

If the AppHost stops during a deployment, Aspire
[does not cancel it](../upstream-watch.md#live-stopping-the-apphost-does-not-cancel-aspires-in-flight-azure-deployment), and no outputs are published.

### Which Bicep compiler is used

Aspire chooses the compiler and runs it: `bicep` from the `PATH`, otherwise `az`. An `az` without Bicep would download it without a question. `AzureBicepCompilerPreflight`
looks first, and stops the deployment when there is neither, or only such an `az`. When a file does not compile, the other compiler is not tried. Nothing is checked in an
AppHost without Bicep resources.

**What must stay true:** both look in the same places and in the same order. If they differ, Aspire can call an `az` that we have not checked.

### How an app signs in on Floci

**Without our code,** `DefaultAzureCredential` tries one login of the developer after the other and gets a real token.

The package gives the app the managed identity of Floci: `AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential`, `IDENTITY_ENDPOINT` and `IDENTITY_HEADER`. The header holds a secret
that is random for every run. The package never logs it; Aspire's dashboard gets it with the environment of the resource and hides it. The `AZURE_*` identity of the
machine is emptied for a program and removed for a container (`WorkloadIdentity`).

**Which apps:** those with a reference to the emulator, or to a marked resource or a child of one (`AzureWorkloadAutoWire`). A resource that is used only inside a
callback leaves no trace in the model. The app then needs `WithReference(emulator)`.

**A program without a reference loses the login of the developer.** Azure has no variable that moves a program to the emulator, so it cannot be
[wired](#auto-wire-by-reach) as on AWS. `AzurePreOrchestratorGuard` therefore gives it `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential`, and empties the inherited
identity keys, so that `DefaultAzureCredential` finds nothing. A value that the AppHost sets on the program wins, and nothing here stops a program. A container without a
reference is left alone, because it inherits nothing from the developer.

**Two addresses.** The outputs of a deployment hold the address that works on the machine. For a container, `FlociContainerEndpointValueProvider` wraps each value that
comes from a marked resource and replaces the address when the value is read. It does that for environment variables, not for the arguments of the container. It passes on the references of the value, so that Aspire still knows what the
container depends on. Floci listens on port 10000 in the container, because the Azure SDK accepts an account name in the path only on certain ports.

### Why an app needs Floci's certificate, and who gives it

The app calls Floci over HTTPS, for the login and for the data, and refuses a certificate that it does not know. When the machine trusts Aspire's developer certificate,
`FlociAzureDeveloperCertificate` lets Floci serve that one. Otherwise Floci makes a new certificate authority each time its container starts. In both cases
**the package gives the certificate to each app that it wires,** and never changes the certificate stores of the machine or the user:

- **A program on the machine and a container** get it through Aspire's `CertificateAuthorityCollection`. Aspire writes the file and sets `SSL_CERT_DIR`. .NET, Go and OpenSSL read this
  variable; Node and Java do not. Aspire puts the file into a container when it creates it, so a container that exists before Floci has a certificate has none until its next start.
- **A .NET program on Windows or macOS** is the exception. It trusts only the stores of the system, so the developer certificate works there without any help. Without
  it, the program gets a warning [in its own log](#a-warning-stands-in-the-log-of-a-resource).

A container calls Floci by the name `<resource>.dev.internal`, which Aspire gives every container in its network. The developer certificate has that name and
not the bare name of the resource.

The [guide](../CONFIGURATION.md#certificates-on-floci-azure) says what this means for certificates of your own.

**When:** before an app starts, the package waits until Floci is healthy and then reads the certificate. It waits itself, because Aspire's own `WaitFor` is not active yet at this
point. All apps share one download per start of Floci. An app that is canceled does not cancel the download for the others, and a failed download is
tried again for the next app.

**When Floci starts again,** the old certificate is forgotten first. The replaced objects are not disposed, because Aspire can still be reading them for an app that is
starting.

The requests of the package itself trust only this certificate and check the host name. They do not ask whether it was revoked, because
[Floci publishes no such list](../upstream-watch.md#live-floci-azure-per-run-certificates-publish-no-crl-or-ocsp-endpoints).

### The health checks of Storage

Aspire's health check of `AddBlobs` and `AddQueues`, of a container or queue in them, and of a Kusto cluster and its databases signs in with `DefaultAzureCredential` inside the AppHost: that is a real login.
`AzureAdoptedHealthCheckPostConfigure` replaces these checks for marked resources and their children, and no other check. The new one asks the emulator, with a token of the emulator.

On a type that always has a check from Aspire, the check named `<resource>_check` is replaced, whatever library creates it. On another child, such as tables, the user can take that name. There the check is
replaced only when it comes from `Aspire.Hosting.Azure*` or `HealthChecks.Azure.*`, so that a check which a newer Aspire adds cannot sign in either. Any other resource that is deployed
itself, such as a key vault, has no check from Aspire, and one of the user stays.

### The Azure sentinel

`AzureIdentitySentinel` is a read-only environment callback on every app that the package wires. It runs after the settings that the app has at that moment. **What an event handler
adds later is not checked, and can overwrite the settings of the package.**

It stops the app when it finds a public Azure address, an identity from the `AZURE_*` settings, or a choice of credential that could end at a real login. For a program it also looks at
`AZURE_TOKEN_CREDENTIALS` in the shell of the AppHost. On Floci, only the address is left to find: the package has already replaced the identity and the choice by then, and
does not refuse them. The sentinel never waits for a value; the guide lists [what it can read](../CONFIGURATION.md#what-the-azure-identity-sentinel-can-read).

### LocalStack Azure: a forwarder for the sign-in

The image answers a deployment only for the host and port that it advertises, so the package sets `LOCALSTACK_HOST` to the port on the machine. The requests of the
provisioner go to `127.0.0.1` and keep the name `azure.localhost.localstack.cloud`, so that the usual check of the certificate works.

The image gives out managed identity tokens at `/metadata/identity/oauth2/token`, but only when the request is addressed to `169.254.169.254`. Under the name and
port that the machine can reach, it answers 404. `LocalStackAzureIdentityForwarder` puts a script into the container that LocalStack runs while it starts. The script listens
on a port of its own and passes a request on with the right address. It makes no token and checks nothing, so it is not an identity provider
([ADR 0004](../adr/0004-adopt-azure-resources.md#authentication-and-authorization)). [Upstream Watch](../upstream-watch.md#live-localstack-azure-gives-out-no-managed-identity-token-under-its-own-name)
says when it can go.

An app that selects no credential itself gets `ManagedIdentityCredential` and the address of the forwarder, after the sentinel has run. The sentinel therefore still
refuses `EnvironmentCredential` when the user selects it: it
[asks a public Microsoft address](../upstream-watch.md#live-localstack-azure-gives-out-no-managed-identity-token-under-its-own-name) before it uses its values.

The storage names of the image point to `127.0.0.1`, and in a container that is the container itself. A container of an app starts after the deployment, so the names are known by then: it gets
one `--add-host` entry for each, with the address of LocalStack's container. The script gives out that address, so the package never asks the container runtime. It looks up
the name that only Aspire's own network knows, because the container can be in several networks. The names answer only on the advertised port, so `GATEWAY_LISTEN` holds that port as well.

The health check of a storage resource is the same class for both vendors. Each vendor only says how to ask for a token and how to connect. On LocalStack the check needs no forwarder, because
its transport connects to the emulator whatever the address says.
