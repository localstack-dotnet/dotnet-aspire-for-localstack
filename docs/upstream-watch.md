# Upstream Watch

Date: 2026-12-23

Defects that live in upstream code, not in this package. Each entry records the evidence, what this repository does in the meantime, and the trigger that closes it. A workaround here is a holding position with an exit, never a design.

## Live: appending an environment callback after a gather can drop settings

In Aspire.Hosting 17.0.0, gather a workload's environment through
`ExecutionConfigurationBuilder.WithEnvironmentVariablesConfig()`, append a
callback, and gather again. The first gather includes the original callback's
setting; the second includes the appended callback's setting but loses the
original one. A Docker-free repro with two synthetic keys shows this on
`net10.0` and `net11.0`.

[`EnvironmentCallbackAnnotation`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/EnvironmentCallbackAnnotation.cs#L86-L96)
returns the cached result for the first callback without replaying its changes
into the new callback context.
[`EnvironmentVariablesConfigurationGatherer`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/EnvironmentVariablesConfigurationGatherer.cs#L16-L53)
runs the appended callback on that context and uses its result as the final
environment.

The package registers workload callbacks in the builder phase of
`BeforeStartEvent` for resources already present. It reconciles newly seen
resources in the DI phase and again in a hosted `StartAsync` before Aspire's
orchestrator starts gathering their environment.
[`Preexisting_Workload_Keeps_Its_Setting_In_Two_Later_Builder_Gathers`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/AwsWorkloadAutoWirePhaseTests.cs)
checks that a later builder subscriber can gather an already-wired workload
twice without losing its original setting.
[`Late_Workload_Reconciliation_Precedes_The_First_Environment_Gather`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsIdentitySentinelTests.cs)
checks that reconciliation does not gather and that the first gather sees both
the workload's original setting and the emulator identity. If a workload's environment is gathered
before the package attaches its callbacks, the early gather bypasses inspection
and a later gather can lose previously evaluated settings.
[`Preexisting_Workload_Loses_Its_Setting_When_Gathered_Before_Wiring`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/AwsWorkloadAutoWirePhaseTests.cs)
pins this for a predeclared workload. `Workload_Gathered_Before_Wiring_Loses_Its_Original_Setting`
pins it for a workload added during startup.

**Closing trigger:** an Aspire release where the repro passes.

## Live: no supported hook between hosted StartingAsync and DCP start

Aspire.Hosting 17.0.0 [publishes `BeforeStartEvent` before starting the Generic Host](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/DistributedApplication.cs#L481-L491).
Aspire registers its internal
[`OrchestratorHostService`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/DistributedApplicationBuilder.cs#L602-L606)
while creating the builder, before extensions can append hosted services. Its
[`StartAsync`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Orchestrator/OrchestratorHostService.cs#L32-L41)
starts DCP, which [copies the image into the spec](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Dcp/ContainerCreator.cs#L82-L92)
before endpoint allocation. Neither `BeforeStartEvent` nor a hosted
`StartingAsync` waits for every other hosted `StartingAsync` to finish.

The package uses public DI APIs to insert both the image capture and late workload
reconciliation immediately before the orchestrator's unkeyed `IHostedService` descriptor, identified by the
implementation type's assembly and full name. It rejects a missing registration
instead of silently appending the service. The Generic Host
([.NET 10](https://github.com/dotnet/runtime/blob/v10.0.15/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs#L110-L134),
[.NET 11](https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs#L201-L229))
finishes all `StartingAsync` calls before starting services. It invokes
[synchronous startup work](https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs#L436-L520)
in registration order, even with concurrent startup enabled. With concurrent
startup enabled, a hosted `StartAsync` failure does not prevent the host from
invoking later services. The package therefore
[rejects concurrent startup](CONFIGURATION.md#supported-combinations) while an
AWS cloud emulator is enabled.

[`Sentinel_Starts_Before_The_Real_Aspire_Orchestrator`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsIdentitySentinelTests.cs)
and [`Capture_Is_Registered_Before_The_Aspire_Orchestrator_In_The_Built_Host`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/LocalStack/LocalStackActivationTests.cs)
pin both registrations in a real run-mode host without launching DCP. Run both
on each Aspire upgrade. The missing hook is a draft for
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream);
no upstream issue has been filed.

**Closing trigger:** Aspire exposes a supported hook that runs after every hosted
`StartingAsync` and before DCP prepares resources. Move both services to that hook
and replace their registration-order tests with tests of the new seam.

## Live: Internal AWS hosting types recognized by name

The AWS hosting integration declares its
[`CloudFormationReferenceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationReferenceAnnotation.cs#L13-L19),
[`ConstructReferenceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CDK/ConstructReferenceAnnotation.cs#L14-L25),
[`SDKResourceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SDKResourceAnnotation.cs#L5-L11),
[`SQSEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/SQSEventSourceResource.cs#L6-L8),
and [`DynamoDBStreamsEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/DynamoDBStreamsEventSourceResource.cs#L6-L8)
as internal types. Their concrete types cannot be referenced directly; the pollers'
public `ExecutableResource` base also describes unrelated executables.

In `Aspire.Hosting` 17.0.0,
[`WaitForCore`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ResourceBuilderExtensions.cs#L2844-L2849)
adds only a `WaitFor` relationship and `WaitAnnotation`. In `Aspire.Hosting.AWS` 17.0.0,
[`WithEnvironment(name, StackOutputReference)`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationExtensions.cs#L104-L110)
adds `CloudFormationReferenceAnnotation` on the stack with no wait or relationship,
[`WithReference(stack)`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationExtensions.cs#L164-L172)
adds the same annotation plus `WaitFor`, and
[`WithReference` / `WithEnvironment` for CDK constructs](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CDK/CDKExtensions.cs#L180-L217)
add `ConstructReferenceAnnotation` on the construct and delegate to the stack output helper.
Both annotations keep `TargetResource` internal, with no public interface or `ToString()` override.

The package recognizes `SDKResourceAnnotation`, the pollers, and both reference annotations
by exact ordinal full name for auto-wiring. `AwsUpstreamTypes.ReferencesAwsResource` reads
`TargetResource` on `CloudFormationReferenceAnnotation` and `ConstructReferenceAnnotation`
through a separate `UnsafeAccessor` marked with `UnsafeAccessorType` for each annotation.
Before calling the accessor it requires the exact full name and the assembly that defines
`IAWSResource`. The returned name is matched ordinally so bare `WaitFor(stack)` stays
un-wired while whole-stack, individual-output, and CDK-construct consumers are auto-wired.
A matching name from another assembly, a `MissingMethodException` or `TypeLoadException`
at the accessor (native-load failures such as `DllNotFoundException` propagate unchanged), or a null result fails closed before any workload starts with an
`InvalidOperationException` naming the stack or construct resource, the annotation type,
and the `Aspire.Hosting.AWS` assembly version.
The poller rule also depends on the internal format of `SQS_EVENTSOURCE_CONFIG` and
`DYNAMODB_STREAMS_EVENTSOURCE_CONFIG`, comma-separated `Key=Value` entries. It removes the
`Profile` and `Region` entries.
[`EventSourcePollerAutoWireRuleTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/EventSourcePollerAutoWireRuleTests.cs)
checks that against the AWS integration's own writers.
[`AwsUpstreamTypesTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsUpstreamTypesTests.cs)
pins all five full names, reads real annotations created through the public AWS hosting APIs
(`ReferencesAwsResource_Reads_The_Consumer_From_Real_Aws_Annotations`), and checks exact ordinal
matching, assembly identity, and fail-closed accessor errors.
[`WorkloadAutoWireTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/WorkloadAutoWireTests.cs)
exercises wait-only, whole-stack, individual-output, CDK-construct, and literal-text containers
sharing a stack in both declaration orders and with an imported stack. Run both suites when
updating the AWS hosting dependency.

**W9 draft request (not filed; filing requires owner approval):** ask `Aspire.Hosting.AWS`
to expose the referencing resource publicly — either public marker annotations/properties on
CloudFormation and CDK resources carrying the target resource name, or standard `Reference`
relationships emitted by `WithReference(stack)`, `WithEnvironment(name, StackOutputReference)`,
and construct `WithReference`/`WithEnvironment` — so hosting integrations can distinguish
consumers from bare `WaitFor(stack)` through a public contract.

**Removal condition:** `Aspire.Hosting.AWS` exposes the referencing resource publicly and
passes the same recognition, ordinal-matching, and wait-vs-reference contract. Replace name
recognition and the internal accessors, and update `AwsUpstreamTypesTests` to exercise
that public seam.

## Live: Aspire.Hosting.AWS does not upload the files of a CDK stack

**Effect.** A CDK stack that brings files is deployed without them. On LocalStack 4.14.0 and Floci 2.5.0 a Lambda
function with `Code.FromAsset` and a `BucketDeployment` fail with `The specified key does not exist`, and the bucket for
the files stays empty. Nothing says that an upload is missing.

**Owner and root cause.** `Aspire.Hosting.AWS` 17.0.0. The CDK runs in Node, and jsii gives a returned object only its
declared type in .NET. The list of files comes back as `CloudArtifact`, so
[`OfType<AssetManifestArtifact>()`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/0b95c3dc429509c012112bd4b9e931cea999c1ab/src/Aspire.Hosting.AWS/Provisioning/CDKStackResourceProvisioner.cs#L31)
finds nothing. A program with one file asset shows it without an emulator, with `Amazon.CDK.Lib` 2.262.0 and 2.278.0:
one dependency, manifest type `ASSET_MANIFEST`, and no match. By this code a real AWS account is affected too; that was
not tried. `main` had the same line on 2026-12-23. The report for AWS is a draft.

**Current handling.** None in the package. The guide has
[a way around it](CONFIGURATION.md#a-cdk-stack-with-files-fails-with-the-specified-key-does-not-exist). The redirect
in the next entry is ready for the upload but has nothing to redirect until then.

**Closing trigger:** an `Aspire.Hosting.AWS` release uploads the files. Add a scenario with `Code.FromAsset` on both
emulators, remove the section from the guide, and update row 36 of the [feature table](feature-table.md).

## Live: CDK asset uploads are redirected through process-global AWS SDK hooks

`Aspire.Hosting.AWS` uploads CDK file assets with its own
[S3](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/CDKAssetUploader.cs#L211-L222)
and [STS](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/CDKAssetUploader.cs#L235-L244)
clients. It builds them from the stack's
[`IAWSSDKConfig`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/IAWSSDKConfig.cs#L29-L43),
which carries only a profile and a region, and from the default credential chain.
`IAWSSDKConfig.CreateServiceConfig` and the uploader's client factories are
internal, and the CDK provisioner constructs the uploader directly. There is
no public seam to configure those clients before construction and validation.

The package pins the stack's region with a profileless configuration, replaces
`AWSConfigs.AWSCredentialsGenerators` with the emulator identity, and registers a
runtime-pipeline customizer that forces S3 path style and swaps the resolved
endpoint's authority for the emulator's host endpoint (`Aws/Cdk/`). The SDK
can cache an ambient endpoint in `ClientConfig.ServiceURL` during validation
or endpoint resolution. The handlers preserve a non-empty service URL only
when it differs ordinally from the ambient URL the SDK resolves for a fresh
configuration of the same concrete type and profile. An explicitly assigned
URL equal to the ambient value is therefore redirected too. Both hooks are
process-global: the pipeline customizer stays registered for the life of the
process, so later region-configured S3 and STS clients in that process are
still redirected. The composition guard allows one AWS cloud emulator per
AppHost.
[`CdkAssetUploadRedirectTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkAssetUploadRedirectTests.cs)
pins the handler positions around the SDK's S3 and STS endpoint resolvers and
verifies that explicit endpoints and S3 path style are preserved;
[`CdkCredentialsOverrideTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkCredentialsOverrideTests.cs)
pins the credentials. Run them when updating the AWS SDK or the AWS hosting
dependency. The missing pre-construction seam is a draft under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream).

**Closing trigger:** `Aspire.Hosting.AWS` exposes public endpoint and credential
configuration on `IAWSSDKConfig` before SDK client construction, or exposes the
uploader's client factories through the CDK provisioner. Use that seam and remove
the process-global hooks and their tests.

## Live: AWS template creation after AppHost build needs isolated services

The public [template factory](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationExtensions.cs#L24-L35)
uses [unconditional keyed provisioner registration](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/AWSProvisionerExtensions.cs#L21-L35)
even when the official CDK factory has already registered those provisioners.
After `Build()`, the real service collection is read-only. The template's
concrete resource type is internal, and AWS selects the provisioner using that
type, not the public interface. The isolated builder lets the public factory
configure its own template without changing AppHost services or adding a
resource out of order.
[`DetachedResourceBuilderTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/DetachedResourceBuilderTests.cs)
and [`CdkBootstrapProvisioningTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkBootstrapProvisioningTests.cs)
pin the factory and dispatch contracts. Run both when upgrading Aspire or
Aspire.Hosting.AWS. Track the request for a supported seam under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream);
the upstream report is a draft, not filed.

**Removal condition:** `AddAWSProvisioner` uses `TryAddKeyedSingleton` and the
factory works with already registered services after build, or AWS exposes a
public detached template factory. Retain the ordered provisioning contract.

## Live: AWS provisioning failures are not terminal to Aspire waits

The [AWS subscriber](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/AWSBeforeStartEventHandler.cs#L153-L161)
publishes `Failed to Provision`, which is not in the
[Aspire stop-wait state set](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/ResourceNotificationService.cs#L463-L472).
A run-only observer translates that state for the bootstrap so its CDK dependents
do not wait indefinitely. The failure case in
[`CdkBootstrapProvisioningTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkBootstrapProvisioningTests.cs)
exercises the actual AWS subscriber with the dashboard-on default. Run it on
both frameworks when upgrading either dependency. Track under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream).

**Removal condition:** AWS publishes a terminal state Aspire recognizes, or
Aspire can wait on AWS's provisioning completion contract. Retain the bounded
dependent-failure test.

## Live: the AWS hosting integration validates a visible AWS profile against real STS

**Effect.** In run mode, `Aspire.Hosting.AWS` starts a background `sts:GetCallerIdentity`
call against the real AWS endpoint whenever AWS provisioning or a Lambda function is
registered and the AWS SDK can see a matching profile, including one from `~/.aws`.
This is why the integration tests hide those files.

**Mechanism**, read at `aws-integrations`
[`b7932fc9`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/tree/b7932fc94809151a155d0de066dc78e075e6e0a9),
tag `release_2026-12-04`, whose project file sets `Aspire.Hosting.AWS` 17.0.0:

- Two `BeforeStartEvent` subscribers call `SdkUtilities.BackgroundSDKDefaultConfigValidation`.
  [`AWSBeforeStartEventHandler`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/AWSBeforeStartEventHandler.cs#L33)
  makes the call before its check for AWS resources. It is registered by
  [`AddAWSProvisioning()`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/AWSProvisionerExtensions.cs#L23),
  which `AddAWSCloudFormationTemplate`, `AddAWSCloudFormationStack` and both `AddAWSCDKStack`
  overloads call.
  [`LambdaBeforeStartEventHandler`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/LambdaBeforeStartEventHandler.cs#L40)
  makes it in run mode. `AddAWSLambdaServiceEmulator` registers it, and `AddAWSLambdaFunction`
  calls that method in run mode. `AddAWSSDKConfig()` alone registers neither.
- [`BackgroundSDKDefaultConfigValidation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SdkUtilities.cs#L79-L94)
  lists the profiles that `CredentialProfileStoreChain` finds. It returns when there are
  none, or when none carries the name in `AWS_PROFILE` (otherwise `default`). Otherwise it
  starts an unawaited task that builds an `AmazonSecurityTokenServiceClient` from the
  default credential chain and
  [calls `GetCallerIdentity`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SdkUtilities.cs#L130).
  A failure is logged as a warning and never thrown.
- The validation of an explicit `IAWSSDKConfig` has an opt-out, `WithSdkValidation(false)`.
  The default-profile validation has none.

**Why the tests need empty files.** Neither handler checks which emulator the AppHost
uses. The package's STS redirect does not cover this validation.
`CloudFormationAutoWireRule` registers the redirect when Aspire allocates the emulator's
endpoints, which happens after `BeforeStartEvent`
([`DistributedApplication.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/DistributedApplication.cs#L654)
raises it; [`DcpExecutor.cs`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Dcp/DcpExecutor.cs#L251)
raises the allocation event at Aspire 17.0.0), and the validation builds its client on the
task that `BeforeStartEvent` starts. This timing comes from source reading; no run used a
real profile.

**The AWS SDK reads the profile locations once.** Measured offline with `AWSSDK.Core`
4.1.1.2 on `net10.0` and synthetic files only: the SDK reads `AWS_SHARED_CREDENTIALS_FILE`
and `AWS_CONFIG_FILE` at the first profile access in the process and keeps both. Setting
`AWSConfigs.AWSProfilesLocation` afterwards redirects the credentials file but not the
config file, and the profiles that `ListProfiles` returns include credential, SSO and role
profiles from either file. A mitigation must therefore select its files before anything
touches a profile.

**Current handling:** the integration test session and the `run-runtime` child process read
empty profile files that they own, and a guard test pins both; see
[quality gates](engineering/quality-gates.md#keep-integration-tests-off-real-aws).

**Removal condition:** `Aspire.Hosting.AWS` makes the default-profile validation opt-in or
gives it an opt-out, as `WithSdkValidation(false)` does for a configuration. Then drop this
entry and decide whether the empty files stay as plain test hygiene.

## Live: CommunityToolkit Floci AWS emulator recognized by name

[`CommunityToolkit.Aspire.Hosting.Floci`](https://github.com/CommunityToolkit/Aspire/tree/2f40b6ddfb664ca38623b830964efa6a4abaaa45/src/CommunityToolkit.Aspire.Hosting.Floci)
17.0.0 declares its AWS emulator as the public
[`FlociAwsContainerResource`](https://github.com/CommunityToolkit/Aspire/blob/2f40b6ddfb664ca38623b830964efa6a4abaaa45/src/CommunityToolkit.Aspire.Hosting.Floci/FlociAwsContainerResource.cs#L8).
Its base,
[`FlociContainerResource`](https://github.com/CommunityToolkit/Aspire/blob/2f40b6ddfb664ca38623b830964efa6a4abaaa45/src/CommunityToolkit.Aspire.Hosting.Floci/FlociContainerResource.cs#L10),
is shared with the toolkit's Azure and GCP emulators. The toolkit resource does not
implement this package's backend contract, so the bridge cannot treat it as an AWS
cloud emulator, and an AppHost with both would send AWS calls to two places.

The composition guard rejects an enabled LocalStack resource alongside
`FlociAwsContainerResource` or a subclass, recognized by exact full name so the
package does not reference the toolkit. It does not match the shared base, so
the toolkit's Azure and GCP emulators stay allowed. The error names both
resources and asks for one AWS emulator.
[`CommunityToolkitTypesTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/CommunityToolkitTypesTests.cs)
pins the full name, the assembly and the hierarchy against the toolkit package,
which only the unit test project references. Run it when updating that pin in
`Directory.Packages.props`. The bridge is tracked under
[roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream).

**Removal condition:** the toolkit implements this package's backend contract, or
this package contributes the bridge. Replace the name check with the contract and
retire the contract test.

## Live: Aspire's JavaScript apps recognized by name

`Aspire.Hosting.JavaScript` 17.0.0 derives every app that it adds from the public
[`JavaScriptAppResource`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.JavaScript/JavaScriptAppResource.cs#L15).
The package gives these apps an empty `AWS_PROFILE`, so that a profile in a `.env` file cannot select
the developer's keys. It knows the type and its subclasses by exact full name, because a reference would bring the
integration to every consumer. `Aspire.Hosting` has
[`IDotnetProgramResource`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/IDotnetProgramResource.cs#L15)
for .NET programs and nothing like it for JavaScript.
[`AwsProfileEnvironmentTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsProfileEnvironmentTests.cs)
pins the name and that every app type of the integration derives from it.

**Removal condition:** `Aspire.Hosting` offers a public contract for JavaScript programs. Use it instead of the name.

## Live: CommunityToolkit Floci Azure emulator recognized by name

`CommunityToolkit.Aspire.Hosting.Floci` 17.0.0 declares its Azure emulator as the
public `FlociAzureContainerResource`, deriving from the shared abstract
`FlociContainerResource` base used by the toolkit's AWS and GCP emulators.

`LocalStack.Aspire.Hosting.Azure` recognizes `FlociAzureContainerResource` and its
subclasses by exact ordinal full name (`CommunityToolkitAzureTypes`) so the Azure
package does not reference the toolkit. It does not match the shared base, so
toolkit AWS and GCP emulators remain allowed alongside an enabled Azure emulator.
[`CommunityToolkitAzureTypesTests`](../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Azure/CommunityToolkitAzureTypesTests.cs)
pins the full name, assembly, and hierarchy against the pinned toolkit package.

**Removal condition:** the toolkit implements this package's Azure backend contract,
or this package contributes the bridge. Replace the name check with the contract and
retire the contract test.

## Live: Azure.Core EnvironmentCredential performs MSAL instance discovery without an environment opt-out

In `Aspire.Azure.Storage.Blobs` 17.0.0 (`Microsoft.Extensions.Azure` 1.14.1, `Azure.Core`
1.63.0, and `Microsoft.Identity.Client` 4.90.0), an unchanged `AddAzureBlobServiceClient`
registration builds `new DefaultAzureCredential(false)` and neither `EnvironmentCredential`
nor `DefaultAzureCredential` exposes an environment variable or configuration binding for
`TokenCredentialOptions.DisableInstanceDiscovery`. When `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential`
is used with a non-Microsoft `AZURE_AUTHORITY_HOST`, `Microsoft.Identity.Client` 4.90.0
`NetworkMetadataProvider.ComputeHttpEndpoint` queries
`https://login.microsoftonline.com/common/discovery/instance?api-version=1.1` for cloud
instance discovery.

**Current handling:** Floci Azure `0.20.0` avoids this path by serving the native
App Service Managed Identity protocol at `/msi/token` (`AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential`,
`IDENTITY_ENDPOINT`, `IDENTITY_HEADER`), which acquires local tokens without MSAL instance
discovery or developer fallback. On `localstack/localstack-azure:2026.12.0`, a token-authenticated
diagnostic probe ([`LocalStackAzureDiagnosticProbeTests`](../tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Azure/LocalStackAzureDiagnosticProbeTests.cs))
observed `404` on `/msi/token` (and `/metadata/identity/oauth2/token` in a separate probe);
`AddLocalStackForAzure` therefore does not wire workload OAuth or fake a Managed Identity endpoint.
It selects `EnvironmentCredential` and leaves its keys empty. In that state the credential fails before
it builds an MSAL client. A system-call trace of an unchanged `AddAzureBlobServiceClient` workload with
`Azure.Core` 1.63.0 showed no network call and no developer tool. Without the setting, the same workload
called `169.254.169.254` and started `az`, `azd` and `pwsh`.

**Closing trigger:** `Azure.Core` adds an environment or configuration opt-out for
MSAL instance discovery honored by `Aspire.Azure.Storage.Blobs`, or LocalStack Azure
exposes a native Managed Identity token endpoint. Verify zero public DNS lookups from an
unchanged `AddAzureBlobServiceClient` workload, replace the empty `EnvironmentCredential` selection with
the working local method, and retire this entry.

## Live: Floci Azure per-run certificates publish no CRL or OCSP endpoints

`floci/floci-az:0.20.0` generates a per-run self-signed CA (`GET /_floci/tls-cert`) and
leaf server certificate at container startup. Inspection of both certificates with
`openssl x509 -noout -text` on 2026-12-20 shows neither a CRL Distribution Points (CDP)
extension nor an Authority Information Access (OCSP) extension on either certificate.

**Current handling:** [`FlociAzureCaTrust`](../src/Aspire.Hosting.LocalStack.Azure/Floci/FlociAzureCaTrust.cs)
validates the server certificate chain and hostname against only Floci's per-run CA via
`X509ChainTrustMode.CustomRootTrust` (rejecting wrong CAs, pinned by
[`FlociAzureIdentityAndAddressTests`](../tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Azure/FlociAzureIdentityAndAddressTests.cs)),
and sets `X509RevocationMode.NoCheck` to avoid both `RevocationStatusUnknown` failures on
the CDP/OCSP-free self-signed certificate and any outbound public revocation lookup.

**Closing trigger:** Floci Azure publishes a local loopback/container-network CRL or OCSP
endpoint on its generated certificates (with no public CDP/OCSP URL). Switch
`FlociAzureCaTrust` to local revocation checking, verify zero public network calls under
`--internal`, and close this entry.

## Live: LocalStack.Client identical-value contract

The hosting package relies on the two setting families reaching the same
emulator and region. See the [settings table](CONFIGURATION.md#one-emulator-in-both-setting-families)
and [hosting model](architecture/hosting-model.md#connection-styles-are-written-by-one-owner).

Measured offline on 2026-11-30 against `AWSSDK.Core` 4.1.1.2, `AWSSDK.S3` 4.1.2.1, `AWSSDK.SQS` 4.1.0.2 and LocalStack.Client 3.0.0, with synthetic credentials and a loopback listener standing in for the emulator. `LocalStack__Session__RegionName` is `eu-central-1`. The clients are LocalStack.Client's S3 and SQS clients; the requests are `PutBucket` and `CreateQueue`:

| Settings on the client | `ServiceURL` | Requests are | S3 signed for | S3 bucket created in | SQS signed for |
| --- | --- | --- | --- | --- | --- |
| `LocalStack__*` and `AWS_REGION`, no `AWS_ENDPOINT_URL` | none | `PUT http://s3.eu-central-1.amazonaws.com/…` and `POST http://sqs.eu-central-1.amazonaws.com/`, sent to the proxy | `eu-central-1` | `eu-central-1` | `eu-central-1` |
| both families identical | the emulator | addressed to the emulator, sent to the proxy, which is the emulator | `eu-central-1` | `eu-central-1` | `eu-central-1` |
| both identical, except `AWS_REGION=us-west-2` | the emulator | the same | `eu-central-1` | `us-west-2` | `us-west-2` |
| both identical, except no `AWS_REGION` | the emulator | the same | `eu-central-1` | no location constraint | `us-east-1` |

A plain AWS SDK client with `AWS_ENDPOINT_URL` and `AWS_REGION` signed for
`eu-central-1` and sent to the emulator directly in the same measurement.

**Hosting evidence:** [`ClientStyleStandardSettingsTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/ConnectionStyles/ClientStyleStandardSettingsTests.cs)
runs LocalStack.Client's S3 client and a plain `AmazonS3Client` in one project
against the emulator. Each probe round trip sends nothing unless the client's
first hop and its service URL, when present, both name the endpoint the AppHost
allocated and the scenario passed to the probe, not an endpoint from the
settings under test.
[`EmulatorEndpointGuardTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/EmulatorEndpointGuardTests.cs)
pins the check, and an offline case in `ClientStyleStandardSettingsTests` pins
that the probe refuses to send to an endpoint the scenario did not name.

**Closing trigger:** close this entry when LocalStack.Client 3.1.0 is released.
The [3.1 endpoint reference, rows B1 and B3](https://github.com/localstack-dotnet/localstack-dotnet-client/blob/345412e036d18ef12b981d89d8b579e2cc60beb2/docs/reference/endpoint-behavior.md#L19-L21)
records the 3.1 results. Row B3 names **Functional P12 and identical
dual-configuration scenarios** as the identical-value contract tests. P12
checks the destination and signing with an ambient `AWS_REGION` that differs
from `RegionName`. Repeat the hosting integration scenario when evaluating the
released package.

## Live: Slopwatch config does not set the failure threshold or scan exclusions

Slopwatch.Cmd **0.5.0** ([configuration schema](https://github.com/Aaronontheweb/dotnet-slopwatch/blob/9827bcf940c555f16298980b7b2af9d205f9ece0/src/Slopwatch/Configuration/SlopwatchConfig.cs#L12-L34), [CLI options](https://github.com/Aaronontheweb/dotnet-slopwatch/blob/9827bcf940c555f16298980b7b2af9d205f9ece0/src/Slopwatch.Cmd/Commands/AnalyzeCommand.cs#L30-L40)) loads `.slopwatch/config.json` but ignores `failOn`, `exclude` and `excludePatterns`. With a new warning, plain `analyze` exited 0; the CLI warning threshold produced exit 1. Only CLI exclusions removed findings in the test `external/` and `artifacts/` directories.

**Current handling:** `LocalStack.Tools check-source` calls the manifest-pinned tool with the repository policy and returns its exit status. [Aaronontheweb/dotnet-slopwatch#168](https://github.com/Aaronontheweb/dotnet-slopwatch/issues/168) tracks support for both settings.

**Closing trigger:** when a released Slopwatch reads both the threshold and path exclusions from repository config, repeat the warning-only and excluded-path controls with plain `dotnet slopwatch analyze`. If those pass, move the policy into config and remove the wrapper.

## Live: the Lambda Test Tool bundles an AWS SDK that signs custom-endpoint requests for `us-east-1`

**Effect on this repository.** With the tool version that `Aspire.Hosting.AWS` installs, the DynamoDB Streams poller cannot reach a region-scoped emulator outside `us-east-1`, because LocalStack and Floci keep resources apart per signing region. The SQS poller fails on Floci only: a LocalStack queue URL names the region, as in `/queue/us-west-2/`. The Lambda playground runs in `us-west-2` and asks for tool 0.17.0 there; its tests cover `us-east-1` with the default tool too. The guide [tells users the same](CONFIGURATION.md#lambda-event-sources-outside-us-east-1).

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

**The blocker has moved to the tool version.** The Lambda Test Tool is a global `dotnet` tool: it runs in its own process against an `AWSSDK.Core` it packages itself, under `tools/net8.0/any` and `tools/net10.0/any`. The Core this repository resolves governs the AppHost and the workloads, never the tool. And the tool's own copy is old on both the version Aspire installs and the newest one published:

| Tool version | Bundled `AWSSDK.Core` | Carries |
| --- | --- | --- |
| 0.14.1 — what `Aspire.Hosting.AWS` 17.0.0 installs | 4.0.6.1 | both bugs |
| 0.16.1 | 4.0.7.3 | both bugs |
| 0.17.0 | 4.1.1.3 | neither |

The first two sit below 4.0.7.5, so the `ServiceURL`-read bug is present as well as the signing bug. With tool 0.17.0, the SQS and DynamoDB Streams pollers signed for `eu-central-1` against a local listener when `AWS_REGION=eu-central-1` was set (measured 2026-12-22). The Lambda playground confirmed it on 2026-12-23 in `us-west-2` on Floci, each time with an empty .NET tool folder: with 0.14.1 neither poller called its function, with 0.17.0 both did. On LocalStack 4.14.0 the SQS poller worked with 0.14.1 too, and the DynamoDB Streams poller did not.

`Aspire.Hosting.AWS` does not track the newest tool. `Constants.DefaultLambdaTestToolVersion` is `"0.14.1"`, and `LambdaBeforeStartEventHandler` treats it as a floor: on a machine with nothing installed it runs `dotnet tool install -g Amazon.Lambda.TestTool --version 0.14.1`, and on a machine that already has something newer it leaves it alone. Read at the 17.0.0 tag. The lever for overriding it is `OverrideMinimumInstallVersion` on the Lambda emulator annotation, which is what lets a consumer adopt a fixed tool without waiting for Aspire to raise the constant.

When checking for a fixed tool, `Amazon.Lambda.TestTool 1.0.0` on NuGet is a decoy: it sorts highest but is **unlisted** and is the legacy netcoreapp2.1 library package that depends on `AWSSDK.Core 3.3.104.25`, not the tool at all. The tool line is the `0.x` one.

What is left is that `Aspire.Hosting.AWS` installs a tool with a stale SDK, although a fixed one exists.

**Facts that stay true across versions.**

- `cfg.AuthenticationRegion = "<region>"` fixes signing on every Core tested, including 4.0.7.3 and 4.0.100.2 — the signer honors it ahead of `RegionFinder`. This is the flip-flop-immune fix, and the shape any upstream patch should take.
- Setting `cfg.RegionEndpoint` in code does not help on affected versions; the signing bug sits downstream of config.
- Of the two region variables, the .NET SDK reads only `AWS_REGION`. `AWS_DEFAULT_REGION` has no effect in Core 4.0.6.1, 4.1.1.2 and 4.1.1.3. Without `AWS_REGION`, a poller signs for the region of the developer's AWS profile. Without one there, it asks the EC2 metadata service and signs for `us-east-1`.
- **LocalStack.Client's default proxy mode is not affected.** It routes through `ProxyHost`/`ProxyPort` while the request URI keeps the region-bearing `*.amazonaws.com` hostname, which `RegionFinder` parses correctly. The proxy design is accidentally immune.
- This package's environment emission is itself correct. The defect is entirely in the SDK's signing path, which is why the package gives the Lambda test tool and the API Gateway emulator the emulator's credentials and region but no endpoint setting.

**Who else is exposed.** Any bare AWS SDK for .NET consumer given `AWS_ENDPOINT_URL*` and a non-`us-east-1` region on an affected Core: it reads and writes LocalStack's `us-east-1` namespace while provisioned resources live in the configured region.

**Provenance of the fix.** The maintainer relayed that the AWS .NET team said they would address this; the measurement above confirms they did, on the Core side. The tool-side gap is the part they will not have seen, because it lives in a package they ship separately.

**Triggers.**

1. **`Aspire.Hosting.AWS` raises `DefaultLambdaTestToolVersion` to 0.17.0 or later, and the package requires that release** → remove the version line from the Lambda playground, the section from the [guide](CONFIGURATION.md#lambda-event-sources-outside-us-east-1), the limitation from `README.md` and the notes from rows 41 and 42 of the [feature table](feature-table.md). `main` still named 0.14.1 on 2026-12-23.
2. **A consumer reports wrong-region behavior from a bare SDK client** → check their resolved `AWSSDK.Core` against the tables above before assuming this package is at fault.

## Live: the CDK runtime leaves its folders in the temp directory

**Effect.** Every .NET process that uses the AWS CDK leaves two folders with random names in the temp directory,
about 60 MB: the CDK packages and the jsii runtime. This includes every AppHost with a CDK stack, at each start.

**Owner and root cause.** jsii, reported as [aws/jsii#5386](https://github.com/aws/jsii/issues/5386) and measured with
`Amazon.JSII.Runtime` 1.143.0 and 1.145.0.
[`ResourceExtractor`](https://github.com/aws/jsii/blob/v1.145.0/packages/%40jsii/dotnet-runtime/src/Amazon.JSII.Runtime/Services/ResourceExtractor.cs#L53)
deletes the folders when it is disposed, but
[`ServiceContainer`](https://github.com/aws/jsii/blob/v1.145.0/packages/%40jsii/dotnet-runtime/src/Amazon.JSII.Runtime/Services/ServiceContainer.cs#L12)
keeps the service provider in a static field that nothing disposes.

**Repository mitigation.** Our test hosts bring their own service provider through the public
`ServiceContainer.ServiceProviderOverride` and dispose it with the test session, in
[`JsiiRuntimeSession`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/JsiiRuntimeSession.cs).
The package does not do this for an AppHost: the runtime belongs to the application, and other code may still use it.

**Closing trigger:** a jsii runtime release that deletes the folders reaches the AppHost through `Amazon.CDK.Lib`. Remove
the override from `JsiiRuntimeSession`.

## Live: AWS Lambda wrapper projects accumulate in the system temp directory

**Effect.** Repeated Lambda integration runs can exhaust a user's temporary-file
quota before the filesystem itself is full. On a quota-limited tmpfs this first
appeared as an Aspire DCP initialization timeout: DCP could not write its
kubeconfig. A later reproduction exposed `IOException: Disk quota exceeded`
while writing a Lambda wrapper project. A storage differential reproduced DCP's
quota error with no kubeconfig on tmpfs and successful kubeconfig creation on
disk; this establishes the mechanism, not the unrecorded native error of every
earlier timeout.

**Owner and root cause.** In `Aspire.Hosting.AWS` 17.0.0,
[`ProjectUtilities.CreateExecutableWrapperProject`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Utils/ProjectUtilities.cs#L153-L189)
writes a wrapper project under a GUID directory in the canonical process temp
path. [`LambdaBeforeStartEventHandler`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/LambdaBeforeStartEventHandler.cs#L143-L155)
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

## Live: Aspire's Azure ARM client options are internal to DefaultArmClientProvider

In `Aspire.Hosting.Azure` 17.0.0 (`2d325b13`), the ARM client factory contract
[`IArmClientProvider`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Internal/IProvisioningServices.cs#L21)
and its implementation
[`DefaultArmClientProvider`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Internal/DefaultArmClientProvider.cs#L21-L56)
are `internal`. [`AzureProvisionerExtensions.AddAzureProvisioning`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/AzureProvisionerExtensions.cs#L55-L56)
registers `DefaultArmClientProvider` with a newly constructed `ArmClientOptions` stored in the private field `_options`, with no public `IOptions<ArmClientOptions>` or `ArmEnvironment` configuration hook. Without configuring `ArmClientOptions.Environment` and `ArmClientOptions.Transport`, `ArmClient` defaults to public Azure ARM (`https://management.azure.com`).

**Current handling:** [`ArmTargetGuard`](../src/Aspire.Hosting.LocalStack.Azure/Bridge/ArmTargetGuard.cs) resolves the registered `DefaultArmClientProvider` singleton and reads its `_options` field through .NET 10 `[UnsafeAccessor]` / `[UnsafeAccessorType]`, sets `Environment` and `Transport` (`LocalArmDelegatingHandler`) to the selected local HTTPS emulator, and verifies fail-closed that `options.Environment.Value.Endpoint` equals the local emulator endpoint before any ARM request leaves the host. [`Upstream_Aspire_ArmClientProvider_Seam_Contract_Matches_Pinned_Assembly`](../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Azure/AzureProvisioningTests.cs) pins the interface, implementation type, and `_options` field against the pinned `Aspire.Hosting.Azure` assembly before any network call. Run it on every Aspire upgrade. The missing public seam is tracked as a draft under [roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream); filing it needs owner approval.

**Removal condition:** `Aspire.Hosting.Azure` exposes a public API to configure `ArmClientOptions` (`Environment` and `Transport`) for run-mode provisioning. Switch `ArmTargetGuard` to that public API, update the contract test, and close this entry.

## Live: stopping the AppHost does not cancel Aspire's in-flight Azure deployment

**Effect.** This affects `LocalStack.Aspire.Hosting.Azure`'s reuse of Aspire's Azure provisioner for local
deployments ([ADR 0004](adr/0004-adopt-azure-resources.md)). If the AppHost stops while a deployment is running, the host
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

## Live: an AppHost start can freeze a GitHub Windows runner

Eight of our Windows runners were lost between 20 and 22 December 2026, all in the unit test step. GitHub reports "lost
communication" after 47 minutes or more, the test and step limits do not fire, and the log is gone.

Aspire 17 starts DCP, and DCP looks for Docker, Podman and WSL containers when no container runtime is named. GitHub's
`windows-2025` image has `wslc.exe` on `PATH`, so the probe starts a WSL virtual machine inside the runner. The runner
image has an open defect in which starting WSL freezes the machine
([actions/runner-images#14938](https://github.com/actions/runner-images/issues/14938)). Aspire's own CI
[names Docker on Windows](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/.github/workflows/run-tests.yml#L153-L160)
for this reason ([microsoft/aspire#21608](https://github.com/microsoft/aspire/pull/21608)).

We ran the unit tests three times in a row on each of 20 runners:

| `ASPIRE_CONTAINER_RUNTIME` | Runners | Virtual machine started | Runner frozen |
| --- | --- | --- | --- |
| Not set | 8 | On all 6 that left a record | 2 |
| `docker` | 12 | On none | 0 |

This proves that the setting stops the virtual machine. That it also stops the freezes is likely, because of the two
reports above, but 20 runners are too few to prove it. The runners that left a record always had more than 9 GB of free memory.

The [setup action](../.github/actions/setup-build/action.yml) sets the variable to `docker` on Windows. No test there
starts a container.

**When a Windows runner is lost again** with this setting, the explanation is wrong or not complete. Open this entry again
instead of only repeating the job.

**Closing trigger:** actions/runner-images#14938 is fixed in the image that we use, and 20 runners in a row finish the
unit tests three times without the setting.

## Live: Aspire.Hosting depends on a vulnerable YamlDotNet

Aspire.Hosting 17.0.0 to 17.0.2 depends on YamlDotNet 18.1.0, which a small crafted YAML document can crash
([GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)). NuGet's audit reports it as an error here.
`Directory.Build.props` raises it to the patched 18.1.2 for this repository's builds only. The published packages do not
carry the pin, so an AppHost still gets Aspire's version and may see the same audit warning; its author can reference the
patched version directly.

**Closing trigger:** the referenced Aspire.Hosting depends on 18.1.2 or later. Then remove the pin.

## Live: Floci advertises one base URL

**Effect.** Floci `2.5.0` (`53ebf2a`) and `2.7.0` (`EmulatorConfig.effectiveBaseUrl()`
and `SqsServiceConfig.EndpointStrategy`) compute advertised URLs from a single
configured `FLOCI_BASE_URL` (with optional `FLOCI_HOSTNAME` host replacement that
keeps the base URL's port). Unlike LocalStack's `SQS_ENDPOINT_STRATEGY=dynamic`,
there is no request-derived strategy.

**Current handling.** `AddFlociForAws` binds `FLOCI_BASE_URL` to the allocated host
view (`KnownNetworkIdentifiers.LocalhostNetwork`) so host callers and raw URL
callers reach the emulator. Container callers still succeed through their
configured container-network `AWS_ENDPOINT_URL`, while following the returned
host-view `QueueUrl` directly fails;
[`FlociEndpointContractTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociEndpointContractTests.cs)
pins both sides and dynamic port updates across restart. AppHosts whose
URL-following callers all run on the container network can override with
`floci.WithEnvironment("FLOCI_BASE_URL", floci.GetEndpoint("http"))`.
The repository pin remains `2.5.0` until a newer release is qualified.

**Closing trigger.** A qualified Floci release supports a request-derived base URL
for both host and container views. Switch `AddFlociForAws` to that setting and
update the container-caller assertion in `FlociEndpointContractTests`.

## Live: LocalStack does not return S3 object bytes after a graceful container replacement

On the pinned current image (`localstack/localstack:2026.11.1`) and on explicit
`localstack/localstack-pro:2026.11.1`, `PERSISTENCE=1` with a volume at
`/var/lib/localstack` does not make an S3 object's bytes survive Aspire replacing
the container. [Aspire 17.0.0 `DcpExecutor.StopAsync`](https://github.com/microsoft/aspire/blob/v17.0.0/src/Aspire.Hosting/Dcp/DcpExecutor.cs#L295-L330)
requests resource cleanup. The pinned DCP
[stops the container first](https://github.com/microsoft/dcp/blob/02587e8f87bc76cb01d6baf60314c693b7a88976/controllers/container_common.go#L151-L167)
and waits [10 seconds](https://github.com/microsoft/dcp/blob/02587e8f87bc76cb01d6baf60314c693b7a88976/controllers/container_controller.go#L58-L59)
before killing it. A round-4 local diagnosis saw SIGTERM, exit code 0, and logged
snapshot saves and loads. After replacement, `GetObject` returned HTTP 200 with the
original content length, and the body ended early (`ResponseEnded`). That happened
for `SNAPSHOT_SAVE_STRATEGY=ON_SHUTDOWN` with `SNAPSHOT_LOAD_STRATEGY=ON_STARTUP`
on `net10.0`, and for `ON_REQUEST` save with `ON_STARTUP` load on `net11.0`. On the
community current preset, the default strategies and `ON_REQUEST` saves with each
automatic load strategy restored S3 metadata and did not return the object bytes.
The trusted run on the previous head reported a missing bucket instead. Both fail
the replacement contract.

[LocalStack's persistence documentation](https://docs.localstack.cloud/aws/developer-tools/snapshots/persistence/)
says the default save strategy is `SCHEDULED` (every 15 seconds), `ON_SHUTDOWN`
saves during shutdown, and `ON_REQUEST` saves on each modifying call. The default
load strategy is lazy `ON_REQUEST`; `ON_STARTUP` loads before the first call.
`ON_SHUTDOWN` is documented as incomplete if shutdown is not clean. The observed
stop was graceful, and the byte failure still followed logged successful saves and
restores, including `ON_REQUEST`. `MANUAL` is not a setting the helper can set and
then leave to Aspire's replacement.

The package does not ship LocalStack `WithDataVolume`. A caller who wants the
native setting uses `WithEnvironment("PERSISTENCE", "1")` and their own volume.
Floci's `WithDataVolume` remains.
[`Data_Volume_Survives_Container_Replacement`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociEndpointContractTests.cs)
covers replacement for that backend.

**Closing trigger:** on the pinned licensed image, a documented save and load
strategy makes `GetObject` return the original object bytes after Aspire replaces
the container. Re-add LocalStack `WithDataVolume`, set that strategy in the helper,
and restore the replacement test.

## Closed: token-free legacy candidate was unverified

On 2026-10-17, the legacy candidate started without activation and passed the
shared scenarios; the current candidate was exercised with the supplied valid
entitlement. The integration added an explicit legacy preset and deferred secret
activation inputs. [Configuration](CONFIGURATION.md#runtime-selection-and-container-activation)
owns their precedence and migration guidance. This closes the candidate-selection
question, not vendor account/license management or the release gate. An October
full current run had an unexplained intermittent Lambda redirect timeout; a
passing diagnostic replay is not a fix. The [changelog](../CHANGELOG.md#1360---2026-11-15)
records the two subsequent clean-source pairs accepted by `validate-runtime`.
The earlier timeout's cause remains unknown. That package/test acceptance blocker stays
in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md), not labelled an upstream defect without evidence.

## Closed: Aspire annotation-collection race on Linux CI

Integration tests on the Linux CI job could fail en masse, every test at `0ms`, with `InvalidOperationException: Collection was modified` thrown from `LocalStackLambdaFixture.InitializeAsync`. The cause was an unsynchronized reader meeting a start-time writer: `DcpExecutor.RunApplicationAsync` enumerated annotation collections from parallel per-resource tasks while this package's `ConnectionStringAvailableEvent` callback added environment annotations to the same collections. In Aspire 13.4.6, `ResourceAnnotationCollection` was a plain `Collection<IResourceAnnotation>` with no synchronization. Slower two-core hosted runners widened the overlap, which is why it only ever surfaced on Linux CI.

Fixed upstream by [PR #18259](https://github.com/microsoft/aspire/pull/18259), which rebuilt the collection on an `ImmutableArray<T>` backing store with lock-free reads and locked writes, shipped in Aspire 13.5.0. Verified closed on 2026-10-16: at tag `v13.6.1`, `ResourceAnnotationCollection` is backed by `ThreadSafeAnnotationList`. Treat a recurrence as a new defect rather than this one.

The design-quality item the investigation raised separately is not closed and does not depend on this: moving environment-annotation registration out of the connection-string-available event to model-construction time. It stays in the [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) (W2), and it changes callback precedence — this package's callbacks currently run last *because* registration happens at event time.
