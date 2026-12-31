# Upstream Watch

Date: 2026-12-25

What is broken in code that is not ours, what we do about it meanwhile, and how you find out that it is fixed. A workaround here is not a design: each one has a way out.

Every entry answers the same questions in the same order: what is broken, what a user sees, what we do, and when our part can go.

## When you update a dependency

Read the entries of that dependency and run their tests. A test that fails says that the upstream code has changed; it does not say that the problem is solved. Then try the step under
"When it can go".

```sh
dotnet test --project tests/Aspire.Hosting.LocalStack.Unit.Tests -- --treenode-filter "/*/*/<ClassName>/*"
```

The Azure tests are in `tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests`. Tests marked with (i) are integration tests and need Docker.

**Which of the files that we link have changed?** Our pages and comments link the source of Aspire at one commit. In Bash, with a clone of Aspire that has both tags:

```sh
git -C <clone of microsoft/aspire> diff --stat v17.0.0 v17.0.2 -- \
  $(git grep -ohP 'microsoft/aspire/blob/\w{40}/\K[^)#\s"]+' -- docs src | sort -u)
```

Read the changes in the files that it lists, and then move the links to the new commit. For `Aspire.Hosting.AWS`, take a clone of `aws/integrations-on-dotnet-aspire-for-aws` and put that name into the pattern.

| You update | Entry | Tests |
| --- | --- | --- |
| Aspire | [Settings get lost after an early evaluation](#live-appending-an-environment-callback-after-a-gather-can-drop-settings) | `AwsWorkloadAutoWirePhaseTests`, `AwsIdentitySentinelTests` |
| Aspire | [No hook before DCP starts](#live-no-supported-hook-between-hosted-startingasync-and-dcp-start) | `AwsIdentitySentinelTests`, `LocalStackActivationTests`, `AzureCompositionTests` |
| Aspire | [Dashboard rows placed by name](#live-the-dashboard-places-rows-through-properties-without-a-public-name) | none; look at the dashboard as the entry says |
| Aspire | [Azure address in a private field](#live-aspires-azure-arm-client-options-are-internal-to-defaultarmclientprovider) | `AzureProvisioningTests` |
| Aspire | [Health checks sign in as the developer](#live-aspires-health-checks-of-azure-resources-sign-in-as-the-developer) | `AzureHealthCheckTests`; look for new checks as the entry says |
| Aspire | [Links to the real portal](#live-aspire-links-a-deployment-on-an-emulator-to-the-real-azure-portal) | `FlociAzureFunctionsTests` (i) |
| Aspire | [Azure deployment is not canceled](#live-stopping-the-apphost-does-not-cancel-aspires-in-flight-azure-deployment) | none; try it as the entry says |
| Aspire | [Generated file, two AppHosts](#live-two-apphosts-cannot-create-the-same-generated-file-at-once) | `EmulatorAwsFilesTests` guards our part; try it as the entry says |
| Aspire | [An inherited variable stays](#live-a-program-cannot-start-without-one-variable-of-the-apphost) | none; read the source as the entry says |
| Aspire | [Vulnerable YamlDotNet](#live-aspirehosting-depends-on-a-vulnerable-yamldotnet) | none; a restore without our pin, as the entry says |
| Aspire | [`aspire add` does not find our packages](#live-aspire-add-does-not-find-our-packages) | none; try it as the entry says |
| Aspire or `Aspire.Hosting.AWS` | [Template after the build](#live-aws-template-creation-after-apphost-build-needs-isolated-services), [failed provisioning](#live-aws-provisioning-failures-are-not-terminal-to-aspire-waits) | `DetachedResourceBuilderTests`, `CdkBootstrapProvisioningTests` |
| `Aspire.Hosting.AWS` | [Internal types known by name](#live-internal-aws-hosting-types-recognized-by-name) | `AwsUpstreamTypesTests`, `WorkloadAutoWireTests`, `EventSourcePollerAutoWireRuleTests` |
| `Aspire.Hosting.AWS` | [No CloudFormation in TypeScript and Go](#live-aspirehostingaws-has-no-cloudformation-methods-for-typescript-and-go) | none; look at its exports as the entry says |
| `Aspire.Hosting.AWS` | [Files of a CDK stack](#live-aspirehostingaws-does-not-upload-the-files-of-a-cdk-stack) | none; try it as the entry says. `AllowedCompositionTests` and `check-apphosts` guard our part |
| `Aspire.Hosting.AWS` | [Real STS call](#live-the-aws-hosting-integration-validates-a-visible-aws-profile-against-real-sts), [old Lambda test tool](#live-the-lambda-test-tool-bundles-an-aws-sdk-that-signs-custom-endpoint-requests-for-us-east-1) | `AwsProfileCheckTests` for the STS call; for the tool, read the source as the entry says |
| `Aspire.Hosting.AWS` | [Lambda folders in temp](#live-aws-lambda-wrapper-projects-accumulate-in-the-system-temp-directory) | the Lambda tests without the cleanup, as the entry says |
| `Aspire.Hosting.AWS` or the AWS SDK | [CDK uploads through hooks](#live-cdk-asset-uploads-are-redirected-through-process-global-aws-sdk-hooks) | `CdkAssetUploadRedirectTests`, `CdkCredentialsOverrideTests` notice a change of the SDK. For a new option in `IAWSSDKConfig`, read the source |
| `Amazon.CDK.Lib` | [CDK folders in temp](#live-the-cdk-runtime-leaves-its-folders-in-the-temp-directory) | none; look at the temp folder |
| CommunityToolkit Floci | [Emulators known by name](#live-communitytoolkit-floci-emulators-recognized-by-name) | `TypesKnownByNameTests`, `CommunityToolkitAzureTypesTests` |
| The AWS CLI | [Version 1 ignores the endpoint](#live-aws-cli-version-1-ignores-the-endpoint-for-some-services) | none; try it as the entry says |
| LocalStack.Client | [Same values in both families](#live-localstackclient-identical-value-contract) | `ClientStyleStandardSettingsTests` (i) |
| LocalStack image | [Lost S3 files](#live-localstack-does-not-return-s3-object-bytes-after-a-graceful-container-replacement) | none; try it as the entry says |
| Floci AWS image | [One address](#live-floci-advertises-one-base-url) | `FlociEndpointContractTests` (i) |
| Floci Azure image | [Key Vault does not work](#live-key-vault-does-not-work-on-floci-azure) | none; try it as the entry says |
| Floci Azure image | [No revocation list](#live-floci-azure-per-run-certificates-publish-no-crl-or-ocsp-endpoints) | none; look at the certificate as the entry says |
| The LocalStack Azure image or `Azure.Core` | [Sign-in needs a forwarder](#live-localstack-azure-gives-out-no-managed-identity-token-under-its-own-name) | `LocalStackAzureSignInTests` (i), needs a token |
| Slopwatch | [Settings are ignored](#live-slopwatch-config-does-not-set-the-failure-threshold-or-scan-exclusions) | `check-source` |
| The Windows image of our CI | [Frozen runner](#live-an-apphost-start-can-freeze-a-github-windows-runner) | none; the entry says how often to run |

No report has been sent upstream unless an entry links one. Drafts are listed under [roadmap W9](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#w9--upstream). Sending one is the maintainer's decision.

## Live: appending an environment callback after a gather can drop settings

**What is broken.** Aspire 17.0.0 evaluates the environment of a resource once and keeps the result of each callback. When somebody adds a callback later and evaluates again, Aspire
[takes the kept result](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/EnvironmentCallbackAnnotation.cs#L86-L96) of the first callback but
[does not apply it](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/EnvironmentVariablesConfigurationGatherer.cs#L16-L53) to the new environment.

**What a user sees.** An app starts without a setting that the AppHost gives it. It happens only when code in the AppHost evaluates the environment before our package has added its
callbacks. Our check of real AWS addresses does not see that app either.

**What we do.** The package adds its callbacks as early as it can: in the builder phase, and for late resources before the orchestrator starts. It never evaluates an environment itself
there.

**When it can go.** [`Preexisting_Workload_Loses_Its_Setting_When_Gathered_Before_Wiring`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/AwsWorkloadAutoWirePhaseTests.cs) and
`Workload_Gathered_Before_Wiring_Loses_Its_Original_Setting` hold the defect. When they fail because the setting is there, the defect is gone. Turn them around, and delete the note in the
[guide](CONFIGURATION.md#what-the-guarantee-covers).

## Live: no supported hook between hosted StartingAsync and DCP start

**What is broken.** We need a last look at the model after every other extension has finished and before Aspire prepares the first container. Aspire 17.0.0 has no event for that:
`BeforeStartEvent` [comes too early](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/DistributedApplication.cs#L481-L491), and the
[orchestrator](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Orchestrator/OrchestratorHostService.cs#L32-L41) starts DCP as a hosted service that is
[registered before any extension](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/DistributedApplicationBuilder.cs#L602-L606).

**What a user sees.** An AppHost that starts hosted services concurrently [is refused](CONFIGURATION.md#supported-combinations). With concurrent start, .NET would start the orchestrator
although our check has failed.

**What we do.** The package puts its own hosted services directly before the orchestrator in the service list. It finds the orchestrator by the name of its type, and it refuses to start
when it does not find it. .NET starts hosted services in this order, after every `StartingAsync` is done.

**When it can go.** Aspire offers a hook that runs after every `StartingAsync` and before DCP prepares resources. Move all four services there. `AwsIdentitySentinel` and `AzurePreOrchestratorGuard`
stop what would reach a real cloud; `LocalStackActivationImageCapture`, once in each package, reads the image before the token is given out. Three tests hold the order today, on a real
host without DCP. Replace them with tests of the hook:

- [`Sentinel_Starts_Before_The_Real_Aspire_Orchestrator`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsIdentitySentinelTests.cs)
- [`Capture_Is_Registered_Before_The_Aspire_Orchestrator_In_The_Built_Host`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/LocalStack/LocalStackActivationTests.cs)
- [`PreOrchestrator_Guard_Is_Registered_Before_The_Real_Aspire_Orchestrator`](../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Azure/AzureCompositionTests.cs)

No test holds it for the Azure image capture; it uses the same method as the guard.

## Live: Internal AWS hosting types recognized by name

**What is broken.** The package has to know which app uses which CloudFormation or CDK stack, and which programs are the SQS and DynamoDB pollers of AWS. `Aspire.Hosting.AWS` 17.0.0 has
types for both, and all are internal: [`CloudFormationReferenceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationReferenceAnnotation.cs#L13-L19),
[`ConstructReferenceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CDK/ConstructReferenceAnnotation.cs#L14-L25), [`SDKResourceAnnotation`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SDKResourceAnnotation.cs#L5-L11),
[`SQSEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/SQSEventSourceResource.cs#L6-L8) and [`DynamoDBStreamsEventSourceResource`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Lambda/DynamoDBStreamsEventSourceResource.cs#L6-L8). A bare
`WaitFor(stack)` [looks almost the same](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ResourceBuilderExtensions.cs#L2844-L2849), but the app does not use the stack then.

**What a user sees.** Nothing today. If a new version renames a type or its property, the start stops with an `InvalidOperationException` that names the type and the version of
`Aspire.Hosting.AWS`. It stops only when the AppHost has something of `Aspire.Hosting.AWS` that could be of this type: an annotation of that package on a resource where we look for one, or for
the pollers any program that the package starts, such as the Lambda emulator. A version that keeps the old type and uses a new one beside it is not noticed at the start; the tests named below notice it when we raise the version.

**What we do.** The package compares full type names, and reads the name of the app from the two reference annotations through an accessor for their internal property. It checks the name
and the assembly first. The rule for the pollers also depends on the text in `SQS_EVENTSOURCE_CONFIG` and `DYNAMODB_STREAMS_EVENTSOURCE_CONFIG`: comma-separated `Key=Value` entries, from
which it removes `Profile` and `Region`.

**When it can go.** `Aspire.Hosting.AWS` says publicly which resource uses a stack, and keeps `WaitFor` apart from it. Use that in `AwsUpstreamTypes`, and let
[`AwsUpstreamTypesTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsUpstreamTypesTests.cs) test it. That class reads real annotations made through the public methods;
[`WorkloadAutoWireTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/WorkloadAutoWireTests.cs) covers each kind of reference, and
[`EventSourcePollerAutoWireRuleTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AutoWire/EventSourcePollerAutoWireRuleTests.cs) the text of the pollers.

## Live: Aspire.Hosting.AWS has no CloudFormation methods for TypeScript and Go

**What is broken.** `Aspire.Hosting.AWS` 17.0.0 gives AppHosts in TypeScript and Go its methods for Lambda, API Gateway, DynamoDB Local and the AWS configuration, but none for CloudFormation or
CDK. Its [design](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/docs/polyglot-design.md) gives a reason only for the event source methods that take
CDK and CloudFormation types: these have no clean form in TypeScript. It does not mention the methods that deploy a stack. Reported as
[aws/integrations-on-dotnet-aspire-for-aws#262](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/issues/262).

**What a user sees.** Without our methods, `addAWSCloudFormationTemplate` does not exist in these languages.

**What we do.** [`CloudFormationExports`](../src/Aspire.Hosting.LocalStack/Aws/CloudFormationExports.cs) calls AWS's own C# methods and holds no logic, except that a relative path starts at the
folder of the AppHost. The names differ from those that AWS would choose, because Aspire
[keeps only one](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.RemoteHost/AtsCapabilityScanner.cs#L1009-L1100) of two methods with the same name
on the same type: the one whose assembly comes first in the alphabet, which is AWS's. `aspire restore` does not mention it. With equal names, an update of AWS's package would replace our
methods in the AppHosts of our users.

**When it can go.** With a new `Aspire.Hosting.AWS`, search its source for `AspireExport` under `CloudFormation`. When the methods are there, name them in the
[guide](CONFIGURATION.md#a-cloudformation-template-in-typescript-or-go) and the upgrade guide, and remove ours with the next major version. Until then both work side by side.

## Live: Aspire.Hosting.AWS does not upload the files of a CDK stack

**What is broken.** `Aspire.Hosting.AWS` 17.0.0 deploys a CDK stack without its files. The CDK runs in Node, and .NET gets the list of files with its base type only, so
[`OfType<AssetManifestArtifact>()`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/CDKStackResourceProvisioner.cs#L32) finds nothing. A program with one file shows it without an emulator, with `Amazon.CDK.Lib` 2.262.0
and 2.278.0. By this code, real AWS is affected too; we did not try that. Reported as
[aws/integrations-on-dotnet-aspire-for-aws#259](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/issues/259); our fix is
[#261](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/pull/261). A template that a TypeScript or Go program wrote gets no upload with this fix either.

**What a user sees.** Nothing on an emulator. On real AWS, by this code, a Lambda function with `Code.FromAsset` and a `BucketDeployment` fail with `The specified key does not exist`.

**What we do.** [`CdkFileUploadClient`](../src/Aspire.Hosting.LocalStack/Aws/CloudFormation/CdkFileUploadClient.cs), the CloudFormation client of each stack, reads the list `*.assets.json` beside the
template and uploads the files, before it sends the request that starts the deployment. Our upload and that of AWS can run together: the key of a file is the hash of its content.

**When it can go.** For C#: a released `Aspire.Hosting.AWS` has the fix. Do not give the client the template of an `IStackResource` any more (`CloudFormationAutoWireRule`), and the C# case of
`AllowedCompositionTests` has to stay green. For TypeScript and Go: AWS uploads the files of such a template too. Then remove the client, and the file list from `CdkBootstrapTemplate`, if AWS adds the bootstrap as well.

## Live: CDK asset uploads are redirected through process-global AWS SDK hooks

**What is broken.** `Aspire.Hosting.AWS` uploads CDK files with S3 and STS clients [that it builds itself](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/CDKAssetUploader.cs#L211-L244). Its public
[configuration](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/IAWSSDKConfig.cs#L29-L43) has only a profile and a region, no address and no keys.

**What a user sees.** Nothing in the usual AppHost. Because the hooks belong to the whole process, other S3 and STS clients that the AppHost creates with only a region go to the emulator too, until the
process ends. A client with an address of its own is left alone, unless this address is the same as the one in the environment.

**What we do.** The package sets the keys of the emulator for the whole process, and a customizer in the pipeline of the SDK replaces the address of S3 and STS requests (`Aws/Cdk/`).

**When it can go.** `IAWSSDKConfig` takes an address and keys, or the uploader lets us create its clients. Use that, and remove both hooks with their tests,
[`CdkAssetUploadRedirectTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkAssetUploadRedirectTests.cs) and [`CdkCredentialsOverrideTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkCredentialsOverrideTests.cs).

## Live: AWS template creation after AppHost build needs isolated services

**What is broken.** The package adds the CDK bootstrap after `Build()`. The public
[method for a template](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/CloudFormation/CloudFormationExtensions.cs#L24-L35) always
[registers services](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Provisioning/AWSProvisionerExtensions.cs#L21-L35), also when they exist, and after `Build()` the service collection is read-only. The type of the template is internal, so we cannot create it
ourselves.

**What a user sees.** Nothing.

**What we do.** The package calls the public method on a builder of its own, throws the registered services away, and takes only the template.

**When it can go.** `AddAWSProvisioner` uses `TryAddKeyedSingleton`, or AWS has a method that creates a template without a builder. Then the isolated builder and
[`DetachedResourceBuilderTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/DetachedResourceBuilderTests.cs) can go. The order, bootstrap before every stack, has to stay;
[`CdkBootstrapProvisioningTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkBootstrapProvisioningTests.cs) holds it.

## Live: AWS provisioning failures are not terminal to Aspire waits

**What is broken.** When a stack fails, `Aspire.Hosting.AWS` reports the state [`Failed to Provision`](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/AWSBeforeStartEventHandler.cs#L153-L161). Aspire
[does not know](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/ResourceNotificationService.cs#L463-L472) that this state is final.

**What a user sees.** Something that waits for the failed stack waits forever.

**What we do.** Only for the CDK bootstrap, the package turns this state into `FailedToStart`, so that the CDK stacks stop too.

**When it can go.** AWS reports a state that Aspire knows. Remove the observer and keep the failure case in [`CdkBootstrapProvisioningTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/Cdk/CdkBootstrapProvisioningTests.cs), which runs AWS's
own handler. It has to stay green without the observer.

## Live: the AWS hosting integration validates a visible AWS profile against real STS

**What is broken.** `Aspire.Hosting.AWS` 17.0.0 calls the real `sts:GetCallerIdentity` in the background, also when an emulator is on. It does so in run mode, in two places: when the AppHost
starts with a CloudFormation or CDK stack or a Lambda function, and the AWS SDK finds a profile with the name in `AWS_PROFILE`, otherwise `default`; and for each AWS SDK configuration, when it prepares a
program that uses one, directly or through its stack
([where](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SdkUtilities.cs#L79-L94), [the call](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/SdkUtilities.cs#L130)). `WithSdkValidation(false)` turns this off for a configuration of your own, but not for the default profile.

**What a user sees.** With the emulator off, a request to real AWS with the developer's identity for the default profile and for each configuration, and a warning or an error in the log when it fails. Nothing is changed in the account.

**What we do.** While an emulator is on, the package answers this one operation itself, before the AWS SDK reads a credential or starts a login
([`AwsProfileCheck`](../src/Aspire.Hosting.LocalStack/Aws/AwsProfileCheck.cs)). A client that is created with credentials or an address, in its constructor or its configuration, is not answered, so the upload of CDK files stays as it is. Two limits:

- The hook of the AWS SDK belongs to the process, and nothing in a request says which AppHost sent it. An AppHost without an emulator gets the answer of real AWS as soon as the last AppHost with one is
  disposed. While both run in one process, it gets the local answer too.
- AWS's package remembers each pair of profile and region that it has checked, for the whole process. An AppHost without an emulator that starts later does not check such a pair again.

Our container tests still hide the profiles ([how](engineering/quality-gates.md#keep-integration-tests-off-real-aws)), so that no other client can find one.

**When it can go.** Read `ValidateSdkConfigAsync` in the new version. When the check runs only on request, or an AppHost can turn it off for the default profile too, turn it off when an emulator is on, and
delete the hook. [`AwsProfileCheckTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/AwsProfileCheckTests.cs) has to stay green without it.

## Live: CommunityToolkit Floci emulators recognized by name

**What is broken.** Nothing, but two packages do not know each other. `CommunityToolkit.Aspire.Hosting.Floci` 17.0.0 has emulators of its own for AWS and Azure,
[`FlociAwsContainerResource`](https://github.com/CommunityToolkit/Aspire/blob/2f40b6ddfb664ca38623b830964efa6a4abaaa45/src/CommunityToolkit.Aspire.Hosting.Floci/FlociAwsContainerResource.cs#L8) and `FlociAzureContainerResource`. With ours in the same AppHost, calls to
one cloud would go to two places.

**What a user sees.** The start stops with an error that names both and asks for one.

**What we do.** Each package compares the exact type name of its cloud, so that it does not need a reference to the toolkit. It does not look at the base class, because all emulators of the toolkit share it.

**When it can go.** The toolkit's emulator works with our automatic settings. Replace both checks, and remove [`TypesKnownByNameTests`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/Aws/TypesKnownByNameTests.cs) and
[`CommunityToolkitAzureTypesTests`](../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Azure/CommunityToolkitAzureTypesTests.cs), which hold the names.

## Live: LocalStack Azure gives out no managed identity token under its own name

**What is broken.** `localstack/localstack-azure:2026.12.0` and 2026.12.2 give out managed identity tokens only when the request is addressed to `169.254.169.254`, which an app
beside the emulator cannot reach. Under its own name the image answers 404. The storage names of the image also point to `127.0.0.1`, which is the wrong place in another container. Signing in with invented values is no way around that: `EnvironmentCredential` in `Azure.Core` 1.63.0 first asks
`login.microsoftonline.com` for information about the cloud, also when another sign-in address is set, and no environment variable turns that off.

**What a user sees.** Nothing, as long as [our part](CONFIGURATION-AZURE.md#what-works-on-localstack-azure-today) works. Floci Azure is not affected.

**What we do.** `LocalStackAzureIdentityForwarder` adds a script to LocalStack's container that passes the request on with the right address. An app in a container also gets a host entry for each storage
name of the deployment.

**When it can go.** An image gives out a token under its own name. The test `LocalStack_Gives_Out_No_Token_Under_Its_Own_Name` in
[`LocalStackAzureSignInTests`](../tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Azure/LocalStackAzureSignInTests.cs) fails when that happens, because it expects the 404 there. It fails for any other answer too, so look at it first. With a token, point the app at the emulator itself, delete that part of the script, and run the other tests of that class. The host entries can go when the image gives out a storage address that
another container can use.

## Live: Key Vault does not work on Floci Azure

**What is broken.** `floci/floci-az:0.20.0` has two gaps. It cannot deploy a secret of a vault through ARM ([floci-az#1067](https://github.com/floci-io/floci-az/issues/1067)). And it always says that it is
`vault.azure.net`, so the Key Vault client for .NET refuses every local address ([floci-az#1068](https://github.com/floci-io/floci-az/issues/1068)).

**What a user sees.** The deployment of a vault stops with a message: Floci refuses the declared secret, and the package refuses the address of the vault. The [guide](CONFIGURATION-AZURE.md) says that Key Vault
does not work there.

**What we do.** The package has no rule for the address of a vault on Floci, because the client would refuse it. Key Vault works on LocalStack Azure.

**When it can go.** Both reports are closed with a release of Floci Azure. Then give the vault its line in
[`AzureEndpointTranslator`](../src/Aspire.Hosting.LocalStack.Azure/Bridge/AzureEndpointTranslator.cs), run the app of
[`LocalStackAzureSignInTests`](../tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Azure/LocalStackAzureSignInTests.cs), which reads a declared secret, on Floci, and change the guide.

## Live: Floci Azure per-run certificates publish no CRL or OCSP endpoints

**What is broken.** The certificates of `floci/floci-az:0.20.0` do not say where to ask whether they were revoked. A .NET client that asks anyway gets `RevocationStatusUnknown` and refuses the connection.

**What a user sees.** Nothing.

**What we do.** The package's own requests to Floci trust only Floci's certificate and check the host name, and they do not ask for revocation
([`FlociAzureCaTrust`](../src/Aspire.Hosting.LocalStack.Azure/Floci/FlociAzureCaTrust.cs)). [`FlociAzureIdentityAndAddressTests`](../tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Azure/FlociAzureIdentityAndAddressTests.cs) checks that a wrong certificate is refused.

**When it can go.** `openssl x509 -noout -text` on the certificate from `/_floci/tls-cert` shows an address for a revocation list or OCSP, and it is on the machine or in the container network, not public. Turn the question on in
`FlociAzureCaTrust`.

## Live: AWS CLI version 1 ignores the endpoint for some services

**What is broken.** Version 1 of the AWS CLI [has a list of addresses of its own](https://github.com/aws/aws-cli/blob/1.44.45/awscli/customizations/overridesslcommonname.py). When the command has no `--endpoint-url` and the
list has the service and the region, that address wins over `AWS_ENDPOINT_URL` and `AWS_ENDPOINT_URL_<SERVICE>`. The report is [aws-cli 8737](https://github.com/aws/aws-cli/issues/8737), open since June 2024.

| Service | Regions in the list of 1.44.45 |
| --- | --- |
| `sqs`, `health` | almost all |
| `emr` | most, but not `us-east-1` and `eu-central-1` |
| `rds`, `docdb`, `neptune` | `us-east-1` only |

S3, DynamoDB, STS, SNS, Lambda and SSM use the variable. Version 2 uses it for `sqs`, `emr`, `rds`, `docdb` and `neptune` too (tried on 2.32.0).

**What a user sees.** The command calls real AWS although the emulator is on. AWS refuses the emulator's keys, for SQS with `InvalidClientTokenId`.

**What we do.** Nothing in code: no environment variable turns the list off. The [guide](CONFIGURATION.md#what-the-guarantee-covers) says to use version 2 or `--endpoint-url`. Our tests
need version 2. With version 1, `Python_And_The_Aws_Cli_Reach_The_Emulator` stops at a closed proxy instead of reaching AWS.

**When it can go.** The issue is closed and a release of version 1 has the fix. Try it without a network, so that nothing can reach AWS. The LocalStack images contain version 1:

```sh
docker run --rm --network none --entrypoint aws -e AWS_ENDPOINT_URL=http://emulator.invalid -e AWS_REGION=us-east-1 -e AWS_DEFAULT_REGION=us-east-1 \
  -e AWS_ACCESS_KEY_ID=test -e AWS_SECRET_ACCESS_KEY=test localstack/localstack:4.14.0 sqs list-queues
```

The error names the address that the CLI wanted. Today it is `https://queue.amazonaws.com/`. It is fixed only when it is `http://emulator.invalid/`: without the region or the keys, the CLI stops before it chooses
an address. Then delete the note in the guide.

## Live: LocalStack.Client identical-value contract

**What is broken.** LocalStack.Client 3.0.0 does not read `AWS_ENDPOINT_URL` and `AWS_REGION` itself, but the AWS SDK below it does. When these two and the `LocalStack__*` settings name different places, one request
follows both.

**What a user sees.** Nothing, because the package gives both families [the same values](CONFIGURATION.md#one-emulator-in-both-setting-families). We measured what happens otherwise: with another `AWS_REGION`, S3 creates the
bucket in that region and SQS signs for it; without `AWS_REGION`, SQS signs for `us-east-1` (`AWSSDK.Core` 4.1.1.2; [older versions differ](CONFIGURATION.md#aws-sdk-style-notes)).

**What we do.** `AwsConnectionSettings` writes both from one place ([why](architecture/hosting-model.md#connection-styles-are-written-by-one-owner)).
[`ClientStyleStandardSettingsTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/ConnectionStyles/ClientStyleStandardSettingsTests.cs) (i) runs LocalStack.Client and the plain SDK in one app against the emulator.

**When it can go.** LocalStack.Client 3.1.0 is released. It [has tests of its own](https://github.com/localstack-dotnet/localstack-dotnet-client/blob/345412e036d18ef12b981d89d8b579e2cc60beb2/docs/reference/endpoint-behavior.md#L19-L21) for identical values
(rows B1 and B3). Run `ClientStyleStandardSettingsTests` with the released package, then delete this entry.

## Live: Slopwatch config does not set the failure threshold or scan exclusions

**What is broken.** Slopwatch 0.5.0 reads `.slopwatch/config.json`, but ignores `failOn`, `exclude` and `excludePatterns` in it
([Aaronontheweb/dotnet-slopwatch#168](https://github.com/Aaronontheweb/dotnet-slopwatch/issues/168)). A plain `analyze` ends with 0 although there is a new warning.

**What a user sees.** Nothing. It concerns only this repository.

**What we do.** `check-source` calls Slopwatch with these settings as arguments.

**When it can go.** With a new version, add a warning on purpose and one in an excluded folder, and run plain `dotnet slopwatch analyze`. When it fails for the first and not for the second, move the settings into
the file and remove the wrapper.

## Live: the Lambda Test Tool bundles an AWS SDK that signs custom-endpoint requests for `us-east-1`

**What is broken.** On a machine without the tool, `Aspire.Hosting.AWS` 17.0.0 installs `Amazon.Lambda.TestTool` 0.14.1. That version contains an old AWS SDK, `AWSSDK.Core` 4.0.6.1, which signs every request to an
address of your own for `us-east-1`. Version 0.17.0 contains 4.1.1.3 and signs correctly. Reported as
[aws/integrations-on-dotnet-aspire-for-aws#258](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/issues/258).

**What a user sees.** Outside `us-east-1`, a Lambda function behind a DynamoDB stream [never runs](CONFIGURATION.md#lambda-event-sources-outside-us-east-1). Behind an SQS queue it runs on LocalStack, but not on Floci.

**What we do.** The package gives the Lambda and API Gateway tools keys and a region, but no address, so that they sign nothing wrong. It asks the tool for its version when
an event source starts, and [warns](../src/Aspire.Hosting.LocalStack/Aws/AutoWire/LambdaTestToolWarning.cs) when that version is too old. The guide and the Lambda playground ask for 0.17.0. The playground is tested in `us-east-1` with the
default version and in `us-west-2` with 0.17.0.

**When it can go.** Look at `Constants.DefaultLambdaTestToolVersion` in the new version of `Aspire.Hosting.AWS`; `main` still had 0.14.1 on 2026-12-23. When it is 0.17.0 or later and we require that release, remove `LambdaTestToolWarning`,
the line with the version from the Lambda playground, the section from the guide, the limitation from `README.md`, and the notes of rows 41 and 42 of the [feature table](feature-table.md).

**If a user reports a wrong region from an app of their own,** the guide says [which versions of `AWSSDK.Core`](CONFIGURATION.md#aws-sdk-style-notes) sign for it.

On NuGet, `Amazon.Lambda.TestTool` 1.0.0 is not a newer version
of the tool but an old, unlisted package.

## Live: the CDK runtime leaves its folders in the temp directory

**What is broken.** jsii, on which the AWS CDK runs in .NET, does not delete its folders when the process ends ([aws/jsii#5386](https://github.com/aws/jsii/issues/5386), measured with `Amazon.JSII.Runtime` 1.143.0 and 1.145.0).

**What a user sees.** Every start of an AppHost with a CDK stack leaves two folders with random names in the temp folder, about 60 MB.

**What we do.** Nothing in the package: the runtime belongs to the application, and other code can still use it. Our tests bring their own service provider and dispose it
([`JsiiRuntimeSession`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/JsiiRuntimeSession.cs)).

**When it can go.** With a new `Amazon.CDK.Lib`, start the CDK playground once and look at the temp folder. When nothing is left, remove `JsiiRuntimeSession`.

## Live: AWS Lambda wrapper projects accumulate in the system temp directory

**What is broken.** For each Lambda function, `Aspire.Hosting.AWS` 17.0.0 [writes a small project](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/blob/b7932fc94809151a155d0de066dc78e075e6e0a9/src/Aspire.Hosting.AWS/Utils/ProjectUtilities.cs#L153-L189) into the temp folder and never deletes it.

**What a user sees.** The temp folder grows with every start. When a quota is full, Aspire fails at the start with a timeout of DCP, or with `Disk quota exceeded`.

**What we do.** Nothing in the package. The Lambda fixture of our tests deletes the folders that its own AppHost created, after the AppHost has ended: the running function still needs them. A folder stays when the test process is killed, or
when AWS fails while it writes the project.

**When it can go.** A new version deletes the project itself, or lets us choose the folder. Run the Lambda tests without the cleanup and look at the temp folder, also after a failed start and after Ctrl+C.

## Live: the dashboard places rows through properties without a public name

**What is broken.** The dashboard draws a row below another one, and sorts rows, by two properties: `resource.parentName` and `resource.displayOrder`. Aspire 17.0.0 has
[no public name for them](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Shared/Model/KnownProperties.cs), and it sets the first one only for resources that are in
the model before the start.

**What a user sees.** Nothing today. When Aspire renames them, [the rows of the AWS services](CONFIGURATION.md#what-is-inside-the-emulator) stand beside the emulator in place of below it, or change
their order from start to start.

**What we do.** [`EmulatorInventoryRows`](../src/Shared/Inventory/EmulatorInventoryRows.cs) writes both properties by their text.

**When it can go.** Aspire makes the names public, or offers a method that places a resource which appears after the start. To check an update, start an AppHost with Floci, create an SNS topic, an
SQS queue and a Step Functions state machine, and look at the dashboard: the three rows have to be below the emulator, sorted by name.

## Live: Aspire's Azure ARM client options are internal to DefaultArmClientProvider

**What is broken.** Aspire's Azure provisioner always deploys to `management.azure.com`. The options that could change this are in the private field `_options` of the internal
[`DefaultArmClientProvider`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Internal/DefaultArmClientProvider.cs#L21-L56).

**What a user sees.** Nothing today. If a new version changes the field, a deployment stops with `Aspire ARM client seam '_options' is not usable; provisioning stopped`. It never goes to real Azure instead.

**What we do.** [`ArmTargetGuard`](../src/Aspire.Hosting.LocalStack.Azure/Bridge/ArmTargetGuard.cs) sets the address and the transport in this field and reads them back before each deployment
([how](architecture/hosting-model.md#what-stops-a-deployment-from-reaching-real-azure)).

**When it can go.** `Aspire.Hosting.Azure` has a public option for the address and the transport in run mode. Use it in `ArmTargetGuard`, and change
[`Upstream_Aspire_ArmClientProvider_Seam_Contract_Matches_Pinned_Assembly`](../tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Azure/AzureProvisioningTests.cs), which holds the type and the field today.

## Live: Aspire's health checks of Azure resources sign in as the developer

**What is broken.** The health checks that Aspire gives to blobs, a blob container, queues, a queue, a Kusto cluster, and a Kusto database use `DefaultAzureCredential` when the resource is not one of Aspire's own emulators
([Storage](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure.Storage/AzureStorageExtensions.cs#L683-L705), [Kusto](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure.Kusto/AzureKustoBuilderExtensions.cs#L321-L333)).
Aspire has no setting for another credential there.

**What a user sees.** For Storage nothing, as long as our part works. A Kusto cluster beside an Azure emulator stops the start, and so do `AsAzureSqlDatabase()`, `AsAzurePostgresFlexibleServer()` and `AsAzureRedis()`. Without
our part, the AppHost would sign in to real Azure while an emulator is on.

**What we do.** `AzureAdoptedHealthCheckPostConfigure` [replaces the checks of Storage](architecture/hosting-model.md#the-health-checks-of-storage). The start stops for every other check that has
Aspire's name, `<resource>_check`, or that one of Aspire's Azure packages creates in its own code.

**Check with every new Aspire version.** Two kinds of checks would still sign in without a word, when their name is not `<resource>_check`. The first comes from a library that is none of Aspire's Azure packages (`Aspire.Hosting.Azure` and `Aspire.Hosting.Azure.*`). The
second is registered by such a package as an object or a type (`AddCheck`): then the library of Microsoft creates it, and we read that name. In 17.0.0 there is neither. Search the `Aspire.Hosting.Azure.*` packages for
`WithHealthCheck`, and look at the name and at the way it is registered. `AzureHealthCheckTests` holds the rest.
Look also whether `RunAsFoundryLocal` still gives its resource the
[mark of an emulator](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Foundry/FoundryExtensions.cs#L223) and nothing else that we read.
Our tests know Foundry Local only as a look-alike with that mark.

**When it can go.** Aspire takes the credential of these checks from the AppHost, as it does for the deployment. Then give it the credential of the emulator and delete the class.

## Live: Aspire links a deployment on an emulator to the real Azure portal

**What is broken.** Aspire 17.0.0 writes the [fixed address `portal.azure.com`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Shared/AzurePortalUrls.cs#L14-L15) for every deployment, also when it went to an emulator: as
[a link on the row](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Provisioners/BicepProvisioner.cs#L686-L695), in the log of the resource, and in the
[answer of the command `get-azure-resource`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L2641).

**What a user sees.** No link on the row. The log and the answer of the command still have the address. It leads to the real portal, to a subscription that does not exist.

**What we do.** [`AzurePortalLinks`](../src/Aspire.Hosting.LocalStack.Azure/Bridge/AzurePortalLinks.cs) takes the link off the row each time Aspire adds it. Aspire has no public way to change
a line in a log, and we would have to copy its command to change the answer.

**When it can go.** [microsoft/aspire#23584](https://github.com/microsoft/aspire/issues/23584) is closed with a release in which Aspire takes the address of the portal from a public setting, or leaves the links out when the deployment goes somewhere else. Use that, and delete `AzurePortalLinks` with
its test.

## Live: stopping the AppHost does not cancel Aspire's in-flight Azure deployment

**What is broken.** Aspire 17.0.0 sends a cancel request for a deployment only when [the token of the caller](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L1570-L1596) is canceled. Stopping the AppHost
[does not cancel it](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/AzureProvisioningController.cs#L1515-L1535).

**What a user sees.** The AppHost stops at once and publishes no outputs, and the deployment goes on in the emulator. In a test, the polling goes on until the deployment or the test process ends.

**What we do.** Nothing; the owner accepted this on 2026-12-20. The next run deploys again anyway.

**When it can go.** Stop an AppHost during a deployment and look at the requests to the emulator. When a cancel request arrives and the polling ends, add this as a test and delete the entry.

## Live: an AppHost start can freeze a GitHub Windows runner

**What is broken.** When no container runtime is named, Aspire's DCP looks for one, and on GitHub's `windows-2025` image this starts a WSL virtual machine. Starting WSL can freeze that image
([actions/runner-images#14938](https://github.com/actions/runner-images/issues/14938)). Aspire's own CI [names Docker](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/.github/workflows/run-tests.yml#L153-L160) for this reason.

**What a user sees.** Nothing. It concerns our CI: a Windows runner "lost communication" after 47 minutes or more, without a log. We lost eight between 20 and 22 December 2026.

**What we do.** The [setup action](../.github/actions/setup-build/action.yml) sets `ASPIRE_CONTAINER_RUNTIME=docker` on Windows. In 12 runs with it, no virtual machine started and no runner froze; without it, 2 of 8 froze. That is a good
sign and no proof. **If a Windows runner is lost again, the explanation is wrong or not complete.** Do not only repeat the job.

**When it can go.** The issue is fixed in the image that we use, and 20 runners in a row finish the unit tests three times without the setting.

## Live: two AppHosts cannot create the same generated file at once

**What is broken.** `IAspireStore.GetFileNameWithContent` of Aspire 17.0.0 [looks whether the file exists and then copies it](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ApplicationModel/AspireStore.cs#L66-L69),
without a lock. When two processes do that for the same file at the same moment, one of them gets an `IOException` on Linux. On Windows the call returns a file that the other process still
writes, and reading it fails. It is [reported](https://github.com/microsoft/aspire/issues/23528).

**What a user sees.** Without our part, a program does not start, because its AWS files are "being used by another process". It needs one AppHost that starts twice at the same moment on a clean
checkout, as the tests of two target frameworks do.

**What we do.** `EmulatorAwsFiles` lets the processes take turns, with a named mutex for each store folder.

**When it can go.** Take the mutex out of `EmulatorAwsFiles.Create` and run `Two_AppHosts_Can_Start_At_The_Same_Moment` five times on Linux and on Windows. When it passes every time, the
store has a lock of its own.

## Live: a program cannot start without one variable of the AppHost

**What is broken.** A program that the AppHost starts inherits its whole environment. Aspire 17.0.0 can give a variable another value, or [inherit nothing at all](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/Dcp/Model/Executable.cs#L127-L139),
but it cannot take one variable away. An empty value is not the same for everybody: boto3 1.45.7 and the JavaScript SDK 3.1197.0 take an empty `AWS_BEARER_TOKEN_BEDROCK` for a token.

**What a user sees.** With this token in the shell, a boto3 or JavaScript program that calls Bedrock on the emulator [stops with an error](CONFIGURATION.md#an-aws-identity-in-your-shell). boto3 stops with the real token too, because the address of the emulator is HTTP.

**What we do.** `AwsProfileEnvironment` writes the empty value only when the AppHost has the variable, so that the real token never leaves the machine and nobody else is affected.

**When it can go.** Aspire can start a program without a variable that the AppHost has. Look for that in `Dcp/Model/Executable.cs`, and use it in `AwsProfileEnvironment` in place of the empty value.

## Live: Aspire.Hosting depends on a vulnerable YamlDotNet

**What is broken.** Aspire.Hosting 17.0.0 to 17.0.2 depends on YamlDotNet 18.1.0. A small crafted YAML document can crash it ([GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)).

**What a user sees.** NuGet can warn about it in their AppHost. They can reference 18.1.2 themselves.

**What we do.** `Directory.Build.props` raises it to 18.1.2 for our own builds only. The published packages do not carry this.

**When it can go.** Remove the pin and restore. When NuGet reports nothing, Aspire brings 18.1.2 or later.

## Live: aspire add does not find our packages

**What is broken.** The Aspire command line knows only packages whose names start with `Aspire.Hosting.` or `CommunityToolkit.Aspire.Hosting.`
([the filter](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Cli/NuGet/NuGetPackageCache.cs#L62-L80)). Ours start with `LocalStack.`. Others have
[asked for it](https://github.com/microsoft/aspire/issues/16878), and a [pull request](https://github.com/microsoft/aspire/pull/16882) is open. It would find a package with the tags
`aspire` and `hosting` that depends on `Aspire.Hosting`. Our packages have both.

**What a user sees.** `aspire add LocalStack.Aspire.Hosting` says that no exact match was found, also for a published version.

**What we do.** The [README](../README.md#installation) and the [guide](CONFIGURATION.md#apphosts-in-typescript-and-go) show the ways that work: `dotnet add package`, or one line in `aspire.config.json`.

**When it can go.** With a new Aspire command line, run `aspire add LocalStack.Aspire.Hosting` in an empty TypeScript AppHost. When it adds the package, change both pages and delete this entry.

## Live: Floci advertises one base URL

**What is broken.** Floci 2.5.0 and 2.7.0 build every URL that they return from one setting, `FLOCI_BASE_URL`. LocalStack can build it from the request.

**What a user sees.** A container that follows a returned `QueueUrl` [cannot reach Floci](CONFIGURATION.md#advertised-addresses). The AWS SDK for .NET and `boto3` send to the configured address instead and work. The SQS client of the JavaScript SDK
[follows the `QueueUrl`](CONFIGURATION.md#advertised-addresses), unless its address is set in code.

**What we do.** The package sets the address on the machine. [`FlociEndpointContractTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociEndpointContractTests.cs) (i) holds both sides.

**When it can go.** A Floci version can build the address from the request, for a program on the machine and for a container. Use that in `AddFlociForAws`, and change what the test expects for the container.

## Live: LocalStack does not return S3 object bytes after a graceful container replacement

**What is broken.** With `PERSISTENCE=1` and a volume at `/var/lib/localstack`, LocalStack loses the content of S3 files when the container is replaced. We measured it on `localstack/localstack:2026.11.1` and `localstack/localstack-pro:2026.11.1`, and again with the default settings on `localstack/localstack:2026.12.2`. The
container had ended cleanly, and its log said that it saved and loaded.

**What a user sees.** A download answers with status 200 and the right size, and the content ends early. The [guide](CONFIGURATION.md#the-container-is-replaced) warns about it.

**What we do.** The package has no `WithDataVolume` for LocalStack. Floci has one, with a test.

**When it can go.** On a new licensed image, write a file with `PERSISTENCE=1` and a volume, let Aspire replace the container, and read the file. So far the default settings failed, and so did saving with
`ON_REQUEST` and `ON_SHUTDOWN`, with each of the [ways to load](https://docs.localstack.cloud/aws/developer-tools/snapshots/persistence/). When one of them returns the whole file, add `WithDataVolume` with it and a test like `Data_Volume_Survives_Container_Replacement`.
