# Upstream Watch

Date: 2026-11-28

Defects that live in upstream code, not in this package. Each entry records the evidence, what this repository does in the meantime, and the trigger that closes it. A workaround here is a holding position with an exit, never a design.

## Live: Internal AWS hosting types recognized by name

The AWS hosting integration declares its
[`CloudFormationReferenceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationReferenceAnnotation.cs#L6-L13),
[`SDKResourceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/SDKResourceAnnotation.cs#L5-L11),
[`SQSEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/Lambda/SQSEventSourceResource.cs#L6-L8),
and [`DynamoDBStreamsEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/Lambda/DynamoDBStreamsEventSourceResource.cs#L6-L8)
as internal types. Their concrete types cannot be referenced directly; the pollers'
public `ExecutableResource` base also describes unrelated executables.

The package recognizes the CloudFormation annotation and pollers by exact ordinal
full name. Its table also pins the SDK annotation name; it does not currently use
that name for routing. [`AwsUpstreamTypesTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsUpstreamTypesTests.cs)
checks all four names against the pinned AWS assembly, the annotation and executable
shapes, and matching behavior. Run it when updating the AWS hosting dependency.
The missing public seam is tracked as a draft under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream);
filing it needs owner approval.

**Removal condition:** a public marker or seam in `Aspire.Hosting.AWS` that passes
the same recognition and shape contract. Replace name recognition and update the
contract test to exercise that public seam.

## Live: Slopwatch config does not set the failure threshold or scan exclusions

Slopwatch.Cmd **0.5.0** ([configuration schema](https://github.com/Aaronontheweb/dotnet-slopwatch/blob/9827bcf940c555f16298980b7b2af9d205f9ece0/src/Slopwatch/Configuration/SlopwatchConfig.cs#L12-L34), [CLI options](https://github.com/Aaronontheweb/dotnet-slopwatch/blob/9827bcf940c555f16298980b7b2af9d205f9ece0/src/Slopwatch.Cmd/Commands/AnalyzeCommand.cs#L30-L40)) loads `.slopwatch/config.json` but ignores `failOn`, `exclude` and `excludePatterns`. With a new warning, plain `analyze` exited 0; the CLI warning threshold produced exit 1. Only CLI exclusions removed findings in the test `external/` and `artifacts/` directories.

**Current handling:** `LocalStack.Tools check-source` calls the manifest-pinned tool with the repository policy and returns its exit status. [Aaronontheweb/dotnet-slopwatch#168](https://github.com/Aaronontheweb/dotnet-slopwatch/issues/168) tracks support for both settings.

**Closing trigger:** when a released Slopwatch reads both the threshold and path exclusions from repository config, repeat the warning-only and excluded-path controls with plain `dotnet slopwatch analyze`. If those pass, move the policy into config and remove the wrapper.

## Live: the Lambda Test Tool bundles an AWS SDK that signs custom-endpoint requests for `us-east-1`

**Effect on this repository.** The Lambda Test Tool's DynamoDB Streams poller cannot reach a region-scoped emulator outside `us-east-1`, because LocalStack namespaces resources per signing region. The Lambda playground is therefore pinned to `us-east-1`, and that pin is upstream-blocked state rather than a solution.

**Root cause — two bugs, chained.** `Amazon.Util.Internal.RegionFinder` fuzzy-parses the signing region out of the endpoint hostname. For any host it cannot parse — every custom or local endpoint, LocalStack and `localhost:4566` included — it returned a hardcoded `us-east-1` and never consulted `RegionEndpoint`, `AWS_REGION`, or the profile. A second, earlier bug compounded it: through Core 4.0.7.4, reading `ClientConfig.ServiceURL` invoked its own setter while auto-resolving `AWS_ENDPOINT_URL*`, and that setter nulls `regionEndpoint` — so merely reading the property wiped an independently correct region. That one was fixed in Core 4.0.7.5 by [PR #4417](https://github.com/aws/aws-sdk-net/pull/4417).

**The signing bug has flip-flopped.** It was fixed in Core 4.0.9.4 by falling back to `FallbackRegionFactory` (environment, then profile, then IMDS), which introduced two regressions — [#4444](https://github.com/aws/aws-sdk-net/issues/4444), a synchronous IMDS call that hangs on networks that black-hole `169.254.169.254`, and [#4445](https://github.com/aws/aws-sdk-net/issues/4445), roughly 5x latency — and was reverted in Core 4.0.9.7 by [PR #4446](https://github.com/aws/aws-sdk-net/pull/4446), deleting its unit tests with it.

Measured with a signing-region oracle (a listener that parses the region out of each request's `Authorization: ... Credential=.../REGION/...` header), driven by version-pinned probes:

| AWSSDK.Core | Config `RegionEndpoint` | Signed region |
| --- | --- | --- |
| 4.0.6.1 – 4.0.7.4 (the range the Lambda Test Tool bundles) | null — the `ServiceURL` bug | `us-east-1` |
| 4.0.7.5 – 4.0.9.3 | `eu-central-1` | `us-east-1` |
| 4.0.9.4 – 4.0.9.6 | `eu-central-1` | `eu-central-1`, correct |
| 4.0.9.7 – 4.0.100.2 | `eu-central-1` | `us-east-1`, the revert |

**The SDK side is fixed. Re-measured 2026-10-16 against this repository's current pin:**

| AWSSDK.DynamoDBv2 | AWSSDK.Core | Signed region |
| --- | --- | --- |
| 4.0.21.6 | 4.0.100.2 | `us-east-1` — the revert, reproduced |
| 4.0.21.6 | **4.0.102.11** | **`eu-central-1` — correct** |
| 4.0.107.3 | **4.0.102.11** | **`eu-central-1` — correct** |

Same oracle, same `AWS_REGION=eu-central-1`, custom `ServiceURL` pointing at a local listener. The first two rows hold DynamoDBv2 constant, isolating Core — which is where `RegionFinder` lives. The third row confirms correct signing with this repository's current DynamoDBv2 pin. The fix re-landed somewhere between 4.0.100.2 and 4.0.102.11. That matches both the maintainer's report that the AWS .NET team said they would address it and an assembly review noting the custom-endpoint fallback now resolves environment and profile while excluding instance metadata, which is the shape that avoids the IMDS hang (#4444) that forced the first revert.

When writing such a probe: set `RegionEndpoint` **after** `ServiceURL` and the latter is silently cleared — the setters are mutually exclusive, and the request then goes to real AWS instead of the local listener. Drive the region from `AWS_REGION` and set only `ServiceURL`.

**The blocker has moved, and the playground pin stays.** The Lambda Test Tool is a global `dotnet` tool: it runs in its own process against an `AWSSDK.Core` it packages itself, under `tools/net8.0/any` and `tools/net10.0/any`. The Core this repository resolves governs the AppHost and the workloads, never the tool. And the tool's own copy is old on both the version Aspire installs and the newest one published:

| Tool version | Bundled `AWSSDK.Core` | Carries |
| --- | --- | --- |
| 0.14.1 — what `Aspire.Hosting.AWS` 13.7.2 and 13.7.3 install | 4.0.6.1 | both bugs |
| 0.16.1 — newest published, 2026-09-23 | 4.0.7.3 | both bugs |

Both sit below 4.0.7.5, so the `ServiceURL`-read bug is present as well as the signing bug. Upgrading the tool by hand therefore does not help today.

`Aspire.Hosting.AWS` does not track the newest tool. `Constants.DefaultLambdaTestToolVersion` is `"0.14.1"`, and `LambdaBeforeStartEventHandler` treats it as a floor: on a machine with nothing installed it runs `dotnet tool install -g Amazon.Lambda.TestTool --version 0.14.1`, and on a machine that already has something newer it leaves it alone. Verified in the shipped assembly rather than the default branch — the UTF-16 string heap of `Aspire.Hosting.AWS.dll` 13.7.2 holds `0.14.1` next to `tool install -g Amazon.Lambda.TestTool --version`. 13.7.3 (`release_2026-10-28`, `cd2d84cc`) changes no file under `src/` except the version line, so the floor is unchanged. The lever for overriding it is `OverrideMinimumInstallVersion` on the Lambda emulator annotation, which is what lets a consumer adopt a fixed tool without waiting for Aspire to raise the constant.

When checking for a fixed tool, `Amazon.Lambda.TestTool 1.0.0` on NuGet is a decoy: it sorts highest but is **unlisted** and is the legacy netcoreapp2.1 library package that depends on `AWSSDK.Core 3.3.104.25`, not the tool at all. The tool line is the `0.x` one.

The reason for the `us-east-1` pin has therefore narrowed from "the AWS SDK signs the wrong region" to "the Lambda Test Tool packages a stale SDK, and Aspire installs an even staler one than the newest available".

**Facts that stay true across versions.**

- `cfg.AuthenticationRegion = "<region>"` fixes signing on every Core tested, including 4.0.7.3 and 4.0.100.2 — the signer honors it ahead of `RegionFinder`. This is the flip-flop-immune fix, and the shape any upstream patch should take.
- Setting `cfg.RegionEndpoint` in code does not help on affected versions; the signing bug sits downstream of config.
- `AWS_REGION` versus `AWS_DEFAULT_REGION` is irrelevant — the .NET SDK reads both.
- **LocalStack.Client's default proxy mode is not affected.** It routes through `ProxyHost`/`ProxyPort` while the request URI keeps the region-bearing `*.amazonaws.com` hostname, which `RegionFinder` parses correctly. The proxy design is accidentally immune.
- This package's environment emission is itself correct. The defect is entirely in the SDK's signing path, which is why the package warns about proxy/native coexistence instead of emitting native endpoint variables.

**Who else is exposed.** Any bare AWS SDK for .NET consumer given `AWS_ENDPOINT_URL*` and a non-`us-east-1` region on an affected Core: it reads and writes LocalStack's `us-east-1` namespace while provisioned resources live in the configured region.

**Provenance of the fix.** The maintainer relayed that the AWS .NET team said they would address this; the measurement above confirms they did, on the Core side. The tool-side gap is the part they will not have seen, because it lives in a package they ship separately.

**Triggers.**

1. **Amazon.Lambda.TestTool bumps its bundled `AWSSDK.Core` past 4.0.100.2, or sets `AuthenticationRegion` on its event-source clients** → pick the fixed tool up through `OverrideMinimumInstallVersion`, lift the playground's `us-east-1` pin, and drop the limitation from `README.md` and `CHANGELOG.md`. This is the only thing left in the way, and it is worth reporting to the AWS .NET team as a follow-up to the Core fix: that fix does not reach Aspire's DynamoDB Streams path while the tool carries its own copy of the SDK, and Aspire's install floor of 0.14.1 means a clean machine gets an even older one than the newest tool offers.
2. **A consumer reports wrong-region behavior from a bare SDK client** → check their resolved `AWSSDK.Core` against the tables above before assuming this package is at fault.

## Live: AWS Lambda wrapper projects accumulate in the system temp directory

**Effect.** Repeated Lambda integration runs can exhaust a user's temporary-file
quota before the filesystem itself is full. On a quota-limited tmpfs this first
appeared as an Aspire DCP initialization timeout: DCP could not write its
kubeconfig. A later reproduction exposed `IOException: Disk quota exceeded`
while writing a Lambda wrapper project. A storage differential reproduced DCP's
quota error with no kubeconfig on tmpfs and successful kubeconfig creation on
disk; this establishes the mechanism, not the unrecorded native error of every
earlier timeout.

**Owner and root cause.** In `Aspire.Hosting.AWS` 13.7.4,
[`ProjectUtilities.CreateExecutableWrapperProject`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/Utils/ProjectUtilities.cs#L153-L189)
writes a wrapper project under a GUID directory in the canonical process temp
path. [`LambdaBeforeStartEventHandler`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/Lambda/LambdaBeforeStartEventHandler.cs#L143-L155)
assigns the path to the Lambda project metadata before building the wrapper. The
creation path does not expose an owning temporary-directory lease.

**Repository mitigation.** The Lambda fixture captures its original Lambda
project metadata and, after disposing its AppHost builder, removes only newly
reported wrapper directories that match the upstream temp path and filename
layout. It does not scan system temp. If AWS fails while writing a wrapper,
before assigning its path to the resource, the fixture cannot identify that
directory for cleanup.

Neither the runtime command nor the test session redirects `TMPDIR`, `TMP` or
`TEMP`. In Aspire 17, [`DcpHost`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Dcp/DcpHost.cs#L284-L306)
hands its own temp directory to detached DCP, which may remove it after AppHost
disposal. Recursively deleting a shared temp parent could race that removal and
fail an otherwise passing test session. Runtime scratch is separate and holds
only runner-owned files.

The C# runtime command uses standard `dotnet test` and private build processes,
without a Linux subreaper, `/proc` report files or cache-directory IPC aliases.
It retains incomplete scratch rather than treating interrupted cleanup as a pass.
Use a short OS temp parent outside the checkout; on a quota-limited machine,
select an appropriate disk-backed parent through the process temp environment.
The implementation uses portable .NET APIs, but native Windows/macOS resource and
cancellation behavior still requires validation; Linux results are not OS parity.
Linux success, initialization failure and native-platform timeout probes left no
wrapper directories. On Linux, Ctrl+C sent to the whole foreground process group
stops a run within a second: the command exits 130, its record says `cancelled`,
the test processes and containers are gone, and the incomplete scratch is kept
and reported. A session network created at the moment of cancellation can remain,
without containers, until the next Aspire start removes it. An earlier headless
probe that seemed to show the signal never reaching the managed handler started
the command as a background job of a non-interactive shell. Such jobs start with
SIGINT ignored, so .NET installed no handler: a probe defect, not a product one.
To reproduce Ctrl+C headlessly, restore the default SIGINT disposition and give
the command its own process group.

For a manual legacy integration run:

```sh
dotnet tools/localstack-tool.cs -- run-runtime legacy artifacts/runtime/legacy
```

The command preserves native reporting and failure status. Runtime selection and
activation requirements are described in [Configuration](CONFIGURATION.md#shared-runtime-validation-and-trusted-ci).

Deleting a wrapper immediately after compilation is not safe: the running Lambda
still needs its generated executable and dependencies. Cleanup must follow the
AppHost and its children, including startup failure and cancellation. Uncatchable
termination, such as `SIGKILL` or a machine crash, cannot run session hooks; any
later cleanup still needs ownership and in-use checks.

**Trigger.** Adopt an upstream version that provides an owned wrapper-project
lifetime and/or a caller-selected build directory. Verify pass, failure and
cancellation cleanup before removing this mitigation. No upstream fix or package
upgrade is claimed here.

## Live: stopping the AppHost does not cancel Aspire's in-flight Azure deployment

**Effect.** This affects the planned reuse of Aspire's Azure provisioner for local
deployments ([ADR 0004](adr/0004-adopt-azure-resources.md)). No shipped code
depends on it yet. If the AppHost stops while a deployment is running, the host
stops and publishes no outputs, but the deployment keeps running in the emulator.
Aspire keeps polling it until the deployment ends or the process exits.

**Owner and root cause.** In Aspire 17.0.0, the orchestrator starts Azure
provisioning from a non-blocking `InitializeResourceEvent` that carries the start
call's token ([`ApplicationOrchestrator.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Orchestrator/ApplicationOrchestrator.cs#L795-L797),
[`AzureEnvironmentResourceExtensions.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureEnvironmentResourceExtensions.cs#L89-L94)).
The provisioning controller stops reading its queue on `ApplicationStopping`
([`AzureProvisioningController.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L1515-L1535)).
An operation that is already running uses a token linked only to the caller's token
([`AzureProvisioningController.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L1570-L1596),
[`ActiveAzureOperation.Create`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L4382-L4383)).
The Bicep provisioner sends the ARM cancel request only when that token is cancelled
([`BicepProvisioner.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Provisioners/BicepProvisioner.cs#L701-L762)).
An offline measurement against a fake ARM endpoint on 2026-12-19 called
`StopApplication()` during a running deployment. The host stopped in about 1.5
seconds with no outputs, but status polling went on after the application was
disposed and no cancel request was sent.

**Current handling.** Accepted by the owner on 2026-12-20. An AppHost started with
`aspire run` exits after the host stops, and the polling ends with the process. In a
test host built with `DistributedApplicationTestingBuilder`, polling continues until
the emulator finishes the deployment or the test process exits. The package does
not implement its own cancellation. The next run deploys again, because local
deployment state is kept in memory. An upstream issue is drafted under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream);
filing it needs owner approval.

**Trigger.** When Aspire links running provisioning to application shutdown, add a
test that stops the AppHost during a deployment and expects a cancel request and no
further polling. Then close this entry.

## Closed: token-free legacy candidate was unverified

On 2026-10-17, `4.14.0` started without activation and passed the shared scenarios;
current `2026.10.0` was exercised with the supplied valid entitlement. The
integration now (13.6.0) has an explicit legacy preset and deferred secret
activation inputs. [Configuration](CONFIGURATION.md#runtime-selection-and-container-activation)
owns their precedence and migration guidance. This closes the candidate-selection
question, not vendor account/license management or the release gate. An October
full current run had an unexplained intermittent Lambda redirect timeout; a
passing diagnostic replay is not a fix. On 2026-11-06, clean-source pairs passed
twice: `2026.10.0`/`4.14.0` at 30/30 each, then `2026.10.6`/`4.14.0` at 32/32 each,
both accepted by `validate-runtime`. The earlier timeout's cause remains unknown. That package/test acceptance blocker stays
in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md), not labelled an upstream defect without evidence.

## Closed: Aspire annotation-collection race on Linux CI

Integration tests on the Linux CI job could fail en masse, every test at `0ms`, with `InvalidOperationException: Collection was modified` thrown from `LocalStackLambdaFixture.InitializeAsync`. The cause was an unsynchronized reader meeting a start-time writer: `DcpExecutor.RunApplicationAsync` enumerated annotation collections from parallel per-resource tasks while this package's `ConnectionStringAvailableEvent` callback added environment annotations to the same collections. In Aspire 13.4.6, `ResourceAnnotationCollection` was a plain `Collection<IResourceAnnotation>` with no synchronization. Slower two-core hosted runners widened the overlap, which is why it only ever surfaced on Linux CI.

Fixed upstream by [PR #18259](https://github.com/microsoft/aspire/pull/18259), which rebuilt the collection on an `ImmutableArray<T>` backing store with lock-free reads and locked writes, shipped in Aspire 13.5.0. Verified closed on 2026-10-16: at tag `v13.6.1`, which this repository now pins, `ResourceAnnotationCollection` is backed by `ThreadSafeAnnotationList`. Treat a recurrence as a new defect rather than this one.

The design-quality item the investigation raised separately is not closed and does not depend on this: moving environment-annotation registration out of the connection-string-available event to model-construction time. It stays in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) (W2), and it changes callback precedence — this package's callbacks currently run last *because* registration happens at event time.
