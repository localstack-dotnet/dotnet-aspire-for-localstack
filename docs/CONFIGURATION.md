# LocalStack Configuration Guide

This guide covers LocalStack configuration for Aspire AppHosts. The 13.x hosting integration no longer receives updates. See the [upgrade guide](UPGRADING.md) to migrate an existing AppHost. Declaring an enabled emulator [auto-wires the AWS resources](#what-auto-wiring-covers) and every workload that could reach AWS, each with one [connection style](#connection-styles).

## Quick Reference

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `WithEagerServices` | `AwsEmulatorService[]` | None | Typed AWS services to pre-load on LocalStack or require enabled on Floci |
| `WithLifetime` | `ContainerLifetime` | `Session` | Container lifecycle behavior |
| `WithEndpoint("http", …)` | Endpoint options | See [port configuration](#port-configuration) | Host port mapping |
| `WithImage`, `WithImageRegistry`, `WithImageTag` | Image, registry, tag | Selected runtime preset | Override the selected image |
| `WithDockerSocket` | — | Not mounted | Mount Docker socket for Lambda support |
| `WithLogLevel` | `LogLevel` | `Error` | LocalStack [`LS_LOG` level](#log-level) |
| `WithEnvironment` | Name and value | No `DEBUG` setting | Set `DEBUG` or other container environment variables |
| `WithAwsConnectionStyle` (on a workload) | `AwsConnectionStyle` | By workload type | Select the workload's [connection style](#connection-styles) |

## Host Configuration

Host-level LocalStack settings control whether the LocalStack resource is created and how it authenticates. These use the canonical `Aspire:Hosting:LocalStack` configuration section.

`AddLocalStack` is **enabled by default** and always returns a builder. Set
`Aspire:Hosting:LocalStack:Enabled=false` or call `options.WithEnabled(false)` to turn
it off. The returned resource then has `IsEnabled == false` and is not added to
the model. No container or health check is registered, nothing is auto-wired, and
`WithReference(localStack)` does nothing.

### Canonical Configuration

```json
{
  "Aspire": {
    "Hosting": {
      "LocalStack": {
        "Enabled": true,
        "Region": "us-east-1",
        "AccessKeyId": "accessKey",
        "SecretAccessKey": "secretKey",
        "ConnectionStyle": "AwsSdk"
      }
    }
  }
}
```

Environment variable equivalents:

```text
Aspire__Hosting__LocalStack__Enabled=true
Aspire__Hosting__LocalStack__Region=us-east-1
Aspire__Hosting__LocalStack__AccessKeyId=accessKey
Aspire__Hosting__LocalStack__SecretAccessKey=secretKey
Aspire__Hosting__LocalStack__ConnectionStyle=AwsSdk
```

`ConnectionStyle` is optional. Leave it unset to [select the style by workload type](#selecting-a-style).

The legacy AppHost `LocalStack:*` section is ignored. Its presence produces one
AppHost warning before startup. It remains a separate, valid section for
workloads that configure LocalStack.Client themselves.

### C# Callback Configuration

Hosting options can also be set programmatically in the `AddLocalStack` callback:

```csharp
var localStack = builder.AddLocalStack(configure: options => options
        .WithRegion("eu-west-1")
        .WithCredentials("accessKey", "secretKey"))
    .WithReference(awsConfig);
```

The AppHost binds `Aspire:Hosting:LocalStack` first, then runs `configure`. If
`Region` is still unset, `WithReference(awsConfig)` supplies its region, or
LocalStack uses `us-east-1` when neither source supplies one. The reference
supplies only a region, not an AWS profile or credentials.

`SessionToken` is optional and separate from container activation. When omitted:

- AppHost AWS SDK clients use basic credentials with the configured access and secret keys.
- Event-source pollers and every auto-wired host process (project, executable, AWS local tool) receive an empty `AWS_SESSION_TOKEN`. A host process inherits the AppHost's environment; the empty value stops it from pairing an inherited session token with the emulator's keys. The AWS SDK treats an empty token as no token.
- Auto-wired containers, which inherit nothing, receive no `AWS_SESSION_TOKEN`.
- The package omits `LocalStack__Session__AwsSessionToken` from the Client settings so LocalStack.Client can apply its own default.

An explicit session token is used by the SDK clients and passed to the pollers and every auto-wired workload.

### Floci Backend

`AddFlociForAws` declares a Floci AWS emulator behind the same AWS bridge as
`AddLocalStack`. It is **enabled by default**, always returns a non-null
`IResourceBuilder<FlociAwsResource>`, and binds the `Aspire:Hosting:Floci:Aws`
configuration section before running the optional callback:

```csharp
var floci = builder.AddFlociForAws("floci", options => options
        .WithRegion("eu-west-1")
        .WithCredentials("accessKey", "secretKey"))
    .WithReference(awsConfig);
```

Set `Aspire:Hosting:Floci:Aws:Enabled=false` or call `options.WithEnabled(false)`
to turn it off. A disabled declaration has `IsEnabled == false`, adds no
container or health check, registers no waits, and never retargets references to
an enabled `AddLocalStack` sibling. Explicit `Region` beats
`WithReference(awsConfig)`, which beats the default `us-east-1`. Floci uses no
`LOCALSTACK_AUTH_TOKEN` and never reads or binds that configuration key.

The enabled container uses the pinned tag from
[the Floci image tag declarations](../src/Aspire.Hosting.LocalStack/Floci/FlociAwsContainerImageTags.cs),
listens on container port `4566` with a dynamic host port, defaults to
`ContainerLifetime.Session`, and sets:

- `FLOCI_BASE_URL` to the allocated host view of the `http` endpoint (override with `WithEnvironment("FLOCI_BASE_URL", ...)` after `AddFlociForAws`);
- `FLOCI_DEFAULT_REGION` to the resolved identity region;
- `FLOCI_STORAGE_MODE` to `memory` (or `persistent` with `WithDataVolume()`).

Fluent container helpers on `IResourceBuilder<FlociAwsResource>` are no-ops when disabled:

- `WithDockerSocket()` bind mounts `/var/run/docker.sock` without injecting `DOCKER_HOST` or forcing `-u root`; set `FLOCI_RUN_AS_ROOT=true` via `WithEnvironment` if the host socket requires root access.
- `WithLogLevel(LogLevel)` maps all seven defined `Microsoft.Extensions.Logging.LogLevel` values to `QUARKUS_LOG_LEVEL` (`TRACE`, `DEBUG`, `INFO`, `WARN`, `ERROR`, `FATAL`, `OFF`) and throws `ArgumentOutOfRangeException` on undefined values. Leaving it unset keeps Quarkus `INFO`, which emits the `Ready.` line.
- `WithDataVolume(string? name = null)` enables [data persistence](#data-persistence).
- `WithEagerServices(params AwsEmulatorService[])` requires the listed services to report `running` (enabled) in `/_floci/health` after `/_floci/init` reports `completed.ready == true` with no failed hooks. It writes no service-loading environment variables and keeps unrelated services enabled. External status keys are deduplicated (for example `AwsEmulatorService.DynamoDb` and `AwsEmulatorService.DynamoDbStreams` share `dynamodb`; `AwsEmulatorService.StepFunctions` maps to `states`, even though its Floci disable switch is `FLOCI_SERVICES_STEPFUNCTIONS_ENABLED`). Services that Floci does not list and services hidden from `/_floci/health` (`AwsEmulatorService.Sts`, `AwsEmulatorService.Signin`, `AwsEmulatorService.Ec2InstanceConnect`) are rejected before startup; ordinary AWS SDK calls to hidden services such as STS remain unaffected. Explicit requirements fail closed unless the container uses the cataloged official image (registry omitted, `docker.io`, or `index.docker.io`; exact image name and cataloged tag; no SHA-256 digest): a registry mirror (`WithImageRegistry`), a digest-pinned reference (`WithImageSHA256`), another tag, or a custom image fails before startup. Without `WithEagerServices`, all of those image overrides keep working with default health. A nonempty call replaces the previous list; an empty call leaves it unchanged.

The Floci backend intentionally does not write `LOCALSTACK_AUTH_TOKEN`, `SERVICES`,
`EAGER_SERVICE_LOADING`, `SQS_ENDPOINT_STRATEGY`, `LOCALSTACK_HOST`, `FLOCI_HOSTNAME`,
`LS_LOG` or `DOCKER_HOST` onto the Floci container. Native overrides such as
`WithImage`, `WithImageRegistry`, `WithImageTag`, `WithLifetime` and `WithEnvironment`
remain effective.

### Data Persistence

Floci's `WithDataVolume(string? name = null)` mounts a named volume at
`/app/data` and sets `FLOCI_STORAGE_MODE=persistent`. Omit the name to let Aspire
generate it. This setting is independent of `WithLifetime`; a replacement
container can use the same volume. [`FlociEndpointContractTests`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/Floci/FlociEndpointContractTests.cs)
verifies that S3 object bytes, SQS queues and DynamoDB tables survive replacement.

## Supported Combinations

The composition guard runs before resource startup and provisioning in run
mode. It does not run in publish mode. This package provides two AWS cloud
emulator backends: LocalStack (`AddLocalStack`) and Floci (`AddFlociForAws`).
The guard also recognizes the AWS emulator of
`CommunityToolkit.Aspire.Hosting.Floci` (`AddFlociAws`). It does not detect
other third-party emulators.

| Run-mode composition | Result |
| --- | --- |
| One enabled AWS cloud emulator | Allowed. The emulator [auto-wires](#what-auto-wiring-covers) the AWS resources. |
| One enabled AWS cloud emulator and AWS local tools, such as Lambda tooling | Allowed. |
| One enabled AWS cloud emulator and other disabled declarations | Allowed. The enabled emulator remains in use. |
| Two or more enabled AWS cloud emulators | Rejected before startup. |
| One enabled AWS cloud emulator and the CommunityToolkit Floci AWS emulator (`AddFlociAws`) | Rejected before startup. The error names both resources; use one AWS emulator per AppHost. The toolkit's Floci Azure and GCP emulators are not AWS emulators and are allowed. |
| One enabled AWS cloud emulator and DynamoDB Local | Rejected before startup. The LocalStack.Client connection style cannot send just DynamoDB to another endpoint, and tables declared in a CloudFormation or CDK stack exist only in the cloud emulator. |
| One enabled AWS cloud emulator and concurrent hosted-service startup (`HostOptions.ServicesStartConcurrently = true`, in code or configuration) | Rejected before any hosted service starts, because the AWS cloud emulator needs sequential hosted-service startup: with concurrent startup, the host still starts Aspire's orchestrator, and with it DCP, after the package's pre-orchestrator inspection fails. |
| Only disabled emulator declarations, with or without DynamoDB Local | Allowed. There is no emulator container or LocalStack auto-wire. AWS resources use their configured AWS account; DynamoDB Local keeps its own explicit references. |

For a supported run-mode combination, startup drops waits that target disabled
emulators, even when another emulator is enabled. Waits on enabled or unrelated
resources remain in place. All disabled declarations appear in one startup log
entry, each with its own enablement key. If none is enabled, the entry reads
`AWS cloud emulator '<name>' is disabled (Aspire:Hosting:LocalStack:Enabled=false); AWS resources use the configured AWS account`
for a single disabled LocalStack declaration. Otherwise it names the emulator
that remains enabled. The entry lists the dropped waits, or says that none were
dropped. Publish mode does not emit this entry.

## What Auto-Wiring Covers

In run mode, an enabled emulator auto-wires these resources, whichever order
they are declared in. No call on the resource is needed:

| Resource | What the package does |
| --- | --- |
| CloudFormation template (`AddAWSCloudFormationTemplate`) | Waits for the emulator, and provisions through a CloudFormation client whose service URL is the emulator's host endpoint, signed for the emulator region with its credentials. |
| Imported CloudFormation stack (`AddAWSCloudFormationStack`) | The same client; the stack is read, not changed. |
| CDK stack (`AddAWSCDKStack`) | The same client, a profileless AWS SDK configuration pinned to the emulator region, and the CDK bootstrap stack described below. |
| Lambda SQS and DynamoDB Streams event-source pollers | Wait for the emulator and receive `AWS_ENDPOINT_URL` (plus the DynamoDB and DynamoDB Streams service endpoints for the Streams poller), `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_SESSION_TOKEN`, `AWS_REGION` and `AWS_DEFAULT_REGION` for the emulator, and `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=false`. |
| Every project and executable, and containers with a signal | One [connection style](#connection-styles) each, chosen by [reach](#auto-wire-by-reach). |
| The Lambda test tool and the API Gateway emulator | Credentials, region, `AWS_EC2_METADATA_DISABLED=true`, `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=false`, no profile that the AppHost or its shell selects, and an empty `AWS_SESSION_TOKEN` when none is configured; no endpoint and no `LocalStack__` settings. They ignore `WithAwsConnectionStyle`. |
| A workload with `WithReference(localStack)` | Waits for the emulator and shows the reference on the dashboard. A container is auto-wired by the reference. No connection string is added. |

Declare CloudFormation templates, imported stacks and CDK stacks before the
AppHost is built. A stack added later, for example by a `BeforeStartEvent`
handler, may be too late to wire to the emulator. AppHost startup then stops with
an error that names the stack.

Because the CloudFormation client targets the emulator's own address, the
dashboard shows no AWS console link for these resources.

See [workload callback precedence](#conflicting-settings-stop-the-workload)
for how the package's settings and callbacks interact with `WithEnvironment`.

The emulator is an endpoint resource, not a connection string. AppHost code
that needs its address uses `GetEndpoint("http")` on the builder, or
`app.GetEndpoint("localstack", "http")` in a test.

### CDK bootstrap

In run mode, with an enabled emulator and an official `AddAWSCDKStack`, the
package adds one `CDKBootstrap` template. Aspire.Hosting.AWS deploys it into the
emulator before provisioning any CDK stack. The name is reserved in that model
for both the logical resource and the physical stack. Publish mode does not add
the bootstrap.

On a persistent emulator, Aspire.Hosting.AWS updates a different
`CDKBootstrap` stack to the bundled template, as in 13.x. Upstream compares
the `AspireAppHost_SHA256` digest of the template, parameters and tags, not the
`BootstrapVersion` output.

| Existing stack | What Aspire.Hosting.AWS does |
| --- | --- |
| Absent or `DELETE_COMPLETE` | Submits a `CREATE` change set. |
| `CREATE_COMPLETE`, `UPDATE_COMPLETE` or `UPDATE_ROLLBACK_COMPLETE` | Reuses a matching digest without a write. Otherwise submits an `UPDATE` change set, even for a newer bootstrap version. A recognized no-changes result reuses the stack. |
| `ROLLBACK_COMPLETE` | Deletes the stack, waits for deletion, then submits a `CREATE` change set. `ROLLBACK_IN_PROGRESS` is checked again after it settles. |
| `REVIEW_IN_PROGRESS` | Attempts a new `CREATE` change set without deleting the review stack first. |
| `DELETE_IN_PROGRESS` | Waits for deletion, then submits a `CREATE` change set. |
| Other states, including `CREATE_IN_PROGRESS` or `UPDATE_IN_PROGRESS` | Reports an invalid state for updating. |

If provisioning fails, the bootstrap reaches `FailedToStart` so the CDK
stacks stop waiting and fail, with the dashboard on or off. Provisioning runs
once per AppHost start; another emulator-ready event does not retry it.

### Lambda event sources outside us-east-1

When the emulator's region is not `us-east-1`, ask for version 0.17.0 of AWS's Lambda test tool. The line has to stand
before the first `AddAWSLambdaFunction`:

```csharp
using Aspire.Hosting.AWS.Lambda;

builder.AddAWSLambdaServiceEmulator(new LambdaEmulatorOptions { OverrideMinimumInstallVersion = "0.17.0" });
```

| Event source | LocalStack | Floci |
| --- | --- | --- |
| `WithDynamoDBStreamsEventSource` | Needs the line | Needs the line |
| `WithSQSEventSource` | Works without it | Needs the line |

Both run in that tool. On a machine without it, `Aspire.Hosting.AWS` 17.0.0 installs version 0.14.1, which signs every
request to an emulator for `us-east-1`. LocalStack still finds a queue, because its queue URLs name the region. A newer
version that is already installed stays, so the same AppHost can work on one machine and fail on another. Without the
line you see:

- The Lambda function behind the event source never runs, and the rest of the app works.
- The DynamoDB Streams event source stays `Running` and `Healthy`. Its own log repeats `ResourceNotFoundException`, on LocalStack with `Cannot do operations on a non-existent table` and on Floci with `Requested resource not found`.
- On Floci, the SQS event source is `Finished` with exit code 0. Its own log says `QueueDoesNotExistException: The specified queue does not exist.`

[Upstream Watch](upstream-watch.md#live-the-lambda-test-tool-bundles-an-aws-sdk-that-signs-custom-endpoint-requests-for-us-east-1)
has the cause and says when the line can go.

### A CDK stack with files fails with "The specified key does not exist"

A stack that brings files, for example a Lambda function with `Code.FromAsset` or a `BucketDeployment`, ends in
`Failed to Provision`. Its log says `CREATE_FAILED` and `The specified key does not exist`. A stack that only has an
`Asset` deploys, but the address in its output points to nothing.

`Aspire.Hosting.AWS` 17.0.0 [does not upload the files](upstream-watch.md#live-aspirehostingaws-does-not-upload-the-files-of-a-cdk-stack).
Until it does, upload them yourself between two stacks. The first stack owns the bucket, the AWS CLI uploads the file, and
the stack with the function waits for that upload and reads the code from the bucket. The name `my-code` is enough for an
emulator; for real AWS choose one that is unique in the world:

```csharp
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.S3;
using Aspire.Hosting.AWS.CDK;

var store = builder.AddAWSCDKStack("store");
store.AddConstruct("bucket", scope => new Bucket(scope, "Bucket", new BucketProps { BucketName = "my-code" }));

var upload = builder.AddExecutable("upload", "aws", ".", "s3", "cp", "function.zip", "s3://my-code/function.zip")
    .WaitFor(store);

var functions = builder.AddAWSCDKStack("functions").WaitForCompletion(upload);
functions.AddConstruct("hello", scope => new Function(scope, "Hello", new FunctionProps
{
    Runtime = Runtime.NODEJS_22_X,
    Handler = "index.handler",
    Code = Code.FromBucket(Bucket.FromBucketName(scope, "Source", "my-code"), "function.zip"),
}));
```

On LocalStack, a Lambda function inside the emulator also needs the [Docker socket](#docker-socket-access).

## Connection Styles

Each auto-wired workload gets exactly one connection style. LocalStack.Client
settings and standard AWS SDK settings that name different endpoints or regions
would misroute a workload silently, because the two resolve endpoints
differently. Every setting the package writes to a workload names one emulator
and one region.

| Style | For | What the workload reaches |
| --- | --- | --- |
| `LocalStackClient` | .NET projects, by default | The emulator through LocalStack.Client. |
| `AwsSdk` | Every other auto-wired workload, by default | The emulator through the standard AWS SDK endpoint setting. |
| `Contained` | Workloads you select | Neither the emulator nor the real cloud with an identity the AppHost provides. |

### What each style writes

Every value comes from the emulator: endpoints are resolved in each consumer's
own network, so a host process gets the host address and port and a container
gets the emulator's container-network address and container port.

| Setting | `LocalStackClient` | `AwsSdk` | `Contained` | AWS local tool |
| --- | --- | --- | --- | --- |
| `LocalStack__UseLocalStack` | `True` | `False` | `False` | not written |
| `LocalStack__Session__AwsAccessKeyId`, `__AwsAccessKey`, `__RegionName`, `LocalStack__Config__LocalStackHost`, `__UseSsl`, `__EdgePort` | written | not written | not written | not written |
| `LocalStack__Session__AwsSessionToken` | only with a session token; removed without one | not written | not written | not written |
| `AWS_ENDPOINT_URL` | the emulator URL | the emulator URL | not written | not written |
| `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS` | `false` | `false` | `false`, unless the workload sets it | the same as `Contained` |
| `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` | written | written | written | written |
| `AWS_SESSION_TOKEN` | the token; empty on a host process without one | the same | the same | the same |
| `AWS_REGION`, `AWS_DEFAULT_REGION`, `AWS__Region` | the emulator region | the emulator region | the emulator region | the emulator region |
| `AWS_EC2_METADATA_DISABLED` | `true` | `true` | `true` | `true` |
| `AWS_PROFILE`, `AWS__Profile`, `AWS__AWSProfileName` | On host processes, `AWS_PROFILE` is empty for .NET projects and Aspire's JavaScript apps; for every other program it is removed, or empty when the AppHost's environment has it; `AWS__Profile` and any present spelling of `AWS:Profile` or `AWS:AWSProfileName` are empty. On containers, every present spelling is removed | the same | the same | masked like host processes |

Every region setting the package writes, `AWS_REGION`, `AWS_DEFAULT_REGION`, `AWS__Region` and
`LocalStack__Session__RegionName`, has the same value: the emulator region. `boto3` reads only `AWS_DEFAULT_REGION`. The
two styles that write `AWS_ENDPOINT_URL`, `LocalStackClient` and `AwsSdk`, always
write `AWS_REGION` next to it. With an explicit endpoint the AWS SDK for .NET
takes the S3 bucket location from `AWS_REGION` or the profile, not from the
client, so a missing `AWS_REGION` would let an ambient region decide where
buckets are created. The endpoint value is never empty.

`AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true` makes AWS SDKs ignore
`AWS_ENDPOINT_URL` and call real AWS. The package writes `false` to every
workload it auto-wires, unless the workload may choose and does. This overrides a value inherited from the AppHost
environment and the `ignore_configured_endpoint_urls` field of an AWS profile, so
a custom endpoint on a `Contained` workload also stays in force. A value that a
`Contained` workload or an AWS local tool sets in the model is kept. A .NET client
that uses `GetAWSOptions` also reads `AWS__IgnoreConfiguredEndpointUrls`. When a
host process would inherit that name, in any case and with `:` or `__`, the package
writes `false` to it too, or the workload's own choice when it may choose.

The package never writes `LocalStack__Config__UseLegacyPorts`; LocalStack.Client
uses its own default, and the edge port setting carries the allocated port.

### One emulator in both setting families

| Standard setting | Identical to |
| --- | --- |
| `AWS_ENDPOINT_URL` | the URL that `LocalStack__Config__LocalStackHost` and `LocalStack__Config__EdgePort` spell, in the consumer's own network |
| `AWS_REGION` and `AWS__Region` | `LocalStack__Session__RegionName` |

The `LocalStackClient` style lets LocalStack.Client and plain AWS SDK code in
one workload reach the same emulator; see the
[hosting model](architecture/hosting-model.md#connection-styles-are-written-by-one-owner).

### Auto-wire by reach

A workload can reach a real cloud only with an identity. Host processes inherit
the AppHost's environment and the developer's identity; containers inherit none.

- **Every project and executable** is auto-wired, with or without a reference:
  `AddProject`, `AddCSharpApp`, `AddDotnetProject`, `AddExecutable`, and the
  JavaScript, Python, Go, Java and Rust app resources. The package adds no wait
  and no dashboard relationship, so such a workload starts even while the
  emulator is unhealthy.
  Aspire's hidden docked-terminal host is auto-wired as a host process; an AWS CLI
  running in an attached host shell uses that shell's emulator settings, except
  [with `AWS_PROFILE` in the AppHost's shell](#python-or-the-aws-cli-stops-with-the-config-profile--could-not-be-found).
- **A container** is auto-wired only on a signal: `WithReference(localStack)`,
  `WithAwsConnectionStyle(...)`, `WithReference(awsConfig)`, a reference to a
  CloudFormation template, imported stack, individual stack output, or CDK
  construct (matched by target resource name — a bare `WaitFor(stack)` alone or
  literal text equal to a resolved output does not auto-wire a container), or a
  Dockerfile build, which makes it application code. Other containers, such as
  Redis or Postgres, receive nothing.
- **The Lambda test tool and the API Gateway emulator** get the emulator's
  credentials and region and never an endpoint setting: the tool's bundled AWS SDK
  [signs custom-endpoint requests for the wrong region](upstream-watch.md#live-the-lambda-test-tool-bundles-an-aws-sdk-that-signs-custom-endpoint-requests-for-us-east-1).
  They ignore `WithAwsConnectionStyle`.
- **The event-source pollers** keep the settings in [the table above](#what-auto-wiring-covers).

Each auto-wired workload logs one line naming its style and the reason, for
example `host process`, `referenced AWS resource`, `Dockerfile build`,
`AWS local tool` or `override`. Publish mode writes no emulator settings.

### Selecting a style

The first of these that applies wins:

1. `WithAwsConnectionStyle(style)` on the workload.
2. `options.WithConnectionStyle(style)` in the `AddLocalStack` callback, or
   `Aspire:Hosting:LocalStack:ConnectionStyle` in configuration.
3. The workload type: `LocalStackClient` for a .NET project, `AwsSdk` for every
   other workload.

```csharp
var localStack = builder.AddLocalStack(configure: options => options.WithConnectionStyle(AwsConnectionStyle.AwsSdk));
builder.AddProject<Projects.Api>("api").WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
builder.AddProject<Projects.Reports>("reports").WithAwsConnectionStyle(AwsConnectionStyle.Contained);
```

`AwsConnectionStyle` lives in the `Aspire.Hosting.LocalStack` namespace.

### Conflicting settings stop the workload

The package owns the identity and endpoint settings of an auto-wired workload. It
compares the settings already on the workload before it writes its own, and fails
that workload's start when one of them conflicts:

- an `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` or `AWS_SESSION_TOKEN` that
  differs from the emulator's identity;
- on `LocalStackClient`, an `AWS_ENDPOINT_URL` or `AWS_ENDPOINT_URL_<service>`
  that points anywhere other than the emulator, except
  `AWS_ENDPOINT_URL_BEDROCK_AGENTCORE`, which the AWS integration sets for a
  service the emulator does not serve;
- on `AwsSdk`, an `AWS_ENDPOINT_URL` that points anywhere other than the
  emulator, or `LocalStack__UseLocalStack=true`;
- on `LocalStackClient` and `AwsSdk`, `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true`,
  or its .NET configuration form `AWS__IgnoreConfiguredEndpointUrls=true`.

The error names the resource and the setting, never the value, and suggests
`WithAwsConnectionStyle(AwsConnectionStyle.Contained)`, except for a contained
workload and an AWS local tool, which ignores styles; their errors only ask to
remove the setting. On `AwsSdk`, a global `AWS_ENDPOINT_URL` equivalent to
the emulator endpoint in the workload's network is accepted. A deferred value
is resolved before comparison. A raw `null` or a deferred `null` counts as
absent; an explicitly empty endpoint is invalid. A Windows host process
reads these names in any case, so every spelling of them is checked there. On Linux, macOS, and in
containers the check is case-sensitive. The package writes only the uppercase names. Select `Contained` to keep a custom
global endpoint instead of receiving the emulator's. On `AwsSdk` and `Contained`,
an `AWS_ENDPOINT_URL_<service>` that points elsewhere, for example at a MinIO
container, is kept; on `LocalStackClient`, one that names the emulator is kept.
The package adds its callbacks to workloads already in the model in its builder
`BeforeStart` handler. It wires workloads added by later builder handlers in the
DI phase of `BeforeStart`, then reconciles workloads added after that phase just
before the orchestrator starts. A `WithEnvironment` callback registered before
the package's callbacks is checked against the selected connection style. A
callback appended after them, including by a later startup handler on an
already-wired workload, is not checked and can override them.

### AWS SDK style notes

These apply to plain AWS SDK code in a workload that receives `AWS_ENDPOINT_URL`:
every `AwsSdk` workload, and a .NET project on the `LocalStackClient` style.

- **Signing.** A custom endpoint needs `AWSSDK.Core` 4.0.102.6 or later to sign
  for the configured region; see
  [Upstream Watch](upstream-watch.md#live-the-lambda-test-tool-bundles-an-aws-sdk-that-signs-custom-endpoint-requests-for-us-east-1).
- **S3 addressing.** An emulator endpoint has no per-bucket host names. Set
  `ForcePathStyle = true` on S3 clients.
- **Libraries with an S3 client of their own.** They may not read `AWS_ENDPOINT_URL`. `pyarrow` 26 takes the emulator's
  keys and still sends its S3 requests to real AWS. Give such a library the address in code, for example
  `S3FileSystem(endpoint_override=os.environ.get("AWS_ENDPOINT_URL"))`.
- **Profiles.** A .NET project and an app that is added with Aspire's JavaScript
  methods, such as `AddNodeApp`, always get an empty `AWS_PROFILE`. It also blocks
  a profile that the program brings itself, from a launch profile or from a `.env` file
  whose loader keeps existing variables, as `dotenv` and Next.js do.
  For every other program the package removes an `AWS_PROFILE` that is set in the model,
  unless its value is the literal `""`. When the AppHost's own
  environment has one, the program would inherit it, so the package writes an
  empty value over it.
  It always writes an empty `AWS__Profile`, and it empties any present spelling
  of `AWS:Profile` or the legacy `AWS:AWSProfileName`, regardless of case or
  whether it uses `:` or `__`. It leaves `AWS_DEFAULT_PROFILE`, `ProfilesLocation` and
  `AWSProfilesLocation` unchanged.
  On Windows it treats any spelling of `AWS_PROFILE` that differs only
  in case the same way, because native environment lookup there is case-insensitive. The AWS
  SDKs for .NET and JavaScript and `AWSSDK.Extensions.NETCore.Setup` treat empty selections as unset and
  resolve the emulator's environment credentials. [Python and the AWS CLI do not](#python-or-the-aws-cli-stops-with-the-config-profile--could-not-be-found). Containers do not inherit the
  AppHost environment, so the package removes `AWS_PROFILE` and every spelling of
  `AWS:Profile` and `AWS:AWSProfileName` from the model without adding empty
  values. The Lambda
  test tool, API Gateway emulator, and SQS and DynamoDB Streams event-source
  pollers apply the same profile overrides as host workloads. A poller also does
  not receive the profile or region of its Lambda function's AWS SDK configuration. A profile selected
  by name in application code remains outside the package's reach.
- **Service-specific endpoints.** The package relies on the global
  `AWS_ENDPOINT_URL`. The only service-specific keys it writes are
  `AWS_ENDPOINT_URL_DYNAMODB` and `AWS_ENDPOINT_URL_DYNAMODB_STREAMS`, for the
  DynamoDB Streams poller, next to the global key. The AWS SDK for .NET builds
  `AWS_ENDPOINT_URL_<service>` names with culture-sensitive case conversion:
  under the `tr-TR` or `az` culture a service id with a lowercase `i`, such as
  `Kinesis`, yields a dotted capital `İ`, and the SDK silently does not read your
  `AWS_ENDPOINT_URL_KINESIS`. The global key is not affected.

### Python or the AWS CLI stops with "The config profile () could not be found"

This happens when `AWS_PROFILE` is set in the shell that starts the AppHost, and the AppHost starts the AWS CLI or a
Python program that uses `boto3` on your machine, also with `AddPythonApp` or `AddUvicornApp`. The package writes an empty
`AWS_PROFILE` over the inherited one, so that no program takes your real keys, and these two look for a profile with that
empty name. The program stops instead of using a real identity.

Start the AppHost without the variable:

```bash
env -u AWS_PROFILE aspire run
```

In PowerShell, run `Remove-Item Env:AWS_PROFILE` first. The variable can also come from the `launchSettings.json` of the
AppHost; remove it there. Programs in containers are not affected, because they do not inherit the shell.

The message also appears, even without `AWS_PROFILE` in the shell, when a .NET project or an app that is added with Aspire's
JavaScript methods itself starts the AWS CLI or a Python program. These apps always have the empty value and pass it on.
Give the program that they start its own environment without `AWS_PROFILE`:

```csharp
using System.Diagnostics;

var start = new ProcessStartInfo("aws", "sqs list-queues");
start.Environment.Remove("AWS_PROFILE");
using var process = Process.Start(start);
```

In Node, pass `spawn` an `env` without it.

### A JavaScript program that is started with AddExecutable reads a profile from its .env file

The JavaScript SDK prefers a selected profile to the keys in the environment. A program that is started with
`AddExecutable("web", "node", ...)` and has `AWS_PROFILE` in its own `.env` file therefore takes the keys of that profile.
Add the app with Aspire's JavaScript methods, or set an empty value on the resource:

```csharp
builder.AddExecutable("web", "node", "../web", "server.js").WithEnvironment("AWS_PROFILE", "");
```

- Write the value as the literal `""`. The package removes a parameter, also an empty one.
- Set it after `WithReference(awsConfig)`, if the resource has one. The later call decides.
- Both ways out work for loaders that keep existing variables, as `dotenv` and Next.js do. A loader that overwrites them, such
  as `env-cmd`, still selects the profile. Remove `AWS_PROFILE` from the file then.

A Python program does the same when it gives `boto3` the name of the profile itself, as in
`boto3.Session(profile_name=os.environ.get("AWS_PROFILE"))`. An empty value stops it with the message of the section above, so
remove `AWS_PROFILE` from its `.env` file.

### What the guarantee covers

With an enabled emulator in run mode, the AppHost assigns the emulator's
identity to the workloads it auto-wires. The identity sentinel rejects
the keys `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_SESSION_TOKEN`,
`AWS_PROFILE`, `AWS__Profile` and the legacy `AWS__AWSProfileName` in the model
environment of other containers, even when a value is empty. It matches
`AWS__Profile` and `AWS__AWSProfileName` in any case and with `:` or `__`. Native
keys follow the host's environment name casing.

For those containers, the sentinel also inspects the model's mount annotations.
It rejects a bind source or container target with a `.aws` path segment, and a
volume named `.aws`. Bind sources are compared case-insensitively on Windows and
macOS, and case-sensitively on Linux. Container targets and volume names use
case-sensitive matching.

On any workload, the sentinel checks the model's `AWS_ENDPOINT_URL`,
`AWS_ENDPOINT_URL_<SERVICE>` and `AWS__ServiceURL` values when they are strings,
`Uri` values, or reference expressions made entirely of literal text.
`AWS__ServiceURL`, in any case and with `:` or `__`, is the endpoint that
`GetAWSOptions` gives a .NET client, and it wins over `AWS_ENDPOINT_URL`. The
package leaves an `AWS__ServiceURL` that is not a real AWS host as it is. It rejects endpoints at
`amazonaws.com`, `amazonaws.com.cn`, `api.aws`, and their subdomains, including
bare host names and host names with a port. For host processes, it also checks
endpoint settings inherited from the AppHost environment. A same-name model
setting that reaches the launch environment takes precedence. An empty string
clears an inherited value; an empty literal reference expression does not,
because Aspire drops it. Containers receive no AppHost environment settings
through inheritance.

The sentinel captures the endpoint key names and whether each points to a real
AWS host once, at the first host workload environment evaluation that reaches
the sentinel or in its hosted service's synchronous `StartAsync` after every
`StartingAsync` has finished, whichever comes first. All host workloads share
that classification, including on workload restart. Aspire copies the AppHost environment into DCP's
launch configuration later, during the orchestrator's `StartAsync`, after DCP
runtime and certificate preparation. A change between those two reads can make
the sentinel's classification differ from what DCP inherits. Changes after
DCP takes its copy do not affect the environment it passes to workloads.

A violation during resource startup leaves the resource in `FailedToStart`;
an early environment gather during `BeforeStartEvent` that reaches the sentinel
throws on a violation and aborts AppHost startup if the exception propagates.
If a workload's environment is gathered before the package attaches its
callbacks, the early gather bypasses inspection and a later gather can lose
previously evaluated settings. The cause is that
[Aspire caches evaluated callbacks](upstream-watch.md#live-appending-an-environment-callback-after-a-gather-can-drop-settings).

The sentinel does not inspect deferred values such as parameters and endpoint
references, or callbacks added after the sentinel.
Later launch configuration such as certificate trust, container runtime
arguments, credentials in code or an image, and profiles selected in code are
also outside the inspection.

## Runtime Selection and Container Activation

The default uses the current `docker.io/localstack/localstack` image.
`WithLegacyRuntime()` selects the supported token-free legacy image. Both presets
use fixed version tags from [the image tag declarations](../src/Aspire.Hosting.LocalStack/LocalStack/LocalStackContainerImageTags.cs),
independent of the AppHost version. The legacy image does not include every new
capability or vendor backport.

```csharp
var localStack = builder.AddLocalStack().WithLegacyRuntime();
```

Use Aspire's `WithImageTag(tag)` to select another tag, `WithImage(image, tag)`
to select another image, or `WithImageRegistry(registry)` to select a mirror.
Aspire's `WithImageSHA256` also remains available for explicit overrides. Select
the preset first if the override sets a value equal to the default: Aspire does
not record that write, so a later `WithLegacyRuntime()` can still change the
default tag. [`WithImage(image)`](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting/ContainerResourceBuilderExtensions.cs#L442-L483)
without a tag or digest selects Aspire's `latest`; pass an explicit version tag to pin it.

A different mirror, image or tag is custom, not a qualified preset. There is
no runtime registry lookup, automatic downgrade or real-AWS fallback. The
activation check captures the image after `BeforeStart` and all hosted-service
`StartingAsync` callbacks, before Aspire prepares the container. Edits after
preparation do not change the prepared image or how a restart is checked. An override
that matches the qualified current image still requires activation.

### Activation Is Not AWS Identity

Current LocalStack images require a LocalStack activation token and appropriate
account entitlement. Obtain/manage it in the
[LocalStack Web App](https://app.localstack.cloud/workspace/auth-tokens).
The package does not log in, manage accounts/licenses, install a CLI, or turn
that token into AWS access keys, session credentials or Client workload settings.

Provide `LOCALSTACK_AUTH_TOKEN` through the AppHost's secure configuration or
environment, or pass a secret parameter on the resource builder:

```csharp
var activation = builder.AddParameter("localstack-activation", secret: true);
var localStack = builder.AddLocalStack().WithAuthToken(activation);
```

Do not hardcode tokens or commit them to configuration files. `WithAuthToken`
requires `Secret == true`. It retains the original parameter without reading
its value. In run mode the package takes the token from the first of these
sources:

1. The caller's secret parameter from `WithAuthToken`. A failed explicit
   parameter does not fall back to AppHost configuration.
2. Nonblank AppHost configuration at `LOCALSTACK_AUTH_TOKEN`. At `BeforeStart`
   the package turns it into a secret parameter named `{name}-auth-token`. The
   package truncates the resource-name prefix and trims trailing hyphens to fit
   Aspire's 64-character limit. If the name is already in use, startup rejects
   it. Pass a secret parameter explicitly with `WithAuthToken(parameter)`.
3. A `LOCALSTACK_AUTH_TOKEN` value set with `WithEnvironment` on the LocalStack
   resource. It is used only when neither of the first two sources exists.

The package binds source 1 or 2 just before Aspire evaluates the container
environment, after the AppHost's own `WithEnvironment` calls, including those
made from a `BeforeStart` handler. If the environment then holds a
`LOCALSTACK_AUTH_TOKEN` value from `WithEnvironment`, the package replaces it and
writes one warning to the resource log for each start of the resource. The
warning names the resource and the `WithEnvironment` source. It never contains
the value. Remove the `WithEnvironment` call and keep `WithAuthToken` or
configuration.

The exception is a `WithEnvironment` value written after the package has added
its binding. The package does not see it in time. When Aspire evaluates the
environment with such a value, the outcome depends on the package's sources:
with `WithAuthToken` or configuration, the later value overwrites the package's
token; on the current image without another source, the start fails before the
later value is applied, so it does not count. A value is too late when it is
written:

- on an explicit-start resource: from any handler that runs after the
  resource's endpoints are allocated, for example a `BeforeResourceStarted`
  handler or another resource's `ConnectionStringAvailable` handler, or from an
  endpoint-allocation handler registered after the package's;
- on any other resource: from a `BeforeResourceStarted` handler registered after
  the package's.

The emulator is an endpoint resource and raises no `ConnectionStringAvailable`
event of its own. On a persistent explicit-start resource, a value written after
endpoint allocation, for example from a `BeforeResourceStarted` handler or from
another resource's `ConnectionStringAvailable` handler, is not part of the
container Aspire creates at application start, so the package's token stays until
the environment is evaluated again, for example on a restart.

A value written while the AppHost model is built, or from a `BeforeStart`
handler, is in time. `WithAuthToken` and configuration have no such limit.

The exact qualified current image needs one of the three sources. A
`WithEnvironment` value that is empty or only whitespace counts as missing. A
parameter or expression passed to `WithEnvironment` counts without the package
resolving it. Without a source, the missing-token error comes before any
container is created: the resource reaches `FailedToStart`, and its log names
the resource and `LOCALSTACK_AUTH_TOKEN` and lists the configuration, parameter
and legacy-runtime options. `StartAsync` does not throw for it.

Legacy and custom images can start without an activation token and keep one
when supplied. Configure image and activation settings during ordinary model
construction. Aspire resolves the parameter value and LocalStack validates the
token and entitlement.

Disabled resources and publish mode do not run activation validation or create
an automatic parameter or environment binding. The package does not remove
caller-owned parameters. LocalStack itself stays out of the deployment manifest.

Secret flags protect normal framework presentation, not host/container
administrators, arbitrary object serialization or vendor logs. This is not hot
credential rotation; the package does not delete user data or license caches.

### Shared Runtime Validation and Trusted CI

The C# entry point reads `AllTargetFrameworks` from MSBuild and runs the full
integration project for a `current` or `legacy` profile on each framework, using standard `dotnet test`. This
includes the common runtime scenarios and the configuration/manifest tests; it does not filter the project to the common
manifest. Native HTML, JSON and TRX reports remain enabled. Error messages, stack
traces and live command output are retained, with activation tokens masked rather
than entire diagnostic sections removed.

```sh
dotnet tools/localstack-tool.cs -- run-runtime legacy artifacts/runtime/legacy
dotnet tools/localstack-tool.cs -- run-runtime current artifacts/runtime/current
dotnet tools/localstack-tool.cs -- validate-runtime artifacts/runtime/current artifacts/runtime/legacy
```

Use new or empty output directories. Each profile stores a separate record under
its framework subdirectory. To diagnose one target, pass its framework as the final argument to both `run-runtime` and `validate-runtime`; these single-target commands use the supplied profile directories directly. Publication always uses the full set. Current requires `LOCALSTACK_AUTH_TOKEN` in
the process environment, never in command arguments. Each profile's test session
has a 45-minute limit that only stops a hung run (each test keeps its own limit), and
its test step, including the build, has a 60-minute limit. A session in which no test
finishes for 15 minutes is stopped as hung after the test platform names the tests still running. A step that exceeds it, for example one
blocked in native code that the test platform's own timeout cannot interrupt, has its
whole process tree stopped and fails with a timeout error; its record says `failed`.
Ctrl+C stops the test process tree and exits 130; the record says `cancelled` and
the incomplete scratch directory is kept for inspection. A cancelled run is never
acceptance evidence. Credential-bearing reports
are generated in private scratch space and masked before being copied to the
artifact directory. An immediate authenticated HTML uploader cannot bypass that
boundary: the command fails before starting rather than disabling reporting or
uploading an unmasked report. The existing secret-free/unit upload path is retained.

Each run writes `profile-run.json` (`schema_version` 2). It records the execution-time
revision, source cleanliness, target configuration, an `execution_id`, and the SHA-256 of `runtime.trx`
and of every host image receipt. The integration tests receive the same id through
`LOCALSTACK_TEST_EXECUTION_ID` and write it into each receipt. Runnable scenarios
record the image DCP reported, not whether the resource became healthy. The
composition-rejection scenario records the declared image because it never prepares
a container. The validator requires:
- both complete passing profiles;
- a matching clean revision and configuration;
- the same executed test identities;
- every fixture/direct-host receipt carrying its run's id;
- an artifact inventory whose hashes match the files exactly.
Evidence from an older schema, a dirty development run or a missing credential
cannot certify a release. The hashes prove consistency within one run's folder, not
authenticity against someone who can rewrite the whole folder.

The secret-free CI suite runs the legacy profile, one job per framework. Trusted CI also runs
one job per framework, with the legacy and then the current profile. Before publication, a last
job downloads the records of every framework, validates a current and legacy pair for each
evaluated framework and uploads the records together as `runtime-evidence-<sha>`.

Report publication fails closed when an activation token is present. Every report
is masked, then checked for the raw, HTML-encoded and URI-escaped token in its
relative path, its text, its JSON keys and the decoded TUnit HTML payload, before
anything is copied. An unsupported file type, a malformed known format or an
unknown HTML payload layout fails the run. Masked reports still reach the output
when a later validation step fails. A run without a token copies its reports
unchanged. The child writes the GitHub step summary to private scratch; the runner
masks and checks it on every exit path before appending it to the real summary.

The CI and dependency review workflows cover PRs targeting `master` and `release/**`.
The CI build, unit tests and legacy integration suite
run without the LocalStack CI token. The trusted pair runs in the
reusable workflow `.github/workflows/runtime-pair.yml`, in the `localstack-current`
GitHub environment. The calling workflows pass the organization's `LOCALSTACK_AUTH_TOKEN`
secret, a LocalStack CI token, to the reusable workflow as `LOCALSTACK_CI_AUTH_TOKEN`;
the jobs that run the profiles expose it to the current profile as `LOCALSTACK_AUTH_TOKEN`. It never uses a
developer's personal token or a fork PR checkout. It runs on canonical pushes to `master` or a `release/**` branch,
and on a manual run of the CI workflow or of `publish-nuget.yml` in the canonical
repository whose `trusted_revision` input equals the selected ref's SHA. A SHA
mismatch skips the pair and publication. Every publication path
needs the passing pair for the same SHA, plus a `verify-consumer` pass on the packed
archive:
- the CI workflow's continuous deployment;
- the manual `publish-nuget.yml` workflow.
The trust decision is the owner's: a manual run names the exact SHA, and master
receives only what the owner merges. The environment's protection rules are not an
additional approval gate.

The CI token is an organization secret, so GitHub supplies it to every workflow run in
this repository except fork pull requests. A pull request from a branch of this
repository runs its own edited workflow files and can therefore read it. The model
assumes that only the owner has write access; giving others write access requires
moving the token to an environment-only secret first.

Because only the owner has write access, pushes to a canonical `release/**` branch publish a GitHub Packages preview after the same-SHA checks pass, except when only Markdown files or the root `LICENSE` change.
To publish a preview manually, run **CI/CD Pipeline** on the release branch
in the canonical repository. Set `trusted_revision` to the full SHA of the reviewed
commit at the selected branch tip and enable `publish_packages`. The build, both
runtime profiles and the packed-consumer check must pass for that revision before CI
pushes `<VersionPrefix>-preview.N` to GitHub Packages. `VersionPrefix` is the hosting project's evaluated MSBuild value; `N` is the workflow run number. Rerunning
the same run reuses the version, and the package push skips duplicates. Pull requests do not publish previews.

The environment and its protection rules are repository settings, and the CI token is an
organization secret; the owner maintains both.

The independent packed-consumer check is:

```sh
dotnet tools/localstack-tool.cs -- verify-consumer artifacts/runtime-baseline-pack artifacts/compatibility/consumer
```

Supply one locally packed `LocalStack.Aspire.Hosting` archive. The check verifies
the archive contents (`lib/<tfm>/Aspire.Hosting.LocalStack.dll` for every target in
`AllTargetFrameworks`, required package assets, tags, and `Aspire.Hosting` and
`Aspire.Hosting.AWS` as the only `.nuspec` dependencies), verifies the package hash,
builds an independent consumer against the archive with the consumer fixture's own SDK and C# version (reading
`AspireVersion` and `AWSSDK.SQS` from `Directory.Packages.props`), checks the
resolved assemblies in `obj/project.assets.json` and the output folder, and runs
the consumer against a running legacy LocalStack emulator with isolated empty AWS
profile files. The consumer calls the 17.0 shape: config- and option-disabled
`AddLocalStack` handles, native container APIs, `WithAwsConnectionStyle` overrides
(`AwsSdk` and `Contained`), `WithReference` on enabled and disabled handles, and a
live SQS create/send/receive round trip (`ROUNDTRIP_OK` and `ABI_OK`).
The fixture also declares a typed service requirement (`AwsEmulatorService.Sqs`)
on both an enabled and an option-disabled handle. Two negative controls must fail: a changed
package checksum, and the same consumer run without the candidate assembly. There
is no binary baseline: callers of the removed 13.x APIs must migrate and recompile,
and a 17.0 binary baseline returns with the first stable 17.0.0. Restore caches
and staged binaries are temporary; logs and hash evidence remain in the output
directory. The check does not replace the full runtime acceptance suite.

## Service Loading Strategy

LocalStack supports two service loading strategies via the [`EAGER_SERVICE_LOADING`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#core) configuration.

### Lazy Loading (Default)

Services start only when first accessed. This provides faster initial container startup but adds latency to the first request that uses each service.

```csharp
var localstack = builder.AddLocalStack(); // No eager loading - uses lazy loading
```

**When to use:**

- Local development (faster container startup)
- Exploratory development where service usage isn't predictable
- When working with many services but only using a few

### Eager Loading

Requests that LocalStack load specific AWS services during container startup (or, on Floci, verifies that those services report `running` after `/_floci/init` completes). The health check waits for each requested service to report `running`. This is a startup condition, not a guarantee that a particular operation will succeed.

```csharp
builder.AddLocalStack().WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3);
```

On LocalStack, this sets the [`EAGER_SERVICE_LOADING=1`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#core) and [`SERVICES`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#core) environment variables automatically from the pinned AWS Service Ledger mapping for the selected cataloged LocalStack runtime (`localstack-current` at its bound tag or `localstack-legacy`), deduplicating external keys. Services not listed for the selected runtime (for example `AwsEmulatorService.ApiGatewayV2` on the legacy `4.14.0` runtime) are rejected before startup. Explicit requirements fail closed unless the container uses a cataloged official image (registry omitted, `docker.io`, or `index.docker.io`; exact image name and cataloged tag; no SHA-256 digest): a registry mirror (`WithImageRegistry`), a digest-pinned reference (`WithImageSHA256`), another tag, or a custom image fails before startup. Without `WithEagerServices`, all of those image overrides keep working with default health. Undefined `AwsEmulatorService` values are rejected immediately at the call site on an enabled resource.

Each nonempty `WithEagerServices` call replaces the previous list; it does not
append to it. Calling it with no arguments leaves the existing list unchanged.
On a disabled emulator handle, the call does nothing.
On LocalStack, do not also set `SERVICES` or `EAGER_SERVICE_LOADING` with `WithEnvironment`.
If both were configured during model construction, Aspire's environment
evaluation rejects the conflicting key regardless of declaration order.

> **Enabled, preloaded and health-required sets differ.** On LocalStack, the package emits `SERVICES` and requests eager loading, but the selected backend applies its available-provider filtering, mandatory dependencies and strict-loading policy. Do not assume the list is an exact final allow-list across images. Package health still requires every requested service to report `running`; missing or disabled status never reports healthy. On Floci, `WithEagerServices` writes no service switches and leaves unrelated services enabled.

**When to use:**

- CI/CD pipelines that need a named service before dependent workloads start
- Integration tests that would otherwise trigger initialization on the first call
- When you know exactly which services you'll use

**Available Services:**

Choose values from the generated [`AwsEmulatorService`](../src/Aspire.Hosting.LocalStack/AwsEmulatorService.g.cs) enum (generated from the pinned AWS Service Ledger). Common examples:

```csharp
localStack.WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.Sns, AwsEmulatorService.SecretsManager);
```

Inspect the [LocalStack health endpoint](https://docs.localstack.cloud/aws/capabilities/networking/internal-endpoints/#localstack-endpoints) at `/_localstack/health` (or `/_floci/health` on Floci) for this instance's service states. Visible keys can vary by version and entitlement. A mapping or a visible key does not guarantee that the active plan can run the service. Only `running` satisfies the explicit health requirement; `available`, `disabled`, and missing keys do not. The response is not an operation coverage list.

## Container Lifetime

Controls when the LocalStack container is created and destroyed.

### Session (Default - Recommended)

Container is created when the application starts and destroyed when it stops. This is the default lifetime and aligns with Aspire's conventions.

```csharp
// Default - no need to set explicitly
localStack.WithLifetime(ContainerLifetime.Session);
```

**When to use:**

- CI/CD pipelines (clean slate for each run)
- Integration tests (isolated test runs)
- When you want guaranteed clean state
- Most development scenarios

### Persistent

Container survives application restarts. Data may persist between debugging sessions depending on your configuration.

```csharp
localStack.WithLifetime(ContainerLifetime.Persistent);
```

Aspire reuses the container only while its configuration, including the host
port, stays the same. See [port configuration](#port-configuration) for how the
allocated port is kept across runs.

**When to use:**

- Local development when you want container reuse between runs
- When combined with [LocalStack persistence](https://docs.localstack.cloud/aws/capabilities/state-management/persistence/)
- When working with large infrastructure that's slow to provision

## Port Configuration

Controls how LocalStack's port is mapped from the container to the host machine.

### Default Behavior

Aspire allocates a host port when none is set, even with persistent lifetime.
LocalStack still listens on container port `4566`. For the default proxyless
persistent endpoint, Aspire reuses its allocated host port from the AppHost's
user secrets or the file designated by `ASPIRE_SECRETS_FILE`
(with `DcpPublisher:RandomizePorts=false`). If it cannot persist a dynamic
port, Aspire warns and may recreate the container on restart. Use a fixed host
port or an explicitly proxied endpoint if that suits your AppHost better.

### Static Port Mapping

You can explicitly specify a port to ensure predictable endpoint URLs:

```csharp
localStack.WithEndpoint("http", endpoint => endpoint.Port = 4566);
```

### When to Use Static Ports

**Use static ports when:**

- You need predictable endpoint URLs across runs
- External tools need to connect to a known port
- You're integrating with legacy systems expecting specific ports
- Debugging network issues and need consistency

**Use dynamic ports when:**

- Running multiple instances simultaneously (tests, parallel development)
- Avoiding port conflicts with other services
- In CI/CD environments with parallel builds

### Port Conflict Resolution

If you encounter port conflicts:

```csharp
// Option 1: Use a different static port
localStack.WithEndpoint("http", endpoint => endpoint.Port = 4567);

// Option 2: Remove the fixed port and let Aspire assign one.
```

## Advertised Addresses

With `SQS_ENDPOINT_STRATEGY=dynamic` (the default set by `AddLocalStack`),
LocalStack derives each SQS `QueueUrl` from the request. A host workload
receives the host address and mapped port it used; a workload on the container
network receives the container address and target port it used. To choose a
different strategy, call `WithEnvironment("SQS_ENDPOINT_STRATEGY", "standard")`
after `AddLocalStack`.

The package does not set `LOCALSTACK_HOST`. For URLs that depend on that
setting, such as S3 virtual-host URLs, LocalStack keeps its own container view
of its address: `localhost.localstack.cloud` on its gateway port, 4566, in the
qualified legacy image. Those URLs are not guaranteed to work from workloads
outside the emulator container. This SQS behavior does not configure the SDK
endpoint for a workload.

On **Floci**, every returned URL is derived from a single `FLOCI_BASE_URL`
setting ([Upstream Watch](upstream-watch.md#live-floci-advertises-one-base-url)).
`AddFlociForAws` binds `FLOCI_BASE_URL` to the allocated host view of its `http`
endpoint so host workloads and raw URL callers following a returned SQS
`QueueUrl` reach the emulator. Workloads on the container network still receive
the container endpoint in `AWS_ENDPOINT_URL`, and SDK calls routed through that
configured endpoint succeed; however, a container caller that follows the
returned host-view `QueueUrl` directly cannot reach the host loopback port.
When every URL-following caller runs on the container network, override the
setting with the container-view self-reference:

```csharp
floci.WithEnvironment("FLOCI_BASE_URL", floci.GetEndpoint("http"));
```

SNS certificate URLs and Lambda function URLs are not separately qualified.

## Custom Container Registry

Configure LocalStack to pull from private registries or container mirrors.

### Why Use Custom Registries?

Organizations often need to pull images from:

- **Private registries** (Artifactory, Harbor) for compliance/security
- **Container mirrors** to avoid Docker Hub rate limits
- **Internal registries** (Azure Container Registry, AWS ECR) for air-gapped environments
- **Custom builds** with organization-specific configurations

### Image Overrides

Use Aspire's native image methods to specify the complete image location:

```csharp
builder.AddLocalStack()
    .WithImage("docker-mirrors/localstack/localstack", "my-current-tag")
    .WithImageRegistry("artifactory.company.com")
    .WithAuthToken(activation);
```

**Defaults:**

- Registry: `docker.io` (Docker Hub)
- Repository: `localstack/localstack`
- Tag: the fixed, qualified current image, not a floating `latest`. See [Runtime Selection and Container Activation](#runtime-selection-and-container-activation) for the current and legacy presets.

For activation, the exact current path and tag are recognized without a registry and with either `docker.io` or `index.docker.io`. The package does not check activation for custom images, but a current LocalStack image still needs `LOCALSTACK_AUTH_TOKEN`. Pass it with `WithAuthToken`.

### Common Scenarios

#### Artifactory

```csharp
localStack.WithImage("docker-local/localstack/localstack", "my-tag")
    .WithImageRegistry("artifactory.company.com");
```

#### Azure Container Registry (ACR)

```csharp
localStack.WithImage("localstack/localstack", "my-tag")
    .WithImageRegistry("mycompany.azurecr.io");
```

#### AWS Elastic Container Registry (ECR)

```csharp
localStack.WithImage("localstack/localstack", "my-tag")
    .WithImageRegistry("123456789012.dkr.ecr.us-west-2.amazonaws.com");
```

#### GitHub Container Registry (GHCR)

```csharp
localStack.WithImage("myorg/localstack", "custom-build-123").WithImageRegistry("ghcr.io");
```

#### Pin to Specific Version

```csharp
// Only override the tag to use a different LocalStack version
localStack.WithImageTag("my-tag").WithAuthToken(activation);
```

Any tag other than the qualified current one is a custom identity. The package does not check activation for it, so check the image's own requirements. Every LocalStack image from `2026.03.0` on, `latest` included, requires `LOCALSTACK_AUTH_TOKEN`; pass it with `WithAuthToken`.

### Authentication

Container registry authentication is handled by Docker/Podman on the host machine. Ensure you're logged in before running:

```bash
# Docker Hub
docker login

# Private registry
docker login artifactory.company.com

# Azure Container Registry
az acr login --name mycompany

# AWS ECR
aws ecr get-login-password --region us-west-2 | docker login --username AWS --password-stdin 123456789012.dkr.ecr.us-west-2.amazonaws.com
```

An explicit override that exactly matches the qualified current image keeps that image's activation requirement.

## Logging and Debugging

### Debug Level

Controls LocalStack's [`DEBUG`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#core) flag for increased log verbosity.

```csharp
localStack.WithEnvironment("DEBUG", "1");
```

The package does not set `DEBUG` by default. LocalStack accepts:

- `0`: Standard log level
- `1`: Increased log level with more verbose logs (useful for troubleshooting)

### Log Level

Controls LocalStack's [`LS_LOG`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#core) environment variable.

```csharp
localStack.WithLogLevel(Microsoft.Extensions.Logging.LogLevel.Debug);
```

`WithLogLevel` takes `Microsoft.Extensions.Logging.LogLevel`. LocalStack maps
`Trace` to `trace`, `Debug` to `debug`, `Information` to `info`, `Warning` to
`warn` and `Error` (the default) to `error`. `Critical`, `None` and undefined
values throw `ArgumentOutOfRangeException` on an enabled resource. For
LocalStack's internal trace level, use `WithEnvironment("LS_LOG", "trace-internal")`.

**Note:** `LS_LOG` currently overrides the `DEBUG` configuration in LocalStack.

For more details on LocalStack logging, see the [official logging documentation](https://docs.localstack.cloud/aws/capabilities/config/logging/).

On **Floci**, `WithLogLevel` takes `Microsoft.Extensions.Logging.LogLevel` and writes
`QUARKUS_LOG_LEVEL` (`Trace`→`TRACE`, `Debug`→`DEBUG`, `Information`→`INFO`,
`Warning`→`WARN`, `Error`→`ERROR`, `Critical`→`FATAL`, `None`→`OFF`). Leaving it
unset keeps Quarkus `INFO`.

The generated TypeScript and Go APIs expose the same enum: use
`withLogLevel(LogLevel.Debug)` in TypeScript or `WithLogLevel(LogLevelDebug)` in Go.

## Docker Socket Access

LocalStack Lambda requires access to Docker on the host to create containers for function execution.

### Enabling Docker Socket

```csharp
localStack.WithDockerSocket();
```

This bind mounts `/var/run/docker.sock` and sets
`DOCKER_HOST=unix:///var/run/docker.sock` in the LocalStack container. The
package sets neither by default.

### When to use

- Running Lambda functions with LocalStack Lambda emulator
- Using container-based LocalStack features

### Security considerations

- Grants the LocalStack container access to Docker on the host
- Only enable when specifically needed for Lambda or other container-based features
- Not mounted unless the AppHost calls `WithDockerSocket()`

**Note:** The [playground Lambda examples](../playground/lambda) use the AWS Lambda test tool and do not require this setting.

## Advanced Environment Variables

For advanced scenarios, you can pass custom environment variables to the LocalStack container:

```csharp
localStack.WithAuthToken(activation).WithEnvironment("PERSISTENCE", "1");
```

**Important:** Use [activation configuration](#activation-is-not-aws-identity)
for the activation token and [eager loading](#eager-loading) for `SERVICES` and
`EAGER_SERVICE_LOADING`.

**Common Use Cases:**

- Licensed LocalStack features and newer LocalStack images, both of which need [`LOCALSTACK_AUTH_TOKEN`](https://docs.localstack.cloud/aws/capabilities/config/configuration/#localstack-for-aws) - on LocalStack 4.x the auth token replaced `LOCALSTACK_API_KEY`, which no longer activates a license
- [Persistence configuration](https://docs.localstack.cloud/aws/capabilities/state-management/persistence/) (`PERSISTENCE`)
- Custom [configuration options](https://docs.localstack.cloud/aws/capabilities/config/configuration/)

## Configuration Patterns

### Development (Fast Iteration)

```csharp
builder.AddLocalStack().WithLogLevel(LogLevel.Warning);
```

### Development (Container Reuse)

```csharp
builder.AddLocalStack().WithLifetime(ContainerLifetime.Persistent).WithLogLevel(LogLevel.Warning);
```

### CI/CD

```csharp
builder.AddLocalStack().WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3);
```

### Enterprise with Private Registry

```csharp
builder.AddLocalStack()
    .WithImage("docker-local/localstack/localstack", "my-current-tag")
    .WithImageRegistry("artifactory.company.com")
    .WithAuthToken(activation)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithLogLevel(LogLevel.Warning)
    .WithEndpoint("http", endpoint => endpoint.Port = 4566);
```

### Debugging

```csharp
builder.AddLocalStack()
    .WithLogLevel(LogLevel.Debug)
    .WithEnvironment("DEBUG", "1")
    .WithEndpoint("http", endpoint => endpoint.Port = 4566)
    .WithEagerServices(AwsEmulatorService.Sqs);
```

### Integration Testing

```csharp
builder.AddLocalStack().WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb);
```

## Azure Emulators (Preview)

The `LocalStack.Aspire.Hosting.Azure` package provides `AddLocalStackForAzure` and `AddFlociForAzure` for running typed `Aspire.Hosting.Azure` declarations locally without modifying application SDK registrations. It has no dependency on `LocalStack.Aspire.Hosting` or `Aspire.Hosting.AWS`.

### Canonical Azure Configuration

Each backend binds its own independent nested section under `Aspire:Hosting`:

```json
{
  "Aspire": {
    "Hosting": {
      "LocalStack": {
        "Azure": {
          "Enabled": true
        }
      },
      "Floci": {
        "Azure": {
          "Enabled": true
        }
      }
    }
  }
}
```

Both entries are enabled by default and always return a non-null builder whose `IsEnabled` property reflects the effective setting. When disabled or in publish mode, no emulator container, wait, adoption annotation, activation parameter, or workload identity callback is added to the model.

### Supported Azure Run-Mode Combinations

- At most one Azure cloud emulator may be enabled per AppHost (`AddLocalStackForAzure`, `AddFlociForAzure`, or the CommunityToolkit Floci Azure emulator).
- CommunityToolkit AWS and GCP emulators remain allowed alongside an enabled Azure emulator.
- An Azure Storage account configured with `RunAsEmulator()` (Azurite) is preserved untouched alongside adopted typed Storage accounts.
- `AddFlociForAzure` uses `floci/floci-az:0.20.0`, binds no LocalStack activation token, generates a per-run, per-resource random Managed Identity header secret (never logged by this package; like every Aspire resource secret, it is included in the participating resources' environment snapshot where the Aspire dashboard masks environment values by default), and wires workloads referencing adopted Azure resources or the Floci emulator (`WithReference` / `"Reference"` relationship) with local Managed Identity (`/msi/token`), caller-scoped per-run CA trust, ambient `AZURE_*` masking, and the narrowed read-only identity sentinel. Azurite-only, wait-only (`WaitFor` without a reference), and unrelated workloads are untouched. A workload that consumes an Azure resource only through a deferred `WithEnvironment(ctx => ...)` or `WithArgs(ctx => ...)` callback is not wired automatically; call `WithReference(floci)` to opt in.
- **Host certificate trust behavior and limits on Floci Azure:** Supported Linux host workloads (`ProjectResource` and `ExecutableResource`, including `AddDotnetProject`) receive Floci's per-run CA through Aspire's `CertificateAuthorityCollection`. Attaching Floci's CA puts the workload under Aspire's certificate trust configuration: Aspire then sets `SSL_CERT_DIR` (and `SSL_CERT_FILE` under `Override`/`System`), replacing raw model environment values. On a machine with a trusted Aspire developer certificate, Aspire already does this without the package. To keep custom CA material, add it through `WithCertificateAuthorityCollection` or Aspire's certificate trust callback (`WithCertificateTrustConfiguration`), not through raw environment values:
  - Default `CertificateTrustScope.Append` preserves `SSL_CERT_FILE` and appends Floci's CA directory to ambient `SSL_CERT_DIR` or Linux system directories.
  - Explicit `CertificateTrustScope.Override` and `CertificateTrustScope.System` scopes are preserved and still include Floci's collection, replacing both `SSL_CERT_DIR` and `SSL_CERT_FILE`.
  - Explicit `CertificateTrustScope.None` stays `None` (never overridden), skips Floci's CA collection, and emits a startup warning that Floci's per-run CA will not be trusted by that workload.
  - On **Windows**, Aspire sets `CertificateTrustScope.None` for `.NET` projects, and this package skips OpenSSL trust injection for plain `AddExecutable("dotnet", ...)` workloads (Schannel). On **macOS**, this package skips `.NET` host processes (Apple Keychain/SecTrust). Unsupported non-`ProjectResource`/non-`ExecutableResource` host types are also skipped with a startup warning. Machine and user certificate stores are never modified.
  - Container workloads read the per-run CA bundle (`0755` directory, `0644` PEM file on Unix for non-root containers) via a read-only bind mount and `SSL_CERT_FILE`, logging a warning if an existing `SSL_CERT_FILE` is replaced.
  - Floci creates a new CA each time its container starts, and it loses its deployed resources. If you restart Floci, run the **Reprovision** command on the Azure resources in the dashboard, then restart the workloads so that they trust the new CA.
- `AddLocalStackForAzure` uses `localstack/localstack-azure:2026.12.0`, requires `LOCALSTACK_AUTH_TOKEN` (via `WithAuthToken(secretParameter)`, configuration, or non-blank container environment), masks inherited ambient `AZURE_*` keys on Azure-path host executables/projects, makes `DefaultAzureCredential` fail locally instead of using a real login, attaches the narrowed read-only identity sentinel (including rejecting a disallowed inherited `AZURE_TOKEN_CREDENTIALS` on host executables/projects unless shadowed by an explicit model key using platform key comparison), and wires Aspire's stock run-mode Azure provisioner onto the local ARM endpoint with in-memory deployment state and fail-closed target validation. A workload consuming an Azure resource only through a deferred callback is not wired automatically; call `WithReference(localStack)` to opt in. Read [what works on LocalStack Azure today](#what-works-on-localstack-azure-today) before you choose it. On `localstack/localstack-azure:2026.12.0`, `/msi/token` is not exposed, so adopted Storage child health checks replace `DefaultAzureCredential` with a non-fallback unhealthy diagnostic instead of attempting developer or public MSAL discovery.
- **Local Azure provisioning, compiler prerequisites, rejection, and health isolation:**
  - In run mode, an enabled Azure emulator reuses Aspire 17.0's stock Azure provisioner against the selected local emulator's HTTPS ARM endpoint, supplying local subscription/tenant/location defaults and a synthetic JWT credential (restricted to local ARM and `https://graph.windows.net/.default`) with zero Azure login or real-cloud access.
  - Local Azure deployment state (`Azure` and `Azure:Deployments:*`) is held strictly in memory for the run (`LocalDeploymentState`), so the developer's Aspire secrets file is never read or written for Azure deployments while parameter persistence stays intact. Each restart provisions fresh.
  - **Bicep compiler prerequisite:** Only when an adopted Bicep resource is deployed, the preflight checks for an executable standalone `bicep` on `PATH` first (on Unix, a `bicep` file without an execute bit is skipped), and falls back to `az` only when Azure CLI already has a usable local Bicep binary installed (never silently installing tools and never retrying a compilation error with the other compiler). The `az` check runs with `AZURE_BICEP_CHECK_VERSION=false` and inherits your proxy settings unchanged. Disabled and non-Bicep paths never invoke either tool.
  - **Validated outputs and rejection:** ARM deployment outputs are validated and translated before Aspire publishes `Outputs` or completes `ProvisioningTaskCompletionSource` (checking every string value, including strings nested inside object and array outputs, preserving non-address outputs typed, translating Floci Storage `*.core.windows.net` outputs to host-view `https://127.0.0.1:<port>/<account>` and container-view `https://<flociName>:10000/<account>`, and validating LocalStack dynamic-port authorities). Invalid outputs, unrecognized public hosts, lookalike suffixes, and unsafe redirects fail before any output is released. Any rejected deployment logs the resource, backend, and sanitized cause (never credentials, tokens, or raw provider error bodies), preserves outputs already published by earlier successful resources, sets exit code `1`, and stops the AppHost. Stopping the AppHost during an in-flight deployment ends the host without publishing outputs ([Upstream Watch](upstream-watch.md#live-stopping-the-apphost-does-not-cancel-aspires-in-flight-azure-deployment)).
  - **Adopted Storage child health checks:** Stock `AddBlobs`/`AddQueues` health checks on adopted accounts are replaced automatically (on Floci Azure, probing the adopted account over TLS with Floci's per-run Managed Identity token), while Azurite (`RunAsEmulator()`) and neighboring user health checks stay untouched.

### What works on LocalStack Azure today

These statements are for `localstack/localstack-azure:2026.12.0`.

- **Deployments reach the emulator.** It answers deployment requests only for the host and port it advertises. The package
  sets `LOCALSTACK_HOST` to `localhost.localstack.cloud:<host port>`. To use another value, call
  `WithEnvironment("LOCALSTACK_HOST", ...)` on the builder that `AddLocalStackForAzure` returns.
- **Storage accounts need the Docker socket.** The emulator starts one more container for each Storage account. Without
  the socket the deployment fails and the AppHost stops. The package does not mount the socket for you, because it
  gives the emulator full control over Docker on your machine:

  ```csharp
  builder.AddLocalStackForAzure()
      .WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
  ```

- **Applications cannot sign in yet.** The emulator has no managed identity endpoint, and the package offers no
  shared-key connection string for it. An unchanged `AddAzureBlobServiceClient("blobs")` therefore fails on its first
  request with `EnvironmentCredential authentication unavailable`. Use `AddFlociForAzure` when the application must
  read or write data.
- **A container gets the same storage address as a host process.** Only Floci Azure has an address rewrite for
  containers. Inside a container the LocalStack address points to the container itself, so the client cannot reach the
  emulator.
- **`WaitFor` on a Storage child never completes.** The health check of an `AddBlobs` or `AddQueues` resource always
  reports unhealthy on this backend.

The sign-in error is deliberate. On every workload that references an adopted Azure resource or the emulator and selects
no credential itself, the package sets `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential` and leaves that credential without
values. It also empties the `AZURE_*` identity keys that a container image can bring.
`DefaultAzureCredential` then fails inside the process. It does not start Azure CLI, Azure Developer CLI or PowerShell,
does not use a Visual Studio login, and does not ask the machine's managed identity endpoint for a token. If you set
the variable to `EnvironmentCredential` yourself, the workload is still rejected. `ManagedIdentityCredential` is rejected
too, unless the workload also sets both `IDENTITY_ENDPOINT` and `IDENTITY_HEADER`. With only one of them, the client
still asks the machine for its real identity. If your workload has its own local identity endpoint, set
`AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential` next to these two settings.

This needs `Azure.Identity` 1.15 or later; older versions do not know this value. It does not cover code that creates
one specific credential itself, such as `new AzureCliCredential()`.

### What the Azure identity sentinel can read

The sentinel checks a workload's settings when Aspire collects them. It stops the workload when it finds a public Azure
address in `ConnectionStrings__*`, `Aspire__Azure__*` or `IDENTITY_ENDPOINT`. A public address under any other key is not
found.

It knows the public addresses of Storage, Service Bus, Key Vault, App Configuration, Cosmos DB, Azure Resource Manager
and the Microsoft sign-in services in the public Azure cloud. Addresses of other services, such as Azure SQL or Azure
OpenAI, and of the national clouds are not checked. It finds them as a URL, as a host name, and in every part of a
connection string, such as `EndpointSuffix=core.windows.net`. It also knows the metadata address that gives an Azure
machine its real identity. A Storage connection string with an account name and no endpoint is rejected too, because
the client then uses `core.windows.net`. When a connection string has an endpoint for only one Storage service, such as
queues, a client for another service still uses the public address. The sentinel does not find this case.

It reads plain strings, `Uri` values, parameters and connection strings whose value is already known, and the fixed text
of a `ReferenceExpression`.

It never waits for a value. A deployment output, an endpoint, a parameter that you still have to enter, a conditional
expression and any other value that Aspire computes later are not checked. Deployment outputs are validated separately,
before Aspire publishes them.

A credential setting is stricter. `AZURE_TOKEN_CREDENTIALS` must be a plain string. A parameter or an expression in
`AZURE_CLIENT_SECRET` or another `AZURE_*` identity key is rejected like a plain value. On Floci Azure the package
replaces or removes these settings itself.

See [Hosting Model — Azure model classification, caller isolation, and provisioner reuse](architecture/hosting-model.md#azure-model-classification-caller-isolation-and-provisioner-reuse) for the wired mechanics and [Upstream Watch](upstream-watch.md#live-aspires-azure-arm-client-options-are-internal-to-defaultarmclientprovider) for the pinned ARM client seam.

## Startup Initialization

17.0 ships no package seed API or seed resource. Use Aspire's own mechanisms to create emulator-only resources at startup (for example, verifying an SES v1 email identity at startup). See the [startup-init playground](../playground/startup-init/) for a working example of both routes.

### Route 1: Emulator Ready-Stage Init Scripts

Mount executable shell scripts (with LF line endings) into `/etc/localstack/init/ready.d` using Aspire's native `WithBindMount` or `WithContainerFiles` on `IResourceBuilder<LocalStackResource>`:

```csharp
var localStack = builder.AddLocalStack("localstack")
    .WithContainerFiles("/etc/localstack/init/ready.d",
    [
        new ContainerFile
        {
            Name = "01-verify-email.sh",
            Contents = "#!/bin/sh\nset -eu\nawslocal --region us-west-2 ses verify-email-identity --email-address no-reply@example.com\n",
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                   UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                   UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
        },
    ]);
```

With `WithBindMount`, ensure the host script file already carries executable permissions (`chmod +x` on Linux and macOS).

`WaitFor(localstack)` waits for the ready stage to complete successfully. The health check also requires `/_localstack/init/ready` to report `completed: true` and every script to report `SUCCESSFUL`. An empty script list is valid ([`CheckHealthAsync_Returns_Healthy_When_Ready_Stage_Scripts_List_Is_Empty`](../tests/Aspire.Hosting.LocalStack.Unit.Tests/LocalStack/LocalStackHealthCheckTests.cs)). A failed ready-stage script keeps the resource unhealthy and appears by name in the dashboard's health check details.

On `localstack/localstack:4.14.0`, `/_localstack/health` can return HTTP `200` while scripts are still running or after a script fails. The [startup script tests](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitScriptTests.cs) capture the evidence from `/_localstack/init/ready`: a successful dependent sees `completed: true` and `01-verify-email.sh` as `SUCCESSFUL` at startup and reads back the verified email identity. With `02-fail.sh` in `ERROR`, the endpoint still reports `completed: true`, but the dashboard names the failing script and the dependent stays waiting.

### Route 2: User-Owned One-Shot Workload

Declare a one-shot .NET project or container seeder and order consumers with `WaitForCompletion(seeder)`:

```csharp
if (localStack.Resource.IsEnabled && builder.ExecutionContext.IsRunMode)
{
    var seeder = builder.AddDotnetProject("ses-seeder", "../LocalStack.StartupInit.Seeder/LocalStack.StartupInit.Seeder.csproj")
        .WithArgs("no-reply@example.com")
        .WaitFor(localStack);

    builder.AddDotnetProject("ses-consumer", "../LocalStack.StartupInit.Seeder/LocalStack.StartupInit.Seeder.csproj")
        .WithArgs("--check", "no-reply@example.com")
        .WaitForCompletion(seeder);
}
```

- A .NET project seeder is auto-wired as a host process with no `WithReference(localStack)` or manual environment settings; `.WaitFor(localStack)` only waits for the emulator to become healthy.
- A prebuilt container seeder needs an auto-wiring signal such as `.WithReference(localStack)`.
- Consumers using `WaitForCompletion(seeder)` start only after exit code `0`. A non-zero exit leaves them in `FailedToStart` with logs naming the seeder and its exit code. Unrelated workloads do not wait.
- On AppHost restart with a fresh session emulator, the seeder runs again against the new container.

Verified by [`Seeder_Completes_Before_Its_Consumers`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupSeederTests.cs).

### Guarding Seeders When Emulation Is Off or Publishing

Without a guard, a seeder declared when `Aspire:Hosting:LocalStack:Enabled=false` receives ordinary AWS configuration and would target the real AWS account. Wrap seeder declarations with `if (localStack.Resource.IsEnabled)` to keep them out of the model when disabled.

Because `localStack.Resource.IsEnabled` stays `true` in publish mode when `Enabled` is `true` (the default), also check `builder.ExecutionContext.IsRunMode` or call `.ExcludeFromManifest()` on the seeder so it never enters the published manifest.

Verified by [`Unguarded_Seeder_With_Emulator_Disabled_Receives_Ordinary_Configuration_And_Hits_Recording_Boundary`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitDisabledTests.cs), [`Guarded_Seeder_Is_Absent_From_Model_When_Disabled`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitDisabledTests.cs), and [`Guarded_Seeder_Is_Absent_From_Published_Manifest`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitDisabledTests.cs).

### AppHost `OnResourceReady` Callback Gap

On [`LocalStackResource`](../src/Aspire.Hosting.LocalStack/LocalStackResource.cs), `IsEnabled` and `PrimaryEndpoint` are public, while resolved region and credentials (`AccessKeyId`, `SecretAccessKey`, `SessionToken`) stay behind the internal `Identity` property. An AppHost `OnResourceReady` callback cannot sign an AWS request using the resolved emulator identity through public API alone without duplicating configured values (and cannot read the `.WithReference(awsConfig)` region fallback). No new API is added for this route in 17.0; use Route 1 or Route 2 above. See the [upgrade guide](UPGRADING.md#startup-initialization-callbacks) for a before/after example.

### Floci AWS

No test runs these routes on Floci AWS yet. The [feature table](feature-table.md) shows what is proven.

## Troubleshooting

### Environment Variable Conflicts

If startup reports an environment variable conflict:

```text
InvalidOperationException: Cannot set 'SERVICES' when using WithEagerServices. This environment variable is managed automatically.
```

The message names `SERVICES` or `EAGER_SERVICE_LOADING`, whichever was set with
`WithEnvironment`.

**Solution:** Pass `AwsEmulatorService` values to `WithEagerServices` instead of setting those variables:

```csharp
localStack.WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3);
```

### A Workload Fails With a Connection Style Conflict

If a workload reaches `FailedToStart` with a message such as:

```text
Resource 'worker' sets 'AWS_ACCESS_KEY_ID', which holds a credential that differs from the emulator's identity.
Resource 'worker' sets 'AWS_ENDPOINT_URL', which points at an endpoint other than the emulator.
```

remove the setting from the workload, or select `Contained` with
`WithAwsConnectionStyle(AwsConnectionStyle.Contained)`. See
[conflicting settings](#conflicting-settings-stop-the-workload).

### The Identity Sentinel Rejects AWS Settings

The environment-setting cases below leave the workload in `FailedToStart` when
detected during resource startup. An [early environment gather](#what-the-guarantee-covers)
throws instead and can abort AppHost startup.

- **A container outside auto-wiring sets a credential or profile key.**
  Remove the key. If the container uses AWS
  locally, also select `WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)` or
  reference the emulator with `WithReference(localStack)` so it receives the
  emulator's settings.
- **A container outside auto-wiring mounts a `.aws` path.** AppHost startup
  fails. Remove the mount and use a connection style or emulator reference if
  the container needs emulator credentials.
- **A workload sets an endpoint on a real AWS host.** Remove the setting so its
  connection style can supply the endpoint, or point the service at a local
  endpoint. To run against real AWS, disable the emulator for the AppHost.
- **A host process inherits a real AWS endpoint.** Unset the named key in the
  AppHost environment or set the key in the AppHost model.

### Container Health Checks Fail

If health checks fail after container starts:

1. **Enable verbose logging:**

   ```csharp
   localStack.WithEnvironment("DEBUG", "1").WithLogLevel(LogLevel.Debug);
   ```

2. **Check Aspire Dashboard:** Health check details name failing services and ready-stage scripts.

3. **Review `WithEagerServices`:** The check requires every requested service to report `running`. Backend-enabled services can also include dependencies; this is not an exact cross-image allow-list. Correct the required list to match the workload rather than hiding a service failure merely to obtain a green check.

4. **Inspect `/_localstack/init/ready`:** Even without eager services, `WaitFor(localstack)` waits for init completion and successful scripts. Check `completed` and each script's state; see [Startup Initialization](#startup-initialization).

### Data Not Persisting

If you expect data to persist between runs:

1. **Check container lifetime:** Ensure `ContainerLifetime.Persistent` is set
2. **Enable persistence:** See [LocalStack Persistence documentation](https://docs.localstack.cloud/aws/capabilities/state-management/persistence/)

   ```csharp
   localStack.WithEnvironment("PERSISTENCE", "1");
   ```

## Best Practices

1. **Use Session lifetime in CI/CD** - Ensures clean state for each test run
2. **Eagerly load services in CI** - Eliminates cold-start variability in automated tests
3. **Keep logging minimal in CI** - Use `LogLevel.Error` for cleaner output
4. **Use Persistent lifetime for development** - Faster iteration with container reuse
5. **Start with lazy loading** - Only use eager loading when you have a specific need
6. **Choose eager services deliberately** - Requested services add preload work and health requirements; backend dependencies and strict-loading policy govern the final enabled set
7. **Document your configuration** - Add comments explaining configuration choices

## Related Documentation

- [README](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/blob/master/README.md) - Getting started guide
- [LocalStack Configuration](https://docs.localstack.cloud/aws/capabilities/config/configuration/) - Official LocalStack configuration reference
- [LocalStack Persistence](https://docs.localstack.cloud/aws/capabilities/state-management/persistence/) - Data persistence options
- [LocalStack.NET Client](https://github.com/localstack-dotnet/localstack-dotnet-client) - Client-side configuration
