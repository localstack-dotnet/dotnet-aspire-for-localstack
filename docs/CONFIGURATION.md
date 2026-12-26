# LocalStack Configuration Guide

Date: 2026-12-25

This guide is for the package `LocalStack.Aspire.Hosting`. It adds an AWS emulator, LocalStack or Floci, to an Aspire AppHost and points the AWS resources and
[every program that could reach AWS](#what-auto-wiring-covers) at it. The [Azure package](#azure-emulators-preview) has a section of its own.

Some words that come up often:

- **LocalStack.Client** is our .NET library for apps that talk to LocalStack. You do not need it: an app that uses only the AWS SDK works too.
- **A workload** is a project, a program or a container that the AppHost starts.
- **An AWS local tool** is AWS's own Lambda test tool or API Gateway emulator, which `Aspire.Hosting.AWS` starts on your machine.
- **`awsConfig`** in the examples is `var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.EUWest1);`.

The 13.x versions get no updates any more. The [upgrade guide](UPGRADING.md) shows how to move.

## Quick Reference

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `WithEagerServices` | `AwsEmulatorService[]` | None | [Services](#service-loading-strategy) that have to run before the emulator is healthy |
| `WithLifetime` | `ContainerLifetime` | `Session` | Keep the container [between runs](#container-lifetime) |
| `WithEndpoint("http", …)` | Endpoint options | See [port configuration](#port-configuration) | Host port mapping |
| `WithAuthToken` | Secret parameter | `LOCALSTACK_AUTH_TOKEN` | The [activation token](#where-to-put-the-activation-token) |
| `WithImage`, `WithImageRegistry`, `WithImageTag` | Image, registry, tag | A fixed version | Use [another image](#runtime-selection-and-container-activation) |
| `WithDockerSocket` | — | Not mounted | Mount the [Docker socket](#docker-socket-access) for Lambda functions inside LocalStack |
| `WithLogLevel` | `LogLevel` | `Error` | LocalStack [`LS_LOG` level](#logging) |
| `WithEnvironment` | Name and value | — | Any [other setting](#other-settings-of-the-emulator) of the emulator |
| `WithAwsConnectionStyle` (on a workload) | `AwsConnectionStyle` | By workload type | Select the workload's [connection style](#connection-styles) |

## Host Configuration

Host-level LocalStack settings control whether the LocalStack resource is created and how it authenticates. These use the canonical `Aspire:Hosting:LocalStack` configuration section.

`AddLocalStack` is **enabled by default** and always returns a builder. Set
`Aspire:Hosting:LocalStack:Enabled=false` or call `options.WithEnabled(false)` to turn
it off. The returned resource then has `IsEnabled == false` and is not added to
the model. No container or health check is registered, nothing is auto-wired, and
`WithReference(localStack)` does nothing. **Your programs and AWS resources then use real
AWS,** with the profile and the keys that they find.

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

`AddFlociForAws` declares the Floci AWS emulator. It is enabled by default, always returns a builder, and gives your apps the same settings as
`AddLocalStack`. It needs no activation token.

```csharp
var floci = builder.AddFlociForAws("floci", options => options
        .WithRegion("eu-west-1")
        .WithCredentials("accessKey", "secretKey"))
    .WithReference(awsConfig);
```

The configuration section is `Aspire:Hosting:Floci:Aws`, with the same names as for LocalStack. `Enabled=false` turns the emulator off: there is no
container, and a reference to it does nothing. It does not switch over to an enabled LocalStack. The region comes from the options first, then from
`WithReference(awsConfig)`, then it is `us-east-1`.

Aspire's own container methods, such as `WithImageTag`, `WithLifetime` and `WithEnvironment`, work as usual. In addition:

| Method | What it does on Floci |
| --- | --- |
| `WithDataVolume()` | [Keeps data](#keeping-data-between-runs) when the container is replaced. |
| `WithEagerServices(...)` | Makes the emulator healthy only when these services run. See [service loading](#service-loading-strategy). |
| `WithDockerSocket()` | Mounts the Docker socket and changes nothing else. If the socket needs root, add `WithEnvironment("FLOCI_RUN_AS_ROOT", "true")`. |
| `WithLogLevel(...)` | Sets Floci's [log level](#logging). |

Floci puts one address into every URL that it returns. See [advertised addresses](#advertised-addresses) when a container has to follow such a URL.

## AppHosts in TypeScript and Go

Add the package to `aspire.config.json`, next to the `sdk` entry, and run `aspire restore`. `aspire add` does not find it:

```json
"packages": {
  "LocalStack.Aspire.Hosting": "17.0.0"
}
```

The options and methods are the same as in C#. In TypeScript:

```typescript
const emulator = await builder.addFlociForAws('emulator', { region: 'eu-central-1' });
await builder.addExecutable('app', 'node', './app', ['main.js']).withReference(emulator);
```

In Go:

```go
options := &aspire.FlociAwsOptions{Region: aspire.StringPtr("eu-central-1")}
emulator := builder.AddFlociForAws("emulator", aspire.AddFlociForAwsOptionsValue(options))
builder.AddExecutable("app", "node", "./app", []string{"main.js"}).WithReference(emulator)
```

`addLocalStack` and `AddLocalStack` do the same for LocalStack. Two complete AppHosts, which CI runs, are in
[`tests/compatibility/AppHosts`](../tests/compatibility/AppHosts/).

The [Azure package](#azure-emulators-preview) works the same way. Add `LocalStack.Aspire.Hosting.Azure` and the packages of your Azure services, such as `Aspire.Hosting.Azure.Storage`:

```typescript
const azure = await builder.addFlociForAzure('azure');
const blobs = await builder.addAzureStorage('storage').addBlobs('blobs');
await builder.addExecutable('app', 'node', './app', ['main.js']).withReference(blobs).withReference(azure);
```

LocalStack Azure needs its token as a secret parameter: `addLocalStackForAzure('azure').withAuthToken(token)`, with
`const token = await builder.addParameter('token', { secret: true })`.

### A CloudFormation template in TypeScript or Go

`Aspire.Hosting.AWS` has its CloudFormation methods for C# only. This package adds them for both languages, under names of its own:

```typescript
const stack = await builder
    .addCloudFormationTemplate('stack', 'queue.yaml', { stackName: 'orders' })
    .withTemplateParameter('QueueName', 'orders');
await builder.addExecutable('app', 'node', './app', ['main.js'])
    .withStackOutputs(stack)                        // every output, such as AWS__Resources__QueueName
    .withStackOutput('QUEUE', stack, 'QueueName');  // one output in a variable of your choice
```

| TypeScript | Go | C# |
| --- | --- | --- |
| `addCloudFormationTemplate` | `AddCloudFormationTemplate` | `AddAWSCloudFormationTemplate` |
| `withTemplateParameter` | `WithTemplateParameter` | `WithParameter` |
| `withStackOutputs` | `WithStackOutputs` | `WithReference(stack)` |
| `withStackOutput` | `WithStackOutput` | `WithEnvironment(name, stack.GetOutput(...))` |

- **The path** of the template starts at the folder of the AppHost.
- **With the emulator off,** AWS's package deploys the stack with the AWS profile and region of the shell that starts the AppHost, such as `AWS_PROFILE` and `AWS_REGION`.
- **A CDK stack** has no method in these languages. A stack without files can take this way: run `cdk synth` and add the template that it writes. Its synthesizer needs
  `new DefaultStackSynthesizer({ generateBootstrapVersionRule: false })`. With the rule, the template asks for a CDK bootstrap, which the emulator does not have, and the stack fails.

## Supported Combinations

The package checks the combination of emulators before it starts anything. It does not check when you publish. It knows its own two
AWS emulators, LocalStack (`AddLocalStack`) and Floci (`AddFlociForAws`), and `AddFlociAws` of `CommunityToolkit.Aspire.Hosting.Floci`. It does not
detect other emulators.

| Run-mode composition | Result |
| --- | --- |
| One enabled AWS cloud emulator | Allowed. The emulator [auto-wires](#what-auto-wiring-covers) the AWS resources. |
| One enabled AWS cloud emulator and AWS local tools, such as Lambda tooling | Allowed. |
| One enabled AWS cloud emulator and other disabled declarations | Allowed. The enabled emulator remains in use. |
| Two or more enabled AWS cloud emulators | Rejected before startup. |
| One enabled AWS cloud emulator and the CommunityToolkit Floci AWS emulator (`AddFlociAws`) | Rejected before startup. The error names both resources; use one AWS emulator per AppHost. The toolkit's Floci Azure and GCP emulators are not AWS emulators and are allowed. |
| One enabled AWS cloud emulator and DynamoDB Local | Rejected before startup. The LocalStack.Client connection style cannot send just DynamoDB to another endpoint, and tables declared in a CloudFormation or CDK stack exist only in the cloud emulator. |
| One enabled AWS cloud emulator and concurrent hosted-service startup (`HostOptions.ServicesStartConcurrently = true`, in code or configuration) | Rejected before any hosted service starts. The last check of the package has to finish before Aspire starts the first container. |
| Only disabled emulator declarations, with or without DynamoDB Local | Allowed. There is no emulator container or LocalStack auto-wire. AWS resources use their configured AWS account; DynamoDB Local keeps its own explicit references. |

A wait for a disabled emulator is dropped at the start, so that your apps do not wait forever. Other waits stay. The log of the AppHost has one entry that
names every disabled emulator with the setting that disables it, the dropped waits, and the emulator that is still in use, if there is one.

## What Auto-Wiring Covers

In run mode, an enabled emulator auto-wires these resources, whichever order
they are declared in. No call on the resource is needed:

| Resource | What the package does |
| --- | --- |
| CloudFormation template (`AddAWSCloudFormationTemplate`) | Waits for the emulator, and provisions through a CloudFormation client whose service URL is the emulator's host endpoint, signed for the emulator region with its credentials. |
| Imported CloudFormation stack (`AddAWSCloudFormationStack`) | The same client; the stack is read, not changed. |
| CDK stack (`AddAWSCDKStack`) | The same client, a profileless AWS SDK configuration pinned to the emulator region, and the CDK bootstrap stack described below. |
| Lambda SQS and DynamoDB Streams event-source pollers | Wait for the emulator and receive `AWS_ENDPOINT_URL` (plus the DynamoDB and DynamoDB Streams service endpoints for the Streams poller), `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_SESSION_TOKEN`, `AWS_REGION` and `AWS_DEFAULT_REGION` for the emulator, and `AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=false`. |
| Every project and executable, Lambda function projects included, and containers with a signal | One [connection style](#connection-styles) each, chosen by [reach](#auto-wire-by-reach). |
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

With an enabled emulator and an `AddAWSCDKStack`, the package adds one CloudFormation template named `CDKBootstrap`, and every CDK stack waits for
it. Do not use this name for a stack of your own. When you publish, nothing is added.

If the bootstrap fails, the CDK stacks stop waiting and fail too. It runs once per start of the AppHost; a restart of the emulator alone does not
repeat it.

When the emulator's container [stays between two runs](#keeping-data-between-runs), its bootstrap stays too. It is reused while the template is the
same, updated when a new package version brings another template, and created again when it had failed. If the last run ended in the middle of it, the
start can fail with a message about an invalid state. Remove the emulator's container then, so that it starts empty.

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
version that is already installed stays, so the same AppHost can work on one machine and fail on another.

When the installed version is too old for an event source, the package writes a warning to the log of the event source and to the
log of the AppHost. It names the event source, the version and the line above. Besides that you see:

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
Until it does, upload them yourself between two stacks. You need the AWS CLI on your machine and a `function.zip` that you have built. The first stack owns the bucket, the AWS CLI uploads the file, and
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
| `AWS_REGION`, `AWS_DEFAULT_REGION`, `AWS__Region` | the emulator region | the emulator region | the same, but not written when the workload [names AWS files itself](#your-own-aws-profiles) | the emulator region |
| `AWS_EC2_METADATA_DISABLED` | `true` | `true` | `true` | `true` |
| `AWS_CONFIG_FILE`, `AWS_SHARED_CREDENTIALS_FILE`, `AWS_PROFILE`, `AWS_DEFAULT_PROFILE` | on a host process, [files of the emulator and their only profile](#your-own-aws-profiles) | the same | the same, unless the workload names files itself | the same |
| `AWS__Profile`, `AWS__AWSProfileName` | no profile is selected | the same | the same | the same |

Every region setting the package writes, `AWS_REGION`, `AWS_DEFAULT_REGION`, `AWS__Region` and
`LocalStack__Session__RegionName`, has the same value: the emulator region. `boto3` reads only `AWS_DEFAULT_REGION`. The
two styles that write `AWS_ENDPOINT_URL`, `LocalStackClient` and `AwsSdk`, always
write `AWS_REGION` next to it. With an explicit endpoint the AWS SDK for .NET
takes the S3 bucket location from `AWS_REGION` or the profile, not from the
client, so a missing `AWS_REGION` would let an ambient region decide where
buckets are created. The endpoint value is never empty.

`AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true` makes AWS SDKs ignore `AWS_ENDPOINT_URL` and call real AWS. The package therefore writes `false`, also over
a value from your shell or from an AWS profile. The same holds for `AWS__IgnoreConfiguredEndpointUrls`, which .NET clients read through `GetAWSOptions`. Only a
`Contained` workload and an AWS local tool keep the value that you set on them.

The package never writes `LocalStack__Config__UseLegacyPorts`; LocalStack.Client
uses its own default, and `LocalStack__Config__EdgePort` has the port of the emulator.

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
  This includes a terminal that you open in the dashboard: the AWS CLI (version 2) in it uses the emulator.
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

**You cannot switch this off for one program and leave it with your real AWS identity.** To keep a program away from both the emulator and real AWS, select
[`Contained`](#selecting-a-style). To work with real AWS, turn the emulator off.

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

The error names the resource and the setting, never the value.

- **A key:** remove it. No connection style keeps keys of the workload.
- **An endpoint:** remove it, or call `WithAwsConnectionStyle(AwsConnectionStyle.Contained)`. The workload then keeps its endpoint and gets no address of the
  emulator. An AWS local tool has no connection style, so there you can only remove the setting.

These settings are no conflict:

- on `AwsSdk`, an `AWS_ENDPOINT_URL` that is the emulator's own address;
- on `AwsSdk` and `Contained`, an `AWS_ENDPOINT_URL_<service>` that points elsewhere, for example at a MinIO container;
- on `LocalStackClient`, an `AWS_ENDPOINT_URL_<service>` that names the emulator.

An empty `AWS_ENDPOINT_URL` is a conflict too; only `Contained` accepts it. For a program on Windows, the spelling in upper or lower case does not matter.

Call `WithEnvironment` while you build the AppHost. A value that an event handler adds after the package has wired the workload is not checked, and it
can overwrite the settings of the package.

### AWS SDK style notes

These apply to plain AWS SDK code in a workload that receives `AWS_ENDPOINT_URL`:
every `AwsSdk` workload, and a .NET project on the `LocalStackClient` style.

- **Signing.** `AWSSDK.Core` decides for which region a request to an emulator is signed. Use 4.0.100.5 or later:

  | `AWSSDK.Core` | Signs for |
  | --- | --- |
  | up to 4.0.9.3 | `us-east-1` |
  | 4.0.9.4 to 4.0.9.6 | the right region |
  | 4.0.9.7 to 4.0.100.4 | `us-east-1` |
  | 4.0.100.5 and later | the right region, when `AWS_REGION` or a profile names it |

  With an older version, set `AuthenticationRegion` in the client configuration. LocalStack.Client in its default mode is not affected.
- **Do not set `RegionEndpoint` and `ServiceURL` on one client.** The one that is set last clears the other. An app that the package wires still reaches the emulator, through
  `AWS_ENDPOINT_URL`. **A client of your own in the AppHost or in a test does not have that variable: with `RegionEndpoint` after `ServiceURL`, it calls real AWS.** Use
  `AuthenticationRegion` for the region.
- **S3 addressing.** An emulator endpoint has no per-bucket host names. Set
  `ForcePathStyle = true` on S3 clients.
- **Libraries with an S3 client of their own.** They may not read `AWS_ENDPOINT_URL` everywhere. `pyarrow` reads it for
  `s3://` paths, but `S3FileSystem()` does not: it takes the emulator's keys and calls real AWS. Give it the address in
  code, for example `S3FileSystem(endpoint_override=os.environ.get("AWS_ENDPOINT_URL"))`.
- **Service-specific endpoints.** The package relies on the global
  `AWS_ENDPOINT_URL`. The only service-specific keys it writes are
  `AWS_ENDPOINT_URL_DYNAMODB` and `AWS_ENDPOINT_URL_DYNAMODB_STREAMS`, for the
  DynamoDB Streams poller, next to the global key. On a machine with Turkish settings, `AWSSDK.Core`
  before 4.1.1.3 does not find a key with an `i` in the service name, such as `AWS_ENDPOINT_URL_KINESIS`, and says nothing.

### Your own AWS profiles

A program that the AppHost starts on your machine does not see the profiles in your `~/.aws` folder while an emulator is on. It gets two small files in their
place, with one profile named `default` that holds the region and the keys of the emulator:

| Setting | Value |
| --- | --- |
| `AWS_CONFIG_FILE`, `AWS_SHARED_CREDENTIALS_FILE` | the two files of the emulator |
| `AWS_PROFILE`, `AWS_DEFAULT_PROFILE` | `default`, also when your shell or the AppHost selects another profile |

This holds for .NET projects, programs in any other language, AWS's local tools and the event source pollers. Your own files stay as they are. With the
emulator off, and when you publish, none of this is written and your profiles work as usual.

What you may notice:

- **A program that names a profile of yours stops.** This can be a name in the code, `--profile` in a command, or a `.env` file whose loader overwrites existing
  variables. The message says that the profile was not found. Before, the program took your real keys.
- **Other settings in your `~/.aws/config` do not count,** for example retries, the output format or S3 options. Put them in the environment or in the code.
- **The AppHost does not ask real AWS who you are.** The check of your profiles that AWS's package makes is answered on your machine, also for a profile that you select with `WithProfile`
  and after `WithSdkValidation(true)`. Its log line names the account of the emulator: `Default AWS SDK config validated for account: 000000000000`. A call of `GetCallerIdentity` in the
  AppHost's own code gets the same answer, unless the client is created with credentials or an address, in its constructor or its configuration. Other calls are not answered this way.
- **The JavaScript SDK warns** that it found a profile and keys together. Both are the emulator's.
- **You name one of the two files on the resource:** the program does not start, and the message names the setting. The next example shows the exception.

**A program that needs a real account on purpose,** beside the emulator, gets your files from you. It needs the
[`Contained` style](#selecting-a-style), which writes no address of the emulator, and it has to name its profile:

```csharp
var aws = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws");
builder.AddExecutable("upload", "aws", ".", "s3", "cp", "report.csv", "s3://my-real-bucket/", "--profile", "dev")
    .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
    .WithEnvironment("AWS_CONFIG_FILE", Path.Combine(aws, "config"))
    .WithEnvironment("AWS_SHARED_CREDENTIALS_FILE", Path.Combine(aws, "credentials"));
```

- **The region is yours too.** The package writes no region for this program. It takes the one that you set on it or that your shell has, and otherwise the one of the profile.
- **Name the profile in the program,** with `--profile`, in the code, or in Terraform's provider. `AWS_PROFILE` is not enough: the program also has the keys of the emulator, and they win over it.
  Real AWS refuses these keys, so a forgotten profile changes nothing there.

Details:

- The files are in Aspire's folder for generated files: `obj/.aspire` of a C# AppHost, and `.aspire` beside an AppHost in another language. Only you can read
  them. When a program changes one, the package restores it at the next start.
- The package empties `AWS__Profile` and every present spelling of `AWS:Profile` and `AWS:AWSProfileName`, which .NET reads as configuration.
- Containers see neither your shell nor your `~/.aws`. The package only removes a profile that the AppHost sets on them.
- A poller does not get the profile or region of its Lambda function's AWS SDK configuration.
- **On Windows,** .NET code that names a profile can still find one that the AWS Toolkit has stored. The SDK looks into that store first, and no setting moves it.

### What the guarantee covers

With an enabled emulator in run mode, every auto-wired workload gets the emulator's identity. The package also looks for settings that would still lead
to real AWS. When it finds one, the workload does not start: it ends in `FailedToStart`, and the message names the setting.

| Where | What is rejected |
| --- | --- |
| A container that is not auto-wired | `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_SESSION_TOKEN`, `AWS_PROFILE`, `AWS__Profile` and `AWS__AWSProfileName`, even with an empty value. Also a mounted `.aws` folder and a volume named `.aws`: these stop the AppHost. |
| Every workload | An address of real AWS (`amazonaws.com`, `amazonaws.com.cn`, `api.aws`) in `AWS_ENDPOINT_URL`, `AWS_ENDPOINT_URL_<SERVICE>` or `AWS__ServiceURL`. |
| A program on your machine | The same addresses, when it would inherit them from the shell of the AppHost. Unset the variable there. |

`AWS__ServiceURL` is the address that `GetAWSOptions` gives a .NET client, and it wins over `AWS_ENDPOINT_URL`. The package leaves it alone when it is
not an address of real AWS.

If you cannot unset a variable in the shell, overwrite it for the workload:

- **`AWS_ENDPOINT_URL_<SERVICE>`:** give it the emulator's address, for example `WithEnvironment("AWS_ENDPOINT_URL_SQS", localStack.GetEndpoint("http"))`. Do not
  set it to an empty value: the .NET SDK then throws an `ArgumentNullException` before its first request.
- **`AWS__ServiceURL`:** `WithEnvironment("AWS__ServiceURL", "")` clears it.

This does not help a project from `AddDotnetProject` when the shell holds an address of real AWS. Aspire builds the project in a process of its own, which
inherits the variable and is rejected as `__dotnet-project-build`. Unset the variable there.

The package cannot see everything. These stay your responsibility:

- **the AWS CLI in version 1.** For `sqs`, and in some regions for `emr`, `rds`, `docdb`, `neptune` and `health`, it
  [ignores `AWS_ENDPOINT_URL`](upstream-watch.md#live-aws-cli-version-1-ignores-the-endpoint-for-some-services) and calls real AWS, which refuses the emulator's keys, for SQS with `InvalidClientTokenId`. Use version 2, or add `--endpoint-url "$AWS_ENDPOINT_URL"` to the command;
- a value that is known only later, such as a parameter or an endpoint reference;
- a setting that an event handler adds after the package has wired the workload;
- keys in the code or in a container image, and a program that opens `~/.aws` itself;
- arguments for the container runtime;
- a variable of the AppHost's own process that changes after the start.

An event handler for `BeforeStartEvent` that evaluates the environment of a workload itself is a special case. The error then appears in your handler
and can stop the AppHost. When it runs before the package has wired the workload, there is no check at all, and
[settings can get lost](upstream-watch.md#live-appending-an-environment-callback-after-a-gather-can-drop-settings).

## Runtime Selection and Container Activation

`AddLocalStack` starts a fixed version of `localstack/localstack`. This image needs an [activation token](#where-to-put-the-activation-token).
`WithLegacyRuntime()` selects an older version that works without one. It does not have every newer feature or fix.

```csharp
var localStack = builder.AddLocalStack().WithLegacyRuntime();
```

Both versions are in [the image tag declarations](../src/Aspire.Hosting.LocalStack/LocalStack/LocalStackContainerImageTags.cs). They change with the
package, never by themselves.

To use another image, call Aspire's `WithImageTag(tag)`, `WithImage(image, tag)`, `WithImageRegistry(registry)` or `WithImageSHA256(digest)`:

- Call `WithLegacyRuntime()` before them, not after.
- Always give `WithImage` a tag. Without one, Aspire takes `latest`.
- The package does not check whether your image needs a token. Every LocalStack image from `2026.03.0` on does, `latest` included.

The package never switches to another image by itself, and never to real AWS.

### Where to put the activation token

You get the token in the [LocalStack Web App](https://app.localstack.cloud/workspace/auth-tokens). Put it in one of these places. The first one that
exists wins:

1. **A secret parameter:**

   ```csharp
   var activation = builder.AddParameter("localstack-activation", secret: true);
   var localStack = builder.AddLocalStack().WithAuthToken(activation);
   ```

   The parameter has to be secret. If it has no value, the package does not look in the other places.

2. **`LOCALSTACK_AUTH_TOKEN` in the configuration of the AppHost.** The user secrets are the best place. An environment variable works too, but then every
   program that the AppHost starts inherits the token. The package makes a secret parameter named `<emulator name>-auth-token` from it. If your AppHost has a resource with that name already, the start fails; use
   `WithAuthToken` then.
3. **`WithEnvironment("LOCALSTACK_AUTH_TOKEN", ...)` on the emulator.** It counts only when the first two are missing. Otherwise the package
   replaces it and writes a warning to the emulator's log at each start.

Set the token while you build the AppHost. A handler of an Aspire event can be too late.

**Without a token,** the package does not create the container. The emulator ends in `FailedToStart`, and its log in the dashboard names `LOCALSTACK_AUTH_TOKEN` and
lists your options. The AppHost keeps running. An empty value counts as missing. The package does not test the token itself; LocalStack does that when
the container starts.

The legacy image and your own images start without a token, and they get one when you set it. A disabled emulator and publishing need none.

The token only activates LocalStack. It is no AWS key, and the package does not pass it to your apps. Never commit it. The dashboard hides it, but
everybody who can inspect the container can read it.

## Service Loading Strategy

LocalStack starts a service when the first request for it arrives. The container is ready soon, and the first request takes longer. In tests and CI,
`WithEagerServices` is often better: the emulator loads the services at the start and is healthy only when each of them reports `running`.

```csharp
builder.AddLocalStack().WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3);
```

[`AwsEmulatorService`](../src/Aspire.Hosting.LocalStack/AwsEmulatorService.g.cs) has all values. A second call replaces the first list. A call without
services changes nothing.

- **It needs the official image in a version that the package knows.** With a mirror, a digest, another tag or your own image, the start fails. Without
  `WithEagerServices`, all of these work.
- **A service that this version does not have is refused before the start,** for example `ApiGatewayV2` on the legacy image. On Floci this also
  holds for `Sts`, `Signin` and `Ec2InstanceConnect`: they work, but Floci does not report their state.
- **On LocalStack, name every service that you use. The others are switched off,** except what a named one needs itself. A CloudFormation stack needs
  `CloudFormation` in the list, and the services of its resources too. A CDK stack also needs `S3`, `Iam`, `Kms` and `Ssm`, for the bootstrap stack that the
  package adds. That was enough on 4.14.0, and on 2026.11.1 with a plan without ECR; with ECR in your plan, it may need `Ecr` too, which nobody has tried.
  `WithEnvironment("STRICT_SERVICE_LOADING", "0")` leaves the others on (tried on LocalStack 4.14.0).
- **On Floci, nothing is switched on or off.** The call only adds the condition for the health.
- **On LocalStack, do not set `SERVICES` or `EAGER_SERVICE_LOADING` yourself.** The package writes both. The emulator then fails to start with a message about this
  conflict. In the two cases at the top of this list, the whole AppHost stops.
- `running` does not promise that your LocalStack plan includes the service.

To see the state of each service, open `/_localstack/health` on the emulator, or `/_floci/health` on Floci.

## Container Lifetime

`ContainerLifetime.Session` is the default: the container starts and ends with the AppHost, so every run begins empty unless its data is in a [volume](#the-container-is-replaced). That is right for tests and CI.

```csharp
localStack.WithLifetime(ContainerLifetime.Persistent);
```

With `Persistent`, the container keeps running when the AppHost stops, and the next run uses it again. This saves time when your infrastructure takes
long to deploy.

## Keeping Data Between Runs

It depends on what happens to the container.

### The container stays

With `ContainerLifetime.Persistent`, Aspire uses the same container again as long as its settings are the same, including the
[host port](#port-configuration). Our tests start an AppHost twice, on both emulators, and find the same container with the same CloudFormation stack in
it. They do not read back files or table rows.

### The container is replaced

A new image, a changed setting or the `Session` lifetime gives you a new container. Everything in the old one is lost, unless it is in a volume.

**On Floci, use a volume:**

```csharp
floci.WithDataVolume();
```

It works with both lifetimes. Give the volume a name if you want to find it again, otherwise Aspire makes one. A test replaces the container and reads
back an S3 file, an SQS queue and a DynamoDB table.

**On LocalStack, do not rely on a volume. You can lose files.** We tried `PERSISTENCE=1` with a volume on `localstack/localstack:2026.11.1` and `2026.12.2`. After the
container was replaced, S3 still knew the files and answered a download with status 200 and the right size, but the content ended early.
No setting for saving and loading that we tried on 2026.11.1 changed this. That is why the package has no `WithDataVolume` for LocalStack.
[Upstream Watch](upstream-watch.md#live-localstack-does-not-return-s3-object-bytes-after-a-graceful-container-replacement) has the details, and
LocalStack describes the setting in [its own documentation](https://docs.localstack.cloud/aws/capabilities/state-management/persistence/).

The safe way is to create your test data at the start. See [startup initialization](#startup-initialization), which is tested on LocalStack.

## Port Configuration

Aspire chooses a free port on your machine. For a [persistent](#container-lifetime) container, it writes the port into the user secrets of the AppHost and uses it
again in the next run. If it cannot save the port, it warns, and the container can be created again at the next start.

Set a fixed port when a tool outside of the AppHost has to find the emulator:

```csharp
localStack.WithEndpoint("http", endpoint => endpoint.Port = 4566);
```

With a fixed port, only one AppHost can run at a time on that port. Inside the container, the emulator always listens on `4566`.

Two settings of Aspire play a role here: `ASPIRE_SECRETS_FILE` names another file for the saved port, and `DcpPublisher:RandomizePorts=true` turns the
reuse off.

## Advertised Addresses

An emulator puts its own address into some answers, for example into the `QueueUrl` of an SQS queue. An app that sends a request to such a URL needs an
address that works from where it runs. The AWS SDK for .NET and `boto3` send to the address that they got from the package, whatever the URL says.

**The SQS client of the JavaScript SDK is different.** It sends to the host in the `QueueUrl`, unless its address is set in code. Set `endpoint` or
`useQueueUrlAsEndpoint: false` when you create the client:

```js
new SQSClient({ endpoint: process.env.AWS_ENDPOINT_URL });
```

**LocalStack** builds a `QueueUrl` from the request, so a program on your machine and a container each get an address that works for them. The package sets
`SQS_ENDPOINT_STRATEGY=dynamic` for that; `WithEnvironment("SQS_ENDPOINT_STRATEGY", "standard")` changes it. Other URLs, such as those with the bucket in the
host name, contain `localhost.localstack.cloud:4566`. They may not work outside of the emulator's container.

**Floci** has [one address for all callers](upstream-watch.md#live-floci-advertises-one-base-url). The package sets it to the address on your machine. A
container that follows a returned URL cannot reach it, and neither can the JavaScript SQS client in a container without the setting above. When only containers follow such URLs, give Floci its address in the container network:

```csharp
floci.WithEnvironment("FLOCI_BASE_URL", floci.GetEndpoint("http"));
```

We have not tested the URLs of SNS certificates and of Lambda functions.

## Custom Container Registry

To pull the image from a mirror or a private registry, use Aspire's image methods:

```csharp
builder.AddLocalStack()
    .WithImage("docker-mirrors/localstack/localstack", "my-current-tag")
    .WithImageRegistry("artifactory.company.com")
    .WithAuthToken(activation);
```

Without them, the image is `docker.io/localstack/localstack` in the [version of the package](#runtime-selection-and-container-activation). Docker or
Podman on your machine does the login, so log in to the registry before you start the AppHost. `WithEagerServices` does not work with another image.

## Logging

```csharp
localStack.WithLogLevel(LogLevel.Debug);
```

| `LogLevel` | LocalStack (`LS_LOG`) | Floci (`QUARKUS_LOG_LEVEL`) |
| --- | --- | --- |
| `Trace` | `trace` | `TRACE` |
| `Debug` | `debug` | `DEBUG` |
| `Information` | `info` | `INFO`, the default |
| `Warning` | `warn` | `WARN` |
| `Error` | `error`, the default | `ERROR` |
| `Critical` | error at the call | `FATAL` |
| `None` | error at the call | `OFF` |

In a TypeScript AppHost, write `withLogLevel(LogLevel.Debug)`, and in Go `WithLogLevel(LogLevelDebug)`.

`WithEnvironment("LS_LOG", "trace-internal")` shows LocalStack's internal calls too. Do not use LocalStack's `DEBUG` setting: the package always sets
`LS_LOG`, which wins, so `DEBUG` changes nothing. See the [LocalStack documentation](https://docs.localstack.cloud/aws/capabilities/config/logging/).

## In the Dashboard

### Which emulator is running

The row of an emulator says what it is: "LocalStack for AWS", "Floci for AWS", "LocalStack for Azure" or "Floci for Azure". Its details show

- the version that the running emulator reports,
- on LocalStack, whether it is activated,
- the services from [`WithEagerServices`](#service-loading-strategy),
- the address that containers use.

When the emulator does not answer the question for its version, the version is missing and its log says why. That changes neither its health nor the start of your apps.

### What is inside the emulator

Below the emulator, the dashboard has a row for each AWS service that holds something, also when an app created it later. The row says how many there are and their names, and its details show
each ARN or URL when the emulator gives one. A service that holds nothing has no row.

- **On LocalStack** you see DynamoDB, Lambda, Parameter Store, S3, Secrets Manager, SNS and SQS. The package asks only services that already run, because a question would start them. After a
  restart with [kept data](#keeping-data-between-runs), a row can therefore be missing until something uses the service.
- **On Floci** you see every service that its AWS Resource Explorer lists. What Floci makes itself, such as the default network, is left out. Do not set `FLOCI_DEFAULT_REGION` yourself: this
  list works only in Floci's default region, and the package sets it to the region of the emulator.

The rows show the region and the account of the emulator, and are at most a few seconds old. They show names only: the value of a secret or a parameter is never read. When the emulator
cannot list what it holds, the row or the log of the emulator says why. That changes neither its health nor the start of your apps.

**List resources** on the emulator shows the same as text. The command line and AI agents can use it too:

```sh
aspire resource localstack list-resources
```

To have no rows, and no question to the emulator every five seconds, set `ShowResources` to `false`: in the callback (`options.ShowResources = false`), in the configuration
(`Aspire:Hosting:LocalStack:ShowResources` or `Aspire:Hosting:Floci:Aws:ShowResources`), or in the options of a TypeScript or Go AppHost. **List resources** and the commands that
create stay; the commands on the rows go with the rows.

### Work with what is inside the emulator

The emulator and its rows of SQS, S3 and Lambda have commands. In the dashboard you choose an existing queue, bucket or function from a list:

| Row | Command | What it does |
| --- | --- | --- |
| The emulator | `create-queue`, `create-bucket` | Creates an SQS queue or an S3 bucket. A name that ends in `.fifo` makes a FIFO queue. Floci accepts names that AWS refuses. |
| SQS | `look-at-messages` | Shows up to 20 messages of a queue, also those that an app is working on. Looking does not take them and does not count as a receive. |
| SQS | `send-message` | Sends a text to a queue. |
| SQS | `empty-queue` | Deletes all messages of a queue, after a question. Only in the dashboard: called from anywhere else, it refuses. |
| S3 | `upload` | Stores a file or a text in a bucket. An object that has this name already is replaced. |
| Lambda | `invoke` | Runs a function that is in the emulator, with a JSON payload. A Lambda project of your AppHost runs in AWS's own test tool, not here. |

The command line and AI agents use the same commands except `empty-queue`, and `list-resources` gives them the names:

```sh
aspire resource localstack-sqs send-message --queue orders --message hello
```

They cannot choose a file. They give `upload` a text and the name of the object. For a picture, use `aws s3 cp` in [a shell with the emulator's settings](#a-shell-with-the-emulators-settings).

The commands never write the content of messages, files and results into a log. What a function prints itself can appear in the log of the emulator. A message is cut after 2,000 characters and a result after 10,000,
and the answer says so. Aspire removes spaces and line ends at the start and the end of a text that you give.

### Floci's own page

Floci has a web page that shows what is in the emulator, also what your apps created later: queues, buckets, tables and more. It is a container of its own and needs no login:

```csharp
var floci = builder.AddFlociForAws();
if (floci.Resource.IsEnabled)
{
    builder.AddContainer("floci-ui", "floci/floci-ui", "0.12.0")
        .WithHttpEndpoint(targetPort: 4500)
        .WithHttpHealthCheck("/")
        .WithReference(floci)
        .WithEnvironment("FLOCI_ENDPOINT", floci.GetEndpoint("http"))
        .WithEnvironment("FLOCI_MCP_READ_ONLY", "true");
}
```

Open the address of `floci-ui` in the dashboard.

- **The page can also create, change and delete.** `FLOCI_MCP_READ_ONLY` does not change that. It limits only the address that the page has for AI agents, `/api/mcp`: they can read then, and nothing else.
- **It does not show the Azure storage account of your AppHost.** The page looks at one account with a fixed name, and Aspire makes a new name at each start.
- LocalStack has [a page of its own](https://docs.localstack.cloud/aws/connecting/console/resource-browser/) too. It needs a LocalStack account, and we have not found a link that opens exactly the emulator of your AppHost.

### A shell with the emulator's settings

Every program in the AppHost gets the settings of the AWS emulator, so a shell gets them too. It opens in the dashboard:

```csharp
builder.AddExecutable("aws-shell", "bash", ".")
    .WithEnvironment("TERM", "xterm-256color")
    .WithTerminal();
```

`aws sqs list-queues` in this shell asks the emulator. On Windows, use `pwsh` in place of `bash`. You need the AWS CLI in version 2, because [version 1 calls real AWS](#what-the-guarantee-covers) for some services.

**When the emulator is off, this shell uses your real AWS login.** Put it into an `if` like the one above when you do not want that.

## Docker Socket Access

A Lambda function that runs inside LocalStack needs Docker, because LocalStack starts a container for it:

```csharp
localStack.WithDockerSocket();
```

This mounts `/var/run/docker.sock` and sets `DOCKER_HOST` in the emulator. It gives the emulator full control over Docker on your machine, so the
package never does it by itself. The [Lambda examples of the playground](../playground/aws/lambda) run in AWS's local Lambda tool and do not need it.

## Other Settings of the Emulator

`WithEnvironment` passes any [setting of LocalStack](https://docs.localstack.cloud/aws/capabilities/config/configuration/) to the container. Use the
method instead where there is one: `WithAuthToken`, `WithEagerServices`, `WithLogLevel` and `WithDockerSocket`.
`LOCALSTACK_API_KEY` does not activate LocalStack any more; use the [token](#where-to-put-the-activation-token).

## Azure Emulators (Preview)

The package `LocalStack.Aspire.Hosting.Azure` runs resources of `Aspire.Hosting.Azure` on an emulator. Your apps keep their code. It does not need the
AWS package.

- `AddFlociForAzure` is the one to start with: it needs no token and starts faster.
- `AddLocalStackForAzure` [needs the Docker socket for Storage](#what-works-on-localstack-azure-today) and an activation token, in one of the
  [same places](#where-to-put-the-activation-token) as LocalStack for AWS. The LocalStack license behind the token has to include the Azure emulator. Without that, the emulator
  starts, but refuses the first request of a deployment with `The Azure emulator is not part of your LocalStack license.` Nothing is deployed, and the AppHost stops with a message
  that says so.

```csharp
var floci = builder.AddFlociForAzure();
var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
builder.AddProject<Projects.Api>("api").WithReference(blobs);
```

**Which services were tried:**

| Service | LocalStack Azure | Floci Azure |
| --- | --- | --- |
| Storage: blobs, queues, tables | Works | Works |
| Key Vault | Works | Does not work with Floci 0.20.0 |
| AI Search | LocalStack does not have it | Works. A full-text search needs the Docker socket, because Floci starts another container for it |

- **Key Vault on Floci 0.20.0** has [two gaps](upstream-watch.md#live-key-vault-does-not-work-on-floci-azure). A deployment fails as soon as the AppHost declares a secret with `AddSecret`. And the Key Vault client refuses Floci's address,
  because Floci says that it is `vault.azure.net`.
- **Floci and the Docker socket:** the package does not mount it. Add `.WithBindMount("/var/run/docker.sock", "/var/run/docker.sock")` to `AddFlociForAzure`. It gives the emulator full
  control over Docker on your machine.
- **Every other service was not tried.** You can declare it, but [its address can stop the deployment](#deployments-run-on-your-machine).

Both are enabled by default and always return a builder. Turn one off in the configuration:

```json
{
  "Aspire": {
    "Hosting": {
      "Floci": { "Azure": { "Enabled": false } },
      "LocalStack": { "Azure": { "Enabled": false } }
    }
  }
}
```

With the emulator off, and when you publish, the package adds nothing and your apps use real Azure.

### What you can combine

- One Azure emulator per AppHost. The Azure emulator of `CommunityToolkit.Aspire.Hosting.Floci` counts too; its AWS and GCP emulators do not.
- A Storage account with `RunAsEmulator()` stays on Azurite, also next to accounts that the emulator serves.

### Which apps get settings

An app gets the settings of the emulator when it has a reference: to an Azure resource that the emulator serves, as in the example, or to the
emulator itself with `WithReference(floci)`. `WaitFor` alone is not enough. A resource that you use only inside a `WithEnvironment(context => ...)` or
`WithArgs(context => ...)` callback is not seen either; add `WithReference(floci)` then.

**A program on your machine without such a reference loses your real Azure login.** Azure has no setting that moves a program to the emulator, as AWS has. Without
this rule, `DefaultAzureCredential` would sign in as you, without a message. The package does two things:

- It sets `AZURE_TOKEN_CREDENTIALS=EnvironmentCredential`, and it puts an empty value over each `AZURE_*` identity name that the program would inherit from your
  shell. A program that asks for a login then stops with an error of its own. A program that does not use Azure notices nothing.
- It writes one line about this into the log of the program.

What you set on the program in the AppHost stays. **A program that needs real Azure on purpose** gets its login back with one line:

```csharp
builder.AddProject<Projects.Reports>("reports").WithEnvironment("AZURE_TOKEN_CREDENTIALS", "AzureCliCredential");
```

This does not stop:

- `az`, `azd` or Terraform that the AppHost starts as a program;
- code that names a credential itself, such as `new AzureCliCredential()`;
- a key, a password or a connection string in the app's own settings;
- an older Azure library that does not know this value. It is known from `Azure.Identity` 1.15.0 for .NET, `azure-identity` 1.24.0 for Python,
  `@azure/identity` 4.11.0 for JavaScript, `azidentity` 1.11.0 for Go and `azure-identity` 1.17.0 for Java.

A container without a reference is not changed. It does not inherit your shell and does not see your login.

On Floci, `DefaultAzureCredential` signs in with a managed identity of the emulator. The package hides the `AZURE_*` identity of your machine from the app.

### Deployments run on your machine

Aspire deploys your Azure resources to the emulator, with its own provisioning. You need no Azure account and no login.

- **You need the Bicep compiler:** `bicep` on the `PATH`, or an Azure CLI in which Bicep is already installed. The package does not install it.
- **Every start deploys again.** The package keeps the state of the deployment in memory. It neither reads nor changes the Azure deployment state in your
  user secrets.
- **When a deployment fails, the AppHost stops** with exit code 1. The log names the resource and the reason. This also happens when the
  package finds an address in an output and cannot show that it ends at the emulator. On LocalStack, an address passes when it is LocalStack's own name with the port of
  the emulator. On Floci, only the addresses of Storage and AI Search pass, because Floci gives out the public names of Azure and the package has to translate them.
- **Not every public address is found.** The package checks an output when its name ends in `Endpoint`, `Uri` or `Url`, or when the value looks like a URL or like
  the address of some Azure services. A bare host name in another output can pass, for example `myregistry.azurecr.io` or `myhub.service.signalr.net`, and your app would call it.
- The health checks of `AddBlobs` and `AddQueues` ask the emulator, not Azure.

### What is inside the Azure emulator

Below the emulator, the dashboard has rows for the blob containers, the queues and the tables of your storage accounts, also when an app created them, and one row for all Azure resources. A
row that would be empty is not there. **List resources** on the emulator shows the same as text, also on the command line and for AI agents:

```sh
aspire resource floci-azure list-resources
```

- **Of every other Azure resource you see only its name and its type,** for example of a key vault or a search service. What is inside it does not show.
- **The name of the storage account stands before each name,** as in `storage1a2b3c/orders`. Aspire makes a new account name at each start.
- **When one account does not answer,** the others still show, and the row says what is missing.

To have no rows, and no question to the emulator every five seconds, set `ShowResources` to `false` as [on AWS](#what-is-inside-the-emulator); the configuration
is `Aspire:Hosting:Floci:Azure:ShowResources` or `Aspire:Hosting:LocalStack:Azure:ShowResources`. **List resources** and the commands that create stay; the commands on the rows go with the rows.

Aspire links each Azure deployment to the real Azure portal. The package takes this link away, because the resource is not there. Aspire still writes the address into the log of the
resource and into the answer of its command `get-azure-resource`. Do not follow it.

### Work with what is inside the Azure emulator

The commands work as [on AWS](#work-with-what-is-inside-the-emulator), with the same rules for the command line, for AI agents and for what goes into a log:

| Row | Command | What it does |
| --- | --- | --- |
| The emulator | `create-queue`, `create-container` | Creates a queue or a blob container in a storage account that you choose. Floci accepts names that Azure refuses. |
| Queue Storage | `look-at-messages` | Shows up to 20 messages of a queue. Looking does not take them. A message that is Base64 shows as text, and its line says so. |
| Queue Storage | `send-message` | Sends a text to a queue. |
| Queue Storage | `empty-queue` | Deletes all messages of a queue, after a question. Only in the dashboard: called from anywhere else, it refuses. |
| Blob Storage | `upload` | Stores a file or a text in a container. A blob that has this name already is replaced. |

```sh
aspire resource floci-azure-queues send-message --queue storage1a2b3c/orders --message hello
```

**Encode as Base64** is on when you send a message, because Azure Functions moves a message in another form to the poison queue. Turn it off (`--base64 false`) for an app that reads plain text:

- **Azure Functions:** when `host.json` has `"messageEncoding": "none"` under `extensions` and `queues`. The [`functions` example](../playground/azure/functions/) has it.
- **An app with the queue client of the Azure SDK for .NET:** unless it sets `MessageEncoding` to `Base64`.

### Certificates on Floci Azure

An app has to trust Floci's certificate, or its requests fail. There are two:

- **Aspire's developer certificate,** when your machine trusts it. Then every .NET app on your machine trusts Floci too. `aspire run` creates and trusts this
  certificate at its first start, or you do it once with `dotnet dev-certs https --trust`. Floci needs its private key for this, so Aspire puts the certificate and
  the key into the Floci container.
- **A certificate that Floci makes at each start,** in every other case. This also happens when your developer certificate comes from an old SDK and has no name for a
  container.

The package never changes the certificate stores of your machine or your user. To keep the developer certificate out of the container, call
Aspire's `WithoutHttpsCertificate()` on Floci. Aspire marks that method as experimental.

| Where the app runs | Does it trust Floci? |
| --- | --- |
| A .NET app on Linux | Yes, with both certificates. |
| A .NET app in a container | Yes, with both, also when the image does not run as root. |
| A .NET app on Windows or macOS | With the developer certificate. Without it, no, and a warning in the log of the app says what to do. |
| A Go app on Linux | Yes, with both. |
| A Go app in a container | Yes. Tried with a certificate that Floci made. |
| An app in another language | In a container, `curl` and Python's own `ssl` do. Python's `requests`, which the Azure SDK for Python uses, and Node need one more setting, shown below the table. Java was not tried. On your machine, Aspire's own methods, such as `AddNodeApp`, set what those need. |

**Node and Python's `requests` in a container** have a variable of their own for certificates. Set it with Aspire's `WithCertificateTrustConfiguration`:

```csharp
var uploads = builder.AddAzureStorage("storage").AddBlobs("uploads");

builder.AddContainer("node-app", "my-node-image")
    .WithReference(uploads)
    .WithCertificateTrustConfiguration(trust =>
    {
        trust.EnvironmentVariables["NODE_EXTRA_CA_CERTS"] = trust.CertificateBundlePath;
        return Task.CompletedTask;
    });
```

For `requests` the name is `REQUESTS_CA_BUNDLE`. It replaces the public certificates, so the app can then call Floci and no public HTTPS address.

**The address in a container is `https://<name>.dev.internal:10000`,** where `<name>` is the name of the Floci resource. The package gives it to your apps. If you
write an address yourself, use this one with HTTPS: no certificate contains the short name. HTTP also works with the short name.

**A Go app stops when your shell has `AZURE_CLIENT_ID`,** with `empty managedidentity.UserAssignedClientID`. The package puts an empty value over such a name, so
that the app does not use your login, and Go's Azure library refuses an empty one. Start the AppHost without the variable.

**After a restart of Floci,** its resources are gone, and a certificate of its own is new. Run the **Reprovision** command on the Azure resources in the dashboard, then
restart the apps.

**Start a container twice when it is persistent and has `WithExplicitStart()`.** Aspire creates such a container when the AppHost starts, before Floci has made its certificate, and gives it the
certificate only from the second start on. This does not happen with the developer certificate.

**If your app on Linux or in a container has certificates of its own,** add them with Aspire's `WithCertificateAuthorityCollection` or `WithCertificateTrustConfiguration`.
Aspire replaces a value that you set directly in `SSL_CERT_DIR`. Aspire's `CertificateTrustScope` decides what happens to the rest:

- `Append`, the default, keeps your `SSL_CERT_FILE` and adds Floci to the folders of the system.
- `Override` and `System` replace `SSL_CERT_DIR` and `SSL_CERT_FILE`. Floci is included.
- With `None`, the app does not trust Floci, and a warning says so.

### What works on LocalStack Azure today

These statements are for `localstack/localstack-azure:2026.12.2`. The one about startup scripts was tried on 2026.12.0.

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

- **An app signs in without a change,** on your machine and in a container, as on Floci. The emulator gives out managed identity tokens only to requests that are
  addressed to `169.254.169.254`, the fixed address of an Azure machine. The package puts a small script into the emulator's container that passes the request of your app
  on, and points the app at it. The token comes from LocalStack. The app needs a library that knows `AZURE_TOKEN_CREDENTIALS`; the versions are under
  [Which apps get settings](#which-apps-get-settings).
- **A container finds the storage through host entries.** The storage names of the emulator, such as `<account>.blob.core.azure.localhost.localstack.cloud`, point to
  the machine itself. A container that refers to an Azure resource gets an entry (`--add-host`) for each name that the deployment gave out, with the address of the
  emulator's container. When the emulator restarts, restart the container too. This was tried with Docker, not with Podman.
- **Mount startup scripts of your own on `/etc/localstack/init/ready.d`.** The package puts its script into `start.d` beside it. With a read-only folder on
  `/etc/localstack/init` or on `start.d`, the emulator does not start. With a writable one, the script lands in your folder and belongs to root.
- **Behind a company proxy,** add `.localhost.localstack.cloud` to `NO_PROXY`. The storage addresses are names under it, and your app would send its requests to the
  proxy. An app in a container that has a proxy also needs `.dev.internal` there, on LocalStack and on Floci: the emulator has a name under it for containers. The
  package's own requests to the storage names do not use a proxy.
- **`WaitFor` on a Storage child works.** It takes longer than on Floci, because the emulator starts a container for each Storage account.

If your workload has its own local identity endpoint, set `AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential` together with
`IDENTITY_ENDPOINT` and `IDENTITY_HEADER`. With only one of the last two, the client would ask the machine for its real
identity, so the workload is rejected. It is also rejected when you set `AZURE_TOKEN_CREDENTIALS` to
`EnvironmentCredential` yourself, and when your shell has it with a value that leads to a real login, such as `dev`, `prod` or
`AzureCliCredential`. Unset it in the shell then.

Code that creates one specific credential itself, such as `new AzureCliCredential()`, is not covered.

### What the Azure identity sentinel can read

Before an app with settings from the package starts, the package looks for public Azure addresses in `ConnectionStrings__*`, `Aspire__Azure__*` and
`IDENTITY_ENDPOINT`, and stops the app when it finds one. It knows every address under `windows.net`, for example of Storage, Service Bus and Azure SQL, and the addresses of Key
Vault, App Configuration, Cosmos DB, Azure Resource Manager and the Microsoft sign-in, and the address that gives an Azure machine its identity. A Storage connection string with an account name and no address
counts too, because the client then uses the public one.

**It does not find:**

- an address under another name, of another service such as Azure OpenAI or Azure Database for PostgreSQL, or in a national cloud;
- a value that is known only later, such as a deployment output, an endpoint or a parameter that you still have to enter. Deployment outputs have
  [a check of their own](#deployments-run-on-your-machine);
- a connection string that names the address of one Storage service, for example queues, when the app then uses another one.

A credential setting is stricter. `AZURE_TOKEN_CREDENTIALS` must be a plain string. A parameter or an expression in
`AZURE_CLIENT_SECRET` or another `AZURE_*` identity key is rejected like a plain value. On Floci Azure the package
replaces or removes these settings itself.

## Startup Initialization

To create something in the emulator before your apps start, for example a verified email address or test data, use one of these two routes. Both are Aspire's
own mechanisms; the package has no extra API for them. The [startup-init playground](../playground/aws/startup-init/) shows both, on LocalStack and on Floci.

### Route 1: Emulator Ready-Stage Init Scripts

LocalStack runs every script in `/etc/localstack/init/ready.d`:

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

**On Floci** the same folder and the same script work, but the script needs the image that contains the AWS CLI. It has the version of the normal one with
`-compat` at the end:

```csharp
var floci = builder.AddFlociForAws("floci");
if (floci.Resource.IsEnabled)
{
    var version = floci.Resource.Annotations.OfType<ContainerImageAnnotation>().Last().Tag;
    floci.WithImageTag($"{version}-compat");
}
```

You can also mount a folder with `WithBindMount`. A script needs LF line endings and, on Linux and macOS, the permission to run (`chmod +x`).

`WaitFor(localStack)` waits until every script has succeeded. When one fails, LocalStack stays unhealthy, and the dashboard names the script.
Floci stops instead, and its log names the script. In both cases the apps that wait do not start.

### Route 2: User-Owned One-Shot Workload

Write a small program that creates the data and ends. The apps wait for it with `WaitForCompletion`:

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

- The program gets the emulator's settings like every .NET project. A container needs `WithReference(localStack)` for that.
- The apps start only when it ends with exit code 0. Otherwise they end in `FailedToStart`, and their log names the program and its exit code.
- The program runs at every start of the AppHost, also when a persistent container still has the data. It has to cope with that.

### Guarding Seeders When Emulation Is Off or Publishing

**Without the `if` in the example, the program would write to your real AWS account when the emulator is off.** `IsEnabled` is `false` then. It stays `true`
when you publish, so check `IsRunMode` too, or call `ExcludeFromManifest()` on the program.

### AppHost `OnResourceReady` Callback Gap

A callback for `OnResourceReady` in the AppHost can read the address of the emulator, but not its region and keys: they are not public. Use one of the two
routes. The [upgrade guide](UPGRADING.md#startup-initialization-callbacks) shows how to move such a callback.

## Troubleshooting

### Cannot set 'SERVICES' when using WithEagerServices

Remove `SERVICES` or `EAGER_SERVICE_LOADING` from `WithEnvironment`. [`WithEagerServices`](#service-loading-strategy) writes both.

### A Workload Fails With a Connection Style Conflict

If a workload reaches `FailedToStart` with a message such as:

```text
Resource 'worker' sets 'AWS_ACCESS_KEY_ID', which holds a credential that differs from the emulator's identity.
Resource 'worker' sets 'AWS_ENDPOINT_URL', which points at an endpoint other than the emulator.
```

remove the setting. An endpoint, but not a key, can stay when you select `Contained`. See
[conflicting settings](#conflicting-settings-stop-the-workload).

### The Identity Sentinel Rejects AWS Settings

The identity sentinel is the check that [keeps settings for real AWS out](#what-the-guarantee-covers).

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
- **A program inherits a real AWS endpoint.** Unset the variable in the shell that starts the AppHost.

### Container Health Checks Fail

If health checks fail after container starts:

1. **Enable verbose logging:**

   ```csharp
   localStack.WithLogLevel(LogLevel.Debug);
   ```

2. **Check Aspire Dashboard:** Health check details name failing services and ready-stage scripts.

3. **Review `WithEagerServices`:** The check requires every requested service to report `running`. On LocalStack, a service that is missing in the list is switched off.

4. **Inspect `/_localstack/init/ready`:** Even without eager services, `WaitFor(localstack)` waits for init completion and successful scripts. Check `completed` and each script's state; see [Startup Initialization](#startup-initialization).

### Data Not Persisting

See [keeping data between runs](#keeping-data-between-runs). On LocalStack, `PERSISTENCE=1` can lose the content of S3 files.

## Related Documentation

- [README](../README.md): getting started
- [Upgrade guide](UPGRADING.md): from 13.x to 17.0
- [LocalStack configuration](https://docs.localstack.cloud/aws/capabilities/config/configuration/)
- [LocalStack.NET Client](https://github.com/localstack-dotnet/localstack-dotnet-client): settings of the client in your apps
