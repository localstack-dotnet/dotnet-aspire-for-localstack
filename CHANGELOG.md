# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

17.0 changes the API. The [upgrade guide](docs/UPGRADING.md) has every step from 13.6.0 with an example.

### Added

- **Floci for AWS.** `AddFlociForAws` runs [Floci](docs/CONFIGURATION.md#floci-backend) in place of LocalStack, without a token. The rest of the AppHost stays the same. The URLs that Floci returns [work on your machine only](docs/CONFIGURATION.md#advertised-addresses).
- **A package for Azure (preview).** `LocalStack.Aspire.Hosting.Azure` has `AddFlociForAzure` and `AddLocalStackForAzure`. They run [Aspire's own Azure resources](docs/CONFIGURATION-AZURE.md) on an emulator, without an
  Azure account or login. Storage works on both, Key Vault on LocalStack, and AI Search on Floci. A health check that could sign in to real Azure [stops the AppHost](docs/CONFIGURATION-AZURE.md#deployments-run-on-your-machine). What Aspire runs on the machine itself, such as Foundry Local, is left alone.
- **Automatic wiring.** An enabled emulator serves [every CloudFormation template, imported stack, CDK stack, Lambda event source and app](docs/CONFIGURATION.md#what-auto-wiring-covers), in any order of declaration.
- **Connection styles.** `WithAwsConnectionStyle` and `WithConnectionStyle` choose [which settings an app gets](docs/CONFIGURATION.md#connection-styles): those of LocalStack.Client, those of the AWS SDK, or no address at all.
- **A check for real AWS.** While an emulator is on, a workload with [settings that lead to real AWS](docs/CONFIGURATION.md#what-the-guarantee-covers) does not start, and the message names the setting. A container that
  does not use the emulator is also stopped for AWS keys, a profile or an AWS file. One with a store of its own [keeps its file](docs/CONFIGURATION.md#what-the-guarantee-covers) with `AwsConnectionStyle.Contained`.
- **The dashboard shows what is inside the emulator:** a row for each [AWS service](docs/CONFIGURATION.md#what-is-inside-the-emulator) that holds something, and the [containers, queues and tables](docs/CONFIGURATION-AZURE.md#what-is-inside-the-azure-emulator) of
  Azure Storage, also when an app created them. The row of the emulator shows [its version, activation and address](docs/CONFIGURATION.md#in-the-dashboard).
- **Commands** list resources, create a queue or a bucket, look at messages without taking them, send, upload and invoke. They work [in the dashboard, on the command line and for AI agents](docs/CONFIGURATION.md#work-with-what-is-inside-the-emulator). Only the
  dashboard can empty a queue.
- **AppHosts in TypeScript and Go** can declare [all four emulators](docs/CONFIGURATION.md#apphosts-in-typescript-and-go) and [deploy a CloudFormation template or the output of the CDK](docs/CONFIGURATION.md#a-cloudformation-template-in-typescript-or-go).
- **The files of a CDK stack,** such as the code of a Lambda function, [are uploaded to the emulator](docs/CONFIGURATION.md#files-of-a-cdk-stack).
- **Methods on the builder** that `AddLocalStack` returns: `WithReference(awsConfig)`, `WithAuthToken(secretParameter)`, `WithLegacyRuntime()`, `WithEagerServices(...)`, `WithDockerSocket()` and `WithLogLevel(...)`. `Resource.IsEnabled` says whether the emulator is on.
- **`AwsEmulatorService`** is the typed list of services for [`WithEagerServices`](docs/CONFIGURATION.md#service-loading-strategy).
- Outside `us-east-1`, the package [warns](docs/CONFIGURATION.md#lambda-event-sources-outside-us-east-1) when the installed Lambda test tool is too old for an event source.
- Two examples: [the URL shortener on Azure Functions](playground/azure/functions/), and [an app that takes messages from SQS and writes them to Azure Blob](playground/sqs-to-blob/).

### Changed

- **AppHosts need Aspire 17 and .NET 10 or .NET 11,** and `Aspire.Hosting.AWS` 17.0.0. An AppHost that pins older AWS packages [has to raise them](docs/UPGRADING.md#raise-pinned-aws-packages). Your apps can target any framework. The 13.x versions get no updates any more.
- With `AddAWSCDKEnvironment`, `Aspire.Hosting.AWS` 17 also deploys a project from `AddDotnetProject` that has no `PublishAs...` call. [Guard a seeder](docs/CONFIGURATION.md#guarding-seeders-when-emulation-is-off-or-publishing) that must stay on your machine.
- **`AddLocalStack` is [on by default](docs/UPGRADING.md#enabled-by-default)** and always returns a builder. [Check `Resource.IsEnabled`](docs/UPGRADING.md#check-isenabled-instead-of-null) instead of null.
- **Every project and program [is wired](docs/UPGRADING.md#every-host-process-is-auto-wired),** also without `WithReference(localStack)`. A container needs a sign that it uses AWS.
- **A program on your machine no longer sees your AWS profiles.** It gets [two files of the emulator](docs/CONFIGURATION.md#your-own-aws-profiles) in place of those in `~/.aws`, and [profile settings are removed](docs/UPGRADING.md#profile-keys-are-removed-from-auto-wired-workloads).
- **Settings that contradict the emulator [stop the workload](docs/UPGRADING.md#conflicting-settings-now-fail-the-workload).** In 13.6.0 there was at most a warning. The same holds for a [custom `AWS_ENDPOINT_URL`](docs/UPGRADING.md#keep-a-custom-global-aws-endpoint).
- Plain AWS SDK code in a .NET project [reaches the emulator](docs/UPGRADING.md#net-projects-also-receive-the-standard-aws-endpoint). Apps in other languages get [the AWS SDK settings](docs/UPGRADING.md#non-net-workloads-get-the-aws-sdk-style) instead of the `LocalStack__*` ones.
- The package adds its settings [during the start of the AppHost](docs/UPGRADING.md#workload-settings-are-written-at-startup).
- [Two enabled AWS emulators](docs/CONFIGURATION.md#supported-combinations) in one AppHost are refused, also the Floci of the Community Toolkit. DynamoDB Local beside an emulator is refused in any order.
- An explicit region [wins over `WithReference(awsConfig)`](docs/UPGRADING.md#region-precedence).
- The AWS session token [is optional](docs/UPGRADING.md#session-token-is-optional).
- The activation token from `WithAuthToken` or the configuration [wins over `WithEnvironment`](docs/UPGRADING.md#activation-token-precedence).
- The CDK bootstrap is deployed before every CDK stack, in any order of declaration, and a failed one [stops the stacks that need it](docs/CONFIGURATION.md#cdk-bootstrap). The template is the one of `aws-cdk` 2.1152.0 (version `34`).
- A persistent container [no longer takes host port `4566`](docs/UPGRADING.md#configure-the-container-on-the-resource-builder) by itself. Aspire [keeps the port that it chose](docs/CONFIGURATION.md#port-configuration), unless its random ports are on or it cannot save the port.
- The LocalStack image is `2026.12.2`. It needs about 4 seconds and 120 MiB more at the start than `2026.11.1`.
- The examples have a folder for each cloud, [`playground/aws` and `playground/azure`](playground/README.md).

### Removed

- The old `AddLocalStack` overloads. There is [one entry](docs/UPGRADING.md#one-addlocalstack-entry).
- `UseLocalStack`. [Declaring the emulator](docs/UPGRADING.md#declaring-the-emulator-auto-wires-aws-resources) is enough.
- `WithReference(localStack)` on CloudFormation and CDK resources, and `AddAWSCDKBootstrapCloudFormationTemplateForLocalStack`. [Delete the calls](docs/UPGRADING.md#cloudformation-and-cdk-resources-no-longer-reference-the-emulator).
- `LocalStackContainerOptions` with its extensions. Use [the methods of the builder](docs/UPGRADING.md#configure-the-container-on-the-resource-builder).
- `LocalStackLogLevel`. Use [`LogLevel`](docs/UPGRADING.md#migrate-localstack-log-levels).
- `ILocalStackResource`. Use [`IResourceBuilder<LocalStackResource>`](docs/UPGRADING.md#use-iresourcebuilderlocalstackresource).
- The AppHost section `LocalStack:*`. The package reads [`Aspire:Hosting:LocalStack`](docs/UPGRADING.md#move-to-the-canonical-apphost-section).
- The connection string of the emulator, `ConnectionStrings__<emulator>` ([#12](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/12)). [Read its endpoint](docs/UPGRADING.md#the-emulator-has-no-connection-string).
- The dependency on `LocalStack.Client`. [Add it yourself](docs/UPGRADING.md#reference-localstackclient-yourself) where you use its types.
- Everything that took or returned the options of LocalStack.Client:

  | Removed | Use |
  | --- | --- |
  | `AddLocalStackOptions()` | `Aspire:Hosting:LocalStack` and `AddLocalStack` |
  | `ILocalStackResource.Options`, `LocalStackResource.Options` | The configuration of your AppHost |
  | `LocalStackResource(string, ILocalStackOptions)` | `AddLocalStack` |
  | `WithUseLocalStack` | `LocalStackHostingOptions.WithEnabled` |
  | `WithRegion` and `WithSessionOptions` of `LocalStackConfigurationExtensions` | `WithRegion` and `WithCredentials` of `LocalStackHostingOptions` |
  | `WithConfigOptions`, `WithEdgePort`, `WithLocalStackHost`, `WithUseSsl` | Nothing. For a fixed host port, `WithEndpoint` |

- The setting `LocalStack__Config__UseLegacyPorts` in your apps. LocalStack.Client uses its own default.

### Fixed

- **Requests that could reach real AWS while the emulator is on:**
  - The AppHost no longer [asks real AWS who you are](docs/CONFIGURATION.md#your-own-aws-profiles) at the start. `Aspire.Hosting.AWS` did that when it found a profile.
  - `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true` in your shell no longer [sends programs to real AWS](docs/CONFIGURATION.md#what-each-style-writes).
  - [Variables in your shell that bring a real identity](docs/CONFIGURATION.md#an-aws-identity-in-your-shell) beside our keys reach no program. A Bedrock token, `AWS_BEARER_TOKEN_BEDROCK`, concerns every AWS SDK, which prefers it in its default order. A web identity,
    `AWS_WEB_IDENTITY_TOKEN_FILE`, concerns build agents and development containers in EKS, with programs that use version 3 of the AWS SDK for .NET. The old session token, `AWS_SECURITY_TOKEN`, concerns boto3, which sends it with every request that is signed with keys.
  - A CloudFormation or CDK stack that is added too late stops the AppHost instead of being deployed to your AWS account. [One case](docs/CONFIGURATION.md#what-auto-wiring-covers) is not caught.
  - Lambda event sources no longer use the profile and region of the function's `WithReference(awsConfig)`, or a region from your shell.
- A Python program no longer stops on the emulator when your own AWS session is over. boto3 took [`AWS_CREDENTIAL_EXPIRATION`](docs/CONFIGURATION.md#an-aws-identity-in-your-shell) from your shell for the end of our keys.
- [#24](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/24): The `QueueUrl` that LocalStack returns [works for the caller](docs/CONFIGURATION.md#advertised-addresses), on your machine and in a container.
- [#34](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/34): The health checks of an AppHost share one HTTP client.
- [#35](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/35): The package sets `DOCKER_HOST` only together with `WithDockerSocket()`.
- The dashboard no longer links a local stack to the console of real AWS.
- On nuget.org, the links in the README of the package lead somewhere. They name the files at the commit that the package was built from.
- Both packages carry `THIRD-PARTY-NOTICES.md`, with the notices for the CDK bootstrap template and for a method of Aspire.
- S3 and STS clients of the AppHost keep an address of their own while the package redirects the uploads of a CDK stack.
- The emulator becomes healthy also when the AppHost has read `PrimaryEndpoint.IsAllocated` before the start.

## [13.6.0] - 2026-11-15

### Added

- **Explicit runtime and activation options.** `WithLegacy(bool enabled = true)` selects the qualified token-free compatibility preset; current runtime activation accepts an explicit scalar or a caller-owned secret parameter through `WithAuthToken`. The package selects the input from the fluent call, exact extra-env key, then host configuration. Explicit blanks suppress fallback. A later raw `WithEnvironment` binding can still override the selected token, even with a blank. The activation guard does not resolve deferred values during dependency discovery.
- **Shared runtime acceptance infrastructure.** The same declared scenarios run against the current and the legacy image, one test process per profile.
  - Each run's record (`schema_version` 2) binds the TRX and every image receipt to its `execution_id` by SHA-256. `validate-runtime` rejects stale, dirty, incomplete or mismatched evidence.
  - Reports are masked and checked for the activation token before publication, and the check fails closed.
  - Each profile's test step has a 30-minute limit; a step that hangs, for example on a native prompt nobody can answer, is stopped and fails instead of blocking the run.
  - The pair runs natively on Linux, Windows and macOS. On macOS the runner keeps the test platform's pipe paths within the 103-byte Unix socket limit, and the integration tests opt out of Aspire's developer certificate, so a run needs no desktop session or keychain prompt.
  - PR checks are secret-free. The authenticated pair runs in the `localstack-current` GitHub environment. Every publication path, CI deployment and the manual workflow alike, requires the passing pair and a packed-consumer `verify-consumer` pass for the same SHA.
- **Package-owned AppHost configuration.** `LocalStackHostingOptions` (`Enabled`, `Region`, `AccessKeyId`, `SecretAccessKey`, `SessionToken`) now owns host-level LocalStack settings, with `WithEnabled(...)`, `WithRegion(...)`, and `WithCredentials(...)` fluent extensions in the `Aspire.Hosting` namespace — configuring an AppHost no longer requires LocalStack.Client types.
- **Canonical `Aspire:Hosting:LocalStack` configuration section.** Host settings bind from `Aspire:Hosting:LocalStack` (`Aspire__Hosting__LocalStack__*` as environment variables). The legacy `LocalStack:*` section remains honored at lower precedence; resolution runs defaults → legacy `LocalStack:*` → canonical `Aspire:Hosting:LocalStack:*` → the `configureOptions` callback → `IAWSSDKConfig.Region`.
- **New `AddLocalStack` overloads.** `AddLocalStack()`, `AddLocalStack(name)`, `AddLocalStack(name, awsConfig, configureContainer)`, and `AddLocalStack(name, awsConfig, configureOptions, configureContainer)` replace the previous all-optional signature. `Enabled` defaults to `false`, so each overload still returns `null` — and starts no container — until LocalStack is enabled through configuration or the `configureOptions` callback.
- **Fail-fast validation of enabled hosting options.** When LocalStack is enabled, a missing or whitespace `Region`, `AccessKeyId`, `SecretAccessKey`, or `SessionToken` throws a `DistributedApplicationException` that aggregates every invalid property name without echoing the supplied credential values. When LocalStack is disabled, validation is skipped entirely.
- **Endpoint-conflict warning.** `UseLocalStack` registers a best-effort, read-only resource warning when it observes LocalStack.Client proxy configuration and native `AWS_ENDPOINT_URL*` configuration on the same LocalStack-wired workload. It does not choose between the two configurations.

### Changed

- **Current runtime default.** The default moves from `4.12.0` to `2026.10.6`, requiring a LocalStack activation token and suitable entitlement. Use the explicit `4.14.0` legacy preset when appropriate; manual image components still win. Missing activation never causes a downgrade or real-AWS fallback. Legacy is tested compatibility, not an integration edition or a promise of future feature parity.
- **Internal hosting-state boundary.** Resolved configuration is frozen into an immutable internal snapshot, so LocalStack.Client models are translated only at the runtime seam instead of flowing through the hosting API. Workload `LocalStack__*` environment emission is unchanged.
- **Dependencies**: Updated `Aspire.Hosting` to `13.6.5` and `Aspire.Hosting.AWS` to `13.7.3`
  - **`LocalStack.Client` and `LocalStack.Client.Extensions` 3.0.0.**
    - The public surface is unchanged: upstream package validation runs against 2.0.0, and a 13.4.0-compiled caller still runs on the new graph.
    - On net8.0 and net9.0 the package resolves the client's `netstandard2.0` asset.
    - Consumers that pin `LocalStack.Client(.Extensions)` below 3.0.0, or `AWSSDK.Core` below 4.0.102.6, now get NU1605 on restore and must raise those pins.
    - On net10.0 the client's registry source generator flows to consuming projects. It adds about 12–20 ms per compilation (measured with `ReportAnalyzer`).
  - Aligned the AWSSDK and Amazon.Lambda families, OpenTelemetry, SkiaSharp 4.156.1, TUnit 1.85.0, NSubstitute, and the analyzer set to their latest stable versions. `Microsoft.Extensions.Http.Resilience` and `Microsoft.Extensions.ServiceDiscovery.Dns` stay on 10.11.0, the newest 10.x release: their 11.0.0 releases belong to the .NET 11 band, and Aspire 13.6.5 uses the 10.x line
  - Moved the `global.json` SDK pin to `10.0.404`
- **CDK bootstrap template**: Refreshed the embedded template to the one `aws-cdk` 2.1148.0 ships (`BootstrapVersion` `33`), which adds the `ApplyPermissionsBoundaryToAllRoles` parameter
- **Version renumbering.** This release is `13.6.0`, not the `13.4.1` the unreleased section previously carried. The package tracks Aspire's major.minor, and it now depends on Aspire 13.6.5. No `13.4.1` was ever published; the entry was renumbered in place.

### Deprecated

- **LocalStack.Client-shaped hosting API.** The 13.6.0 work deprecated `AddLocalStackOptions()`, `ILocalStackResource.Options`, the `LocalStackResource(string, ILocalStackOptions)` constructor, and the `ILocalStackOptions` helpers in `LocalStackConfigurationExtensions`; see the Unreleased removal and migration notes above.

### Fixed

- Bare explicit workload references receive all nine Client settings without requiring an unrelated CloudFormation template relationship; explicitly imported stacks receive the selected LocalStack CF client and retain read-only import semantics.
- Workload Host/Port values preserve Core consumer-network context; CF, health and CDK asset clients retain AppHost-side allocated URIs. Health check names are qualified per resource.
- Linux integration runners own per-run disk-backed Lambda wrapper storage and clean it after AppHost/child shutdown, on success and on test failure. A cancelled or interrupted run keeps its scratch folder for inspection. The upstream wrapper lifetime issue remains tracked in [Upstream Watch](docs/upstream-watch.md).
- **Aspire security advisories.** Aspire 13.6.5 fixes [GHSA-f7vh-h5g3-7jrh](https://github.com/advisories/GHSA-f7vh-h5g3-7jrh) (`Aspire.Hosting`, `Aspire.Hosting.AppHost`) and [GHSA-4g86-54fm-h9h8](https://github.com/advisories/GHSA-4g86-54fm-h9h8) (`Aspire.Dashboard.Sdk.*`), which affect every version below 13.6.5. This package now depends on `Aspire.Hosting` 13.6.5, so its consumers no longer resolve an affected `Aspire.Hosting`; an AppHost must also move its own `Aspire.AppHost.Sdk` and `Aspire.Hosting.AppHost` references to 13.6.5.
- **MessagePack security dependency.** Aspire.Hosting 13.6.5 depends on MessagePack `2.5.307`, which fixes [GHSA-qhrr-8q5h-9q3h](https://github.com/advisories/GHSA-qhrr-8q5h-9q3h), GHSA-fx6j-x9m5-vmrf and GHSA-7rj2-5w9w-r9jx. This package and its consumers no longer resolve a vulnerable version, and the package's own direct MessagePack floor is removed.
- A resource name longer than 40 characters whose 40th character is `-` no longer produces an invalid private activation-parameter name.

### Known Issues

- **Avoid combining Client proxy mode and native `AWS_ENDPOINT_URL*` settings.** These configure different routing layers. The pinned AppHost SDK graph contains the custom-endpoint signing correction; the Lambda Test Tool bundles its own older SDK and still requires `us-east-1` for its stream poller. The conflict warning stays read-only and does not select or rewrite a routing lane. See [Upstream Watch](docs/upstream-watch.md).
- **Intermittent current-runtime Lambda redirect timeout, cause unknown.** One October full run timed out on the analytics redirect request; isolated replays passed, and no cause has been established. Two clean-source current+legacy pairs passed on 2026-11-06: 30/30 on `2026.10.0`, then 32/32 on `2026.10.6` with `4.14.0`. That does not explain the earlier failure. It has not recurred in later local pairs or in the trusted pair on GitHub-hosted runners. The [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#ws5--test-integrity--shared-runtime-matrix-first) tracks the remaining acceptance work.
- **The conflict warning is best-effort.** When the package can observe coexistence of LocalStack.Client proxy configuration and native `AWS_ENDPOINT_URL*` variables on the same workload, it emits a read-only warning via the resource logger. The warning does not mutate environment values. It sees the `LocalStack__*` settings the package adds to a referenced workload, but not environment callbacks appended after the package adapts that workload.

## [13.4.0] - 2026-07-09

### Added

- **DynamoDB Streams Lambda event sources now work under LocalStack.** `WithDynamoDBStreamsEventSource(...)` helper resources are detected by `UseLocalStack()`, attached to the LocalStack container, and receive the AWS SDK endpoint/credential environment (`AWS_ENDPOINT_URL`, `AWS_ENDPOINT_URL_DYNAMODB`, `AWS_ENDPOINT_URL_DYNAMODB_STREAMS`, credentials, and region) — mirroring the existing SQS event-source support.
- **Lambda playground: DynamoDB Streams change-data-capture example.** URL creation returns immediately (`QrStatus: Pending`) while a DynamoDB Streams-driven Lambda generates the QR code asynchronously; a new `GET /{slug}/qr` route flips from `202` to a `302` PNG redirect when ready.
- **Lambda playground: control-room frontend application.** A new web frontend shows URL creation, QR readiness, redirect activity, and the DynamoDB Streams (CDC) path next to the SQS analytics path live.
- **Provisioning playground: command-center frontend application.** The CDK/SNS/SQS/DynamoDB sample now shows message publishing, pipeline activity, endpoint/configuration details, and DynamoDB table visibility in one live UI.

### Fixed

- **CDK stack provisioning now works under LocalStack.** With `Aspire.Hosting.AWS` 13.x, CDK file-asset upload runs before CloudFormation and builds its own STS/S3 clients — separate from the CloudFormation client this integration already routed. Those clients resolved real AWS credentials (for example an expired SSO profile) and broke provisioning with `SSO Token has expired and failed to refresh`. The uploader's STS and S3 clients are now routed to LocalStack via the AWS SDK's typed credential and runtime-pipeline hooks — scoped to the S3 and STS clients, with no process environment-variable mutation. ([#29](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/29))

### Changed

- **Dependencies**: Updated `Aspire.Hosting` to `13.4.6` and `Aspire.Hosting.AWS` to `13.3.1`
  - Aligned AWSSDK, TUnit, SkiaSharp, and related dependency updates
- **CDK Bootstrap Template**: Refreshed the embedded CDK bootstrap template to the current AWS CDK CLI bootstrap resources (`BootstrapVersion` `32`)

### Testing & Quality

- **Analyzer Configuration**: Modernized `.editorconfig` and analyzer configuration with stricter warnings-as-errors coverage across source, tests, and playground projects
- **Agent Guidance**: Added `AGENTS.md`, `CLAUDE.md`, and `docs/agents/` guidance so coding agents can navigate Aspire/AWS/LocalStack compatibility work with source-version checks and repository-specific guardrails

### Breaking Changes

- **DynamoDB Local Combination Rejected**: `UseLocalStack()` with enabled LocalStack rejects DynamoDB Local regardless of declaration order.
  - **Impact**:
    - The call throws immediately if DynamoDB Local is already declared; for a later declaration, the guard throws before startup.
    - Complementary compute emulators (Lambda, API Gateway, SQS/DynamoDB Streams pollers) remain supported
  - **Rationale**:
    - DynamoDB Local and LocalStack's DynamoDB are competing backends
    - Allowing both silently splits DynamoDB state across two stores, making event sources and service clients observe different data
  - **Migration Path**:
    - Model DynamoDB through CDK/CloudFormation so LocalStack serves it
    - Or drop `UseLocalStack()` to keep DynamoDB Local as the only DynamoDB backend

### Known Issues

- **DynamoDB Streams event sources require `us-east-1` for now.** The Lambda Test Tool's bundled AWS SDK for .NET signs requests for `us-east-1` whenever a custom endpoint is configured. LocalStack namespaces resources per signing region, so stream pollers only find tables in `us-east-1`; the Lambda playground pins that region. No change is required in this package once upstream ships a fix.

## [13.1.0] - 2025-12-18

### Added

- **Aspire 13.1 Support**: Full compatibility with .NET Aspire 13.1 and .NET 10.0
- **Health Check Improvements**: Added log suppression for `localstack_health_client` to reduce console noise during startup

### Changed

- **Dependencies**: Updated `Aspire.Hosting` to `13.1.0`
- **LocalStack Container**: Updated from `4.10.0` → `4.12.0`
- **Target Frameworks**: Added `net10.0` support
- **Testing Framework**: Migrated from xUnit v3 to TUnit v1.5.70
  - 453 tests migrated (432 unit tests, 21 integration tests)
  - All tests passing across net8.0, net9.0, and net10.0
  - Leverages Microsoft.Testing.Platform for improved performance
  - Source-generated test discovery for faster execution
  - Async-first assertion API throughout test suite

### Fixed

- **LocalStack Container Health Check**: Improved cancellation handling during application shutdown

## [9.5.3] - 2025-11-04

### Added

- **Custom Container Registry Support**: New properties on `LocalStackContainerOptions` for pulling images from private registries ([#16](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/16), [#17](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/17))
  - `ContainerRegistry` - Specify custom registry (e.g., `artifactory.company.com`, `mycompany.azurecr.io`)
  - `ContainerImage` - Custom image name (e.g., `docker-local/localstack/localstack`)
  - `ContainerImageTag` - Specific version tag (e.g., `4.10.0`)
  - All properties optional with backward-compatible defaults (`docker.io/localstack/localstack:4.10.0`)
  - Enables enterprise scenarios: Artifactory, Azure Container Registry, AWS ECR, GitHub Container Registry
  - Example: `container.ContainerRegistry = "artifactory.company.com";`
  - Closes [#16](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/16)

- **Static Port Mapping Option**: New `Port` property on `LocalStackContainerOptions` for explicit port control ([#13](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/13), [#15](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/15))
  - Fixes container recreation issue with `ContainerLifetime.Persistent`
  - Allows predictable endpoint URLs for debugging and external tool integration
  - Defaults to dynamic port for Session lifetime, static 4566 for Persistent lifetime
  - Example: `container.Port = 4566;`
  - Contributed by [@nazarii-piontko](https://github.com/nazarii-piontko) ([#15](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/15))
  - Closes [#13](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/13)

### Changed

- **LocalStack Container**: Updated from `4.9.2` → `4.10.0`
- **Aspire.Hosting.AWS**: Updated from `9.2.6` → `9.3.0`
- **SDK Centralization**: Aspire.AppHost.Sdk version now centralized in `Directory.Build.props` for easier maintenance
- **CI/CD**: Fork PR workflow improvements - test reporter now handles permission errors gracefully

### Documentation

- **Version Policy**: Added clear versioning alignment with Aspire (major.minor matching, independent patch releases)
- **Configuration Guide**: Extensive updates to `CONFIGURATION.md`
  - New "Port Configuration" section with default behavior explanations
  - New "Custom Container Registry" section with common scenarios and authentication guidance
  - Updated Container Lifetime section to reflect new defaults
  - Updated Configuration Patterns for development, CI/CD, debugging, and integration testing
- **README**: Updated with new container configuration options

### Breaking Changes

- **Default Container Lifetime Changed**: `ContainerLifetime.Session` is now the default (was `Persistent`)
  - **Impact**:
    - Containers are now cleaned up when the application stops (instead of persisting)
    - Dynamic port assignment by default (instead of static port 4566)
    - Better CI/CD experience out of the box with clean state and no port conflicts
  - **Rationale**:
    - Aligns with .NET Aspire's default convention (Session is Aspire's standard default)
    - LocalStack is a development/testing tool, not a stateful database - ephemeral behavior is more appropriate
    - Our documentation already recommended Session while defaulting to Persistent (confusing)
  - **Migration Path**:

    ```csharp
    // To restore previous Persistent behavior, explicitly set:
    builder.AddLocalStack(configureContainer: container =>
    {
        container.Lifetime = ContainerLifetime.Persistent;
    });
    ```

### Contributors

We'd like to thank the following contributors for their work and feedback on this release:

- [@nazarii-piontko](https://github.com/nazarii-piontko) - Static port mapping feature ([#15](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/15))
- [@Blind-Striker](https://github.com/Blind-Striker) - Custom registry implementation, lifetime alignment, documentation updates [#17](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/17)
- [@ArturasPCodes](https://github.com/ArturasPCodes) - Feature request for custom registry support ([#16](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/16))
- [@brendonparker](https://github.com/brendonparker) - Reported persistent container issue ([#13](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/13))
- [@slang25](https://github.com/slang25) - Technical insights and feedback on port mapping and container lifetime discussions ([#13](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/13), [#15](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/15))

### Dependencies

- Aspire.Hosting: 9.5.2
- Aspire.Hosting.AWS: 9.3.0
- LocalStack.Client: 2.0.0
- LocalStack Container: 4.10.0
- .NET 8.0 and .NET 9.0

---

## [9.5.2] - 2025-10-27

### Added

- **Eager Service Loading**: New `EagerLoadedServices` property on `LocalStackContainerOptions` for pre-starting specific AWS services
  - Disables lazy loading and pre-starts configured services for faster startup
  - Updated health check to wait for eagerly-loaded services to reach 'running' state
  - Example: `container.EagerLoadedServices = [AwsService.Sqs, AwsService.DynamoDB];`
  - Contributed by [@slang25](https://github.com/slang25) ([#7](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/7), [#8](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/8))

- **Docker Socket Access**: New `EnableDockerSocket` property on `LocalStackContainerOptions` for Lambda container support
  - Mounts `/var/run/docker.sock` to enable LocalStack Lambda container-based features
  - Security-first: opt-in with default `false` (principle of least privilege)
  - Example: `container.EnableDockerSocket = true;`
  - Closes [#11](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/11)

### Fixed

- **Lambda SQS Event Source Support**: Fixed "Invalid URL" error when Lambda functions use SQS Event Sources with LocalStack ([#6](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/6), [#9](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pull/9))
  - Root cause: AWS Lambda Tools process rejected LocalStack endpoints as invalid URLs
  - Solution: Auto-inject `AWS_ENDPOINT_URL` environment variable into SQS Event Source resources
  - Impact: Enables full LocalStack support for Lambda SQS Event Source triggers
  - Enhanced Lambda playground example with analytics event processing to validate the fix

### Changed

- **LocalStack Container**: Updated from `4.6.0` → `4.9.2`
- **Aspire.Hosting**: Updated to `9.5.2` (aligns with release version)
- **Aspire.Hosting.AWS**: Updated to `9.2.6` (latest stable AWS integration)
- **Aspire.Hosting.Testing**: Updated to `9.5.2`
- **Badge System**: Migrated from Gist-based storage to Badge Smith API for dynamic badge generation
- **Package Status**: Graduated from Release Candidate (RC) to stable release
- **All Dependencies**: Updated AWSSDK packages, analyzers, and third-party dependencies to latest stable versions

### Examples

- **Enhanced Lambda Playground**: Added comprehensive event-driven analytics example
  - New `AnalyzerFn` Lambda function for SQS event processing
  - Architecture: URL Shortener/Redirector → SQS Queue → Analyzer → DynamoDB (UrlAnalytics table)
  - Demonstrates: Event-driven serverless patterns, async processing, LocalStack SQS integration
  - Integration tests: `LocalStackLambdaFunctionalTests.cs`, `LocalStackLambdaResourceTests.cs`
  - Real-world use case: Analytics tracking with url_created and url_accessed events
  - See [Lambda Playground README](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/lambda) for details

### Contributors

We'd like to thank the following contributors for their work on this release:

- [@slang25](https://github.com/slang25) - Eager service loading feature
- [@Blind-Striker](https://github.com/Blind-Striker) - Bug fixes, playground enhancements, infrastructure updates

### Breaking Changes

- None

### Dependencies

- Aspire.Hosting: 9.5.2
- Aspire.Hosting.AWS: 9.2.6
- LocalStack.Client: 2.0.0
- .NET 8.0 and .NET 9.0

---

## [9.4.0-rc.1] - 2025-08-07

### Added

#### Core Features

- **Auto-configuration support**: Single `UseLocalStack()` call automatically detects and configures all AWS resources
- **Manual configuration**: Fine-grained control with explicit `WithReference()` calls for each resource
- **LocalStack container resource**: Configurable container with session/project lifetime options, debug levels, and logging
- **Automatic AWS fallback**: When LocalStack is disabled, applications automatically work with real AWS services
- **Environment variable transfer**: Automatic configuration of service projects via standard .NET configuration hierarchy

#### AWS Service Integration

- **CloudFormation template support**: Automatic LocalStack endpoint configuration for CloudFormation resources
- **CDK stack support**: Full integration with AWS CDK stacks including automatic bootstrap handling
- **AWS SDK client support**: Works with all AWS service clients through LocalStack.NET Client integration
- **Resource provisioning**: Both `AddAWSCloudFormationTemplate`, `AddAWSCDKStack`, and `AddAWSLambdaFunction` automatically configured.

### Documentation

- **Comprehensive README**: Production-ready documentation with host and client configuration examples
- **Complete playground examples**:
  - Provisioning examples (SNS, SQS, DynamoDB) with CloudFormation & CDK approaches
  - Serverless examples (Lambda, API Gateway) with hybrid emulator integration
- **Configuration guidance**: Clear separation of host vs client configuration with code examples
- **Contributing guidelines**: Detailed contribution process and development setup instructions

### Testing & Quality

- **Unit test suite**: Comprehensive test coverage for core functionality
- **Integration tests**: Real LocalStack container testing scenarios
- **CI/CD pipeline**: Automated testing, code analysis, and package publishing
- **Code quality**: Strict analyzer rules, security scanning, and automated formatting

### Platform Support

- **.NET 8 and .NET 9**: Full support for both current LTS and latest .NET versions
- **Cross-platform**: Works on Windows, Linux, and macOS
- **LocalStack.NET Client integration**: Leverages production-tested client library (2M+ downloads)

### Examples & Samples

- **Provisioning examples**: Real-time messaging application with auto-refreshing DynamoDB viewer
- **Lambda examples**: URL shortener service with QR code generation using hybrid emulators
- **Configuration approaches**: Both auto-configuration and manual configuration patterns demonstrated
- **AWS CLI integration**: Examples for testing and verification workflows

### Initial Release Notes

This is the first Release Candidate of LocalStack.Aspire.Hosting. The package provides a complete integration between .NET Aspire and LocalStack, enabling local development and testing of AWS applications.

**Feedback Welcome:**
This RC release is feature-complete and ready for production use. Community feedback is encouraged to help finalize the API surface before the release.

### Breaking Changes

- None (initial release)

### Dependencies

- Aspire.Hosting (9.4.x)
- Aspire.Hosting.AWS (9.2.x)
- LocalStack.Client (2.x)
- .NET 8.0 and .NET 9.0

---

[13.4.0]: https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/releases/tag/13.4.0
[13.1.0]: https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/releases/tag/13.1.0
[9.5.3]: https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/releases/tag/9.5.3
[9.5.2]: https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/releases/tag/9.5.2
[9.4.0-rc.1]: https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/releases/tag/9.4.0-rc.1
