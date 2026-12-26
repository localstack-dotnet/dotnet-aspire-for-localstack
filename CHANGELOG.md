# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- `LocalStack.Aspire.Hosting.Azure` (preview) adds `AddFlociForAzure` and `AddLocalStackForAzure` with model classification, composition guards, caller isolation, and stock Aspire 17.0 Azure provisioner reuse against local HTTPS ARM (`ArmTargetGuard`, in-memory `LocalDeploymentState`, synthetic ARM/Graph JWT credential, `AzureBicepCompilerPreflight` preferring standalone `bicep` without silent installation, validated host/container ARM output translation via `AzureEndpointTranslator` and `LocalArmDelegatingHandler`, sanitized rejection shutdown via `AzureProvisioningObserver`, and automatic adopted Storage child health check isolation). See [Azure Emulators (Preview)](docs/CONFIGURATION.md#azure-emulators-preview).
- `LocalStackResource.IsEnabled` reports whether the emulator was added to the model. `WithReference(awsConfig)` on the LocalStack builder supplies a fallback region.
- `AddFlociForAws` declares a Floci AWS emulator (`FlociAwsResource`, `FlociAwsHostingOptions`, `FlociAwsHostingOptionsExtensions`) behind the same AWS bridge as `AddLocalStack`, configured under `Aspire:Hosting:Floci:Aws`. It is enabled by default, returns a non-null builder with `IsEnabled` when disabled, reads no activation token, and shares the composition guard (including rejecting two enabled AWS backends or the CommunityToolkit Floci AWS resource). It pins `docker.io/floci/floci:2.5.0`, waits for `/_floci/init` `completed.ready == true` (with no failed hooks), binds `FLOCI_BASE_URL` to the allocated host view, and provides `WithDockerSocket()`, `WithLogLevel(LogLevel)` (`QUARKUS_LOG_LEVEL`), `WithDataVolume(string? name = null)` (`/app/data` with `FLOCI_STORAGE_MODE=persistent`), and `WithEagerServices(params AwsEmulatorService[])` (checking mapped external keys in `/_floci/health` without writing service switches). LocalStack's missing-activation and toolkit-conflict messages now name `AddFlociForAws`. See the [Floci backend section](docs/CONFIGURATION.md#floci-backend).
- Generated `AwsEmulatorService` enum (189 identities with explicit ordinals) and per-backend service maps from the pinned AWS Service Ledger (`v1.1.0`), verified offline via `check-catalog` and updated via `update-catalog`.
- Configure the LocalStack resource builder with `WithAuthToken(secretParameter)`, `WithLegacyRuntime()`, `WithEagerServices(params AwsEmulatorService[])`, `WithDockerSocket()`, and `WithLogLevel(...)`. See the [configuration guide](docs/CONFIGURATION.md).
- TypeScript and Go AppHosts can declare Floci AWS and set its options, Docker socket, log level, data volume and typed eager services (`AwsEmulatorService[]` / `[]AwsEmulatorService`). Both AWS backends expose the standard `LogLevel` enum and `AwsEmulatorService` enum to polyglot AppHosts.
- TypeScript and Go AppHosts can [deploy a CloudFormation template](docs/CONFIGURATION.md#a-cloudformation-template-in-typescript-or-go) to the emulator or to AWS, set its parameters and give its outputs to an app.
- TypeScript and Go AppHosts can declare [both Azure emulators](docs/CONFIGURATION.md#apphosts-in-typescript-and-go), with the switch, the reference and the LocalStack token.
- Floci Azure serves Aspire's [developer certificate](docs/CONFIGURATION.md#certificates-on-floci-azure) when the machine trusts it, so .NET apps on Windows and macOS can use Floci without a container.
- A container gets [Floci's certificate](docs/CONFIGURATION.md#certificates-on-floci-azure) from Aspire, as a program does: through `SSL_CERT_DIR`. The package no longer sets `SSL_CERT_FILE`, so a value of your own stays.
- An unchanged app [signs in to LocalStack Azure](docs/CONFIGURATION.md#what-works-on-localstack-azure-today) and uses its Storage, on your machine and in a container. `WaitFor` on a Storage child works there too.
- Apps can use [Key Vault on LocalStack Azure and AI Search on Floci Azure](docs/CONFIGURATION.md#azure-emulators-preview). Before, the package refused every address other than one of Storage.
- A LocalStack license without the Azure emulator is [named as the reason](docs/CONFIGURATION.md#azure-emulators-preview) when a deployment stops.
- With an Azure emulator enabled, a program on your machine without a reference to an Azure resource [no longer uses your real Azure login](docs/CONFIGURATION.md#which-apps-get-settings). One setting on the program gives it back.
- Declaring an enabled emulator [auto-wires](docs/CONFIGURATION.md#what-auto-wiring-covers) every CloudFormation template, imported CloudFormation stack, CDK stack and Lambda event-source poller, in any declaration order. `WithReference(localStack)` on a workload adds the wait and the dashboard reference.
- [Connection styles](docs/CONFIGURATION.md#connection-styles): each auto-wired workload gets exactly one of `AwsConnectionStyle.LocalStackClient` (the default for .NET projects), `AwsSdk` (the default for every other workload: `AWS_ENDPOINT_URL`, credentials and `AWS_REGION`) or `Contained` (credentials and region, no endpoint). Select one per workload with `WithAwsConnectionStyle(...)`, or for every workload with `options.WithConnectionStyle(...)` or `Aspire:Hosting:LocalStack:ConnectionStyle`.
- The [identity sentinel](docs/CONFIGURATION.md#what-the-guarantee-covers) rejects AWS credential keys and `.aws` mounts on containers outside auto-wiring, and real AWS endpoint settings on workloads, while an emulator is enabled.
- The dashboard names each emulator, for example "LocalStack for AWS" or "Floci for Azure" in place of "Container". Its details show [the version, whether LocalStack is activated, the required services and the address for containers](docs/CONFIGURATION.md#in-the-dashboard).
- The dashboard shows [what is inside an AWS emulator](docs/CONFIGURATION.md#what-is-inside-the-emulator): a row for each AWS service that holds something, also when an app created it later. **List resources** gives the same list to the dashboard, the command line and AI agents. `ShowResources=false` turns the rows off.
- The dashboard shows [what is inside an Azure emulator](docs/CONFIGURATION.md#what-is-inside-the-azure-emulator): the containers, queues and tables of each storage account, also when an app created them, and every other Azure resource by name. **List resources** gives the same list.
- Commands [create a queue or a bucket, look at messages without taking them, send, upload and invoke](docs/CONFIGURATION.md#work-with-what-is-inside-the-emulator), in the dashboard, on the command line and for AI agents. A queue can be emptied in the dashboard, after a question. The Azure emulators have the same for [queues and blob containers](docs/CONFIGURATION.md#work-with-what-is-inside-the-azure-emulator).
- The [`sqs-to-blob` example](playground/sqs-to-blob/) runs an AWS and an Azure emulator in one AppHost. One app takes messages from SQS and writes them to Azure Blob.
- The [`functions` example](playground/azure/functions/) runs the URL shortener with QR codes on Azure Functions. It uses blobs, queues and tables on Floci.
- Outside `us-east-1`, the package [warns](docs/CONFIGURATION.md#lambda-event-sources-outside-us-east-1) when the installed Lambda test tool is too old for an SQS or DynamoDB Streams event source.

### Fixed

- An inherited `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true` no longer sends host workloads and event-source pollers to real AWS. The package writes `false` to every auto-wired workload that does not choose for itself. A workload on the `LocalStackClient` or `AwsSdk` style that sets `true` itself [fails to start](docs/CONFIGURATION.md#conflicting-settings-stop-the-workload). The .NET configuration form, `AWS__IgnoreConfiguredEndpointUrls`, follows the same rules.
- The AWS identity sentinel also rejects a literal `AWS__ServiceURL` that names a real AWS host. It wins over `AWS_ENDPOINT_URL` in clients that use `GetAWSOptions`.
- A CloudFormation or CDK stack added too late to be wired to the emulator now [stops AppHost startup](docs/CONFIGURATION.md#what-auto-wiring-covers) instead of being provisioned in the configured AWS account.
- Event-source pollers receive `AWS_REGION`, so an inherited region no longer decides where they sign.
- Event-source pollers no longer use the profile and region of the Lambda function's `WithReference(awsConfig)`. They signed emulator requests with the developer's credentials.
- Auto-wired containers lose every spelling of the AWS profile configuration keys, not only `AWS__Profile` and `AWS__AWSProfileName`. The identity sentinel also rejects the `:` spellings.
- The LocalStack.Client style removes an earlier `LocalStack__Session__AwsSessionToken` when the emulator has no session token, and reports an endpoint with an invalid international host name as a conflict.
- `AddLocalStackForAzure` advertises its host port, so the emulator accepts deployments on a dynamic port. Storage accounts also need the [Docker socket](docs/CONFIGURATION.md#what-works-on-localstack-azure-today).
- The Azure identity sentinel also checks `Uri` values, parameters, connection strings and expressions, and rejects `BrokerCredential`, `ManagedIdentityCredential` without a local endpoint, and connection strings with a public `EndpointSuffix`. See [what it can read](docs/CONFIGURATION.md#what-the-azure-identity-sentinel-can-read).
- With an Azure emulator enabled, an app no longer gets the real address of an Azure SQL server. A deployment that returns one [fails](docs/CONFIGURATION.md#deployments-run-on-your-machine), and an app that has one in its connection settings does not start.
- Floci Azure workloads that start together share one CA bundle write, and a restarted Floci gets a new bundle. Reprovisioning after the restart no longer fails with a TLS error.
- The [CDK asset upload redirect](docs/upstream-watch.md#live-cdk-asset-uploads-are-redirected-through-process-global-aws-sdk-hooks) preserves S3 and STS clients' explicit service URLs and the S3 client's addressing style.
- Workloads added after the AWS auto-wire sweep receive the same [connection settings](docs/CONFIGURATION.md#auto-wire-by-reach) as workloads declared earlier, before the identity sentinel inspects them.
- With an Azure emulator enabled, the dashboard [no longer links](docs/CONFIGURATION.md#what-is-inside-the-azure-emulator) your Azure resources to the real Azure portal.
- An AWS emulator becomes healthy also when the AppHost has read `PrimaryEndpoint.IsAllocated` before the start.
- With an AWS emulator enabled, the AppHost no longer [asks real AWS who you are](docs/upstream-watch.md#live-the-aws-hosting-integration-validates-a-visible-aws-profile-against-real-sts). `Aspire.Hosting.AWS` did this at the start when it found an AWS profile.
- A Go app on your machine can sign in to Floci Azure. It stopped at an empty `AZURE_CLIENT_ID` that the package had written.

### Changed

- The examples have a folder for each cloud: `playground/aws` with `lambda`, `provisioning` and `startup-init`, and `playground/azure` with `functions`. [`playground/README.md`](playground/README.md) lists them.
- The default current LocalStack image moves to `2026.12.2`, which serves AWS and Azure from one image. It needs about 4 seconds and 120 MiB more at the start than `2026.11.1`.
- The CDK bootstrap template is the one of `aws-cdk` 2.1152.0 (`BootstrapVersion` `34`). A persistent emulator gets it with the next start.
- AppHosts now require Aspire 17. The hosting package ships .NET 10 and .NET 11 assets, and the unit and integration suites run on both frameworks. Workloads can target their own frameworks. The 13.x integration no longer receives updates.
- `LocalStack.Aspire.Hosting` now requires `Aspire.Hosting.AWS` 17.0.0, the release that AWS built for Aspire 17. An AppHost that pins an older `Amazon.CDK.Lib` or older AWS SDK packages [has to raise them](docs/UPGRADING.md#raise-pinned-aws-packages). With `AddAWSCDKEnvironment`, `aspire deploy` now also deploys a project added with `AddDotnetProject` that has no `PublishAs...` call, so [guard a seeder](docs/CONFIGURATION.md#guarding-seeders-when-emulation-is-off-or-publishing) that must stay local.
- Repository builds use the .NET 11 SDK and C# 15. The packed-consumer compatibility check still uses the .NET 10 SDK and C# 12.
- `AddLocalStack` is [enabled by default](docs/UPGRADING.md#enabled-by-default) and returns a builder even when disabled. [Check `Resource.IsEnabled`](docs/UPGRADING.md#check-isenabled-instead-of-null) instead of checking for null.
- Two enabled LocalStack resources are rejected before startup. The same [composition guard](docs/CONFIGURATION.md#supported-combinations) rejects DynamoDB Local, and the CommunityToolkit Floci AWS emulator (`AddFlociAws`), alongside an enabled LocalStack resource, regardless of declaration order.
- AppHost CloudFormation and CDK provisioning uses a CloudFormation client whose service URL is the emulator's host endpoint, instead of LocalStack.Client's proxy mode. Aspire.Hosting.AWS deploys `CDKBootstrap` before any CDK stack, regardless of declaration order. It reuses a matching template digest on a persistent emulator, and a failed bootstrap stops dependent CDK stacks. See [CDK bootstrap behavior](docs/CONFIGURATION.md#cdk-bootstrap).
- Workload `LocalStack__*` settings are added during AppHost startup, instead of when the emulator's connection string became available. See [workload callback precedence](docs/CONFIGURATION.md#conflicting-settings-stop-the-workload).
- Every project and executable is [auto-wired by reach](docs/UPGRADING.md#every-host-process-is-auto-wired) without `WithReference(localStack)` and without a wait on the emulator. A container is auto-wired on a signal: an emulator, AWS resource or AWS SDK configuration reference, a style, or a Dockerfile build. The Lambda test tool and the API Gateway emulator get the emulator's credentials and region and no endpoint.
- Non-.NET workloads that reference the emulator now get the AWS SDK style instead of the `LocalStack__*` settings. See [workloads keep one style](docs/UPGRADING.md#non-net-workloads-get-the-aws-sdk-style).
- Plain AWS SDK code in a .NET project now reaches the emulator: the LocalStack.Client style also writes `AWS_ENDPOINT_URL` and `AWS_REGION`, with the same emulator and region as its `LocalStack__*` settings. See [the standard endpoint on .NET projects](docs/UPGRADING.md#net-projects-also-receive-the-standard-aws-endpoint).
- Auto-wired programs on your machine no longer see your AWS profiles: they get [two AWS files of the emulator](docs/CONFIGURATION.md#your-own-aws-profiles) in place of those in `~/.aws`. A program that names one of your profiles stops. Auto-wired workloads also get `AWS_REGION`, `AWS_DEFAULT_REGION`, `AWS__Region` and `AWS_EC2_METADATA_DISABLED=true`. See [profile keys are removed](docs/UPGRADING.md#profile-keys-are-removed-from-auto-wired-workloads).
- Credentials, endpoints or a LocalStack.Client proxy setting that conflict with a workload's style now fail that workload's start, naming the setting and never its value. On `AwsSdk`, a [custom global `AWS_ENDPOINT_URL`](docs/UPGRADING.md#keep-a-custom-global-aws-endpoint) requires `Contained` unless it matches the emulator. See [conflicting settings](docs/UPGRADING.md#conflicting-settings-now-fail-the-workload).
- Auto-wired host processes without a session token receive an empty `AWS_SESSION_TOKEN`, so they do not pair an inherited token with the emulator's keys.
- An explicit LocalStack region now wins over `WithReference(awsConfig)`. See [region precedence](docs/UPGRADING.md#region-precedence).
- The AWS session token is optional. With no token, AppHost AWS SDK clients use basic credentials, event-source pollers receive an empty `AWS_SESSION_TOKEN`, and the omitted Client setting lets LocalStack.Client apply its default. See [session token migration](docs/UPGRADING.md#session-token-is-optional).
- `WithAuthToken` and AppHost configuration now take precedence over a raw `LOCALSTACK_AUTH_TOKEN` set during model construction or `BeforeStart`. Replacing the raw binding logs one warning per resource start, without the value. See [activation token precedence](docs/UPGRADING.md#activation-token-precedence).
- Persistent lifetime no longer defaults to host port `4566` when no port is specified. Aspire can persist and reuse its dynamically assigned host port. See [port migration](docs/UPGRADING.md#configure-the-container-on-the-resource-builder).
- The package no longer sets `LOCALSTACK_HOST` to the host's mapped address. SQS queue URLs follow the caller through `SQS_ENDPOINT_STRATEGY=dynamic`, and LocalStack keeps its own container view for other advertised URLs. See [advertised addresses](docs/UPGRADING.md#advertised-addresses).

### Removed

- The `AddLocalStack` overloads, including the Client-shaped overload, are replaced by [one entry](docs/UPGRADING.md#one-addlocalstack-entry). Configure container behavior on the returned builder.
- The legacy AppHost `LocalStack:*` section and its `UseSsl` and `UseLegacyPorts` flags are no longer read. See [configuration migration](docs/UPGRADING.md#move-to-the-canonical-apphost-section).
- `LocalStackContainerOptions` and its extensions (including `WithLegacy` and literal `WithAuthToken`) are removed. Use [native Aspire container configuration and the LocalStack builder methods](docs/UPGRADING.md#configure-the-container-on-the-resource-builder). `WithEagerServices` takes the generated [`AwsEmulatorService`](docs/UPGRADING.md#migrate-eager-services-to-awsemulatorservice) enum instead of the Client's `AwsService` enum or the provisional `LocalStackServices` string catalog (which is removed).
- `LocalStackLogLevel` and `WithLogLevel(LocalStackLogLevel)` are removed. Rebuild existing AppHosts with [the `LogLevel` overload and native settings](docs/UPGRADING.md#migrate-localstack-log-levels).
- **Client-shaped hosting APIs.** Migrate these entries to the package-owned configuration and resource model:
  - `AddLocalStackOptions()`: configure `Aspire:Hosting:LocalStack` and call `AddLocalStack`.
  - `ILocalStackResource.Options` and `LocalStackResource.Options`: retain the configuration in the AppHost rather than reading Client options back from the resource.
  - `LocalStackResource(string, ILocalStackOptions)`: create the resource through `AddLocalStack`.
  - `LocalStackConfigurationExtensions.WithUseLocalStack`: use `LocalStackHostingOptions.WithEnabled`.
  - `LocalStackConfigurationExtensions.WithRegion`: use `LocalStackHostingOptions.WithRegion`.
  - `LocalStackConfigurationExtensions.WithSessionOptions`: use `WithRegion` and `WithCredentials` on `LocalStackHostingOptions`.
  - `LocalStackConfigurationExtensions.WithConfigOptions`, `WithEdgePort`, `WithLocalStackHost`, and `WithUseSsl`: endpoints are discovered through Aspire. Use `WithEndpoint` to set a fixed host port when needed.

  Recompile and migrate callers of removed methods, constructors, or property getters; already-compiled callers cannot bind to them. The 13.x line is unsupported.
- `UseLocalStack` is removed: an enabled emulator [auto-wires its AWS resources](docs/UPGRADING.md#declaring-the-emulator-auto-wires-aws-resources).
- `ILocalStackResource` is removed. Use [`IResourceBuilder<LocalStackResource>`](docs/UPGRADING.md#use-iresourcebuilderlocalstackresource).
- [#12](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/12): The emulator no longer implements `IResourceWithConnectionString`, and referencing workloads no longer receive `ConnectionStrings__<emulator>`. See [the emulator has no connection string](docs/UPGRADING.md#the-emulator-has-no-connection-string).
- `WithReference(localStack)` on CloudFormation and CDK resources and `AddAWSCDKBootstrapCloudFormationTemplateForLocalStack` are removed. See [CloudFormation and CDK resources](docs/UPGRADING.md#cloudformation-and-cdk-resources-no-longer-reference-the-emulator).
- The package no longer depends on `LocalStack.Client`. [Reference it yourself](docs/UPGRADING.md#reference-localstackclient-yourself) where you use its types.
- The read-only endpoint-conflict warning is removed; the conflicts it reported now fail the workload's start.
- The package no longer writes `LocalStack__Config__UseLegacyPorts`. LocalStack.Client applies its own default, and `LocalStack__Config__EdgePort` carries the allocated port.

### Fixed

- Activation follows the image selected by a later `BeforeStart` handler, including on explicit-start resources.
- [#24](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/24): SQS `QueueUrl` follows the requesting workload's address instead of a single shared host address.
- [#34](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/34): Resource-specific health checks share one named HTTP client registration per AppHost.
- [#35](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/35): The package sets `DOCKER_HOST` only when mounting the Docker socket with `WithDockerSocket()`.
- CloudFormation resources provisioned in the emulator no longer show a dashboard link to the real AWS CloudFormation console.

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
