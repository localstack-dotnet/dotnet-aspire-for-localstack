# Upgrading an AppHost

Date: 2026-12-23

## 13.x to 17.0

**Before the first run:** if the AppHost used `LocalStack:UseLocalStack=false`,
set **`Aspire:Hosting:LocalStack:Enabled=false`** instead. For an environment
variable, use `Aspire__Hosting__LocalStack__Enabled=false`. `AddLocalStack()`
now enables the emulator by default. A leftover `LocalStack:*` section produces
one startup warning; the AppHost ignores its values. With no enabled AWS emulator,
the ordinary AWS configuration applies.

17.0 is a breaking release. Update and rebuild the AppHost; removed 13.x calls
have no compatibility shim. The "before" examples use 13.6.0, the last 13.x
release. Earlier versions did not have every feature shown.

### 17.0 migration checklist

When the restore fails on an AWS package, [raise its pin](#raise-pinned-aws-packages) first.

1. [Move AppHost settings](#move-to-the-canonical-apphost-section) in each environment.
   Leave `LocalStack:*` in applications that use LocalStack.Client. If a project
   uses Client types through Hosting's transitive dependency, reference the Client
   package directly in that project.
2. [Move container options](#configure-the-container-on-the-resource-builder) to the
   builder. Check [activation](#activation-token-precedence) separately from AWS credentials.
3. Replace `AddLocalStack()` followed by `UseLocalStack(localStack)` with just
   `AddLocalStack()`. [Check enablement](#check-isenabled-instead-of-null) only for
   code that needs a running emulator. For Floci AWS, use
   [`AddFlociForAws()`](CONFIGURATION.md#floci-backend); enable only one AWS backend.
4. Keep the CloudFormation stack, output and CDK construct references that supply
   application values. Remove manual bootstrap wiring. Check Lambda event-source
   pollers separately from application clients. See [existing AWS wiring](#existing-aws-wiring)
   for what 13.x already did.
5. Replace reads of `ConnectionStrings__localstack` with the workload's
   [AWS connection style](adr/0005-one-connection-style-per-workload.md). Keep
   `WithReference(localStack)` when the workload must wait for readiness or a
   prebuilt container needs an explicit AWS signal. Automatic configuration alone
   adds no wait. Rebuild and verify the intended local endpoint from each workload.

### Raise pinned AWS packages

`LocalStack.Aspire.Hosting` 17.0 requires `Aspire.Hosting.AWS` 17.0.0, which needs newer packages than its 13.x releases. When the
AppHost pins an older version, `dotnet restore` stops with `NU1605`, or with `NU1109` under central transitive pinning,
and names the package. Raise the pin to at least:

| Package | Minimum |
| --- | --- |
| `Aspire.Hosting.AWS` | 17.0.0 |
| `Aspire.Hosting.Redis`, `Aspire.Hosting.Valkey` | 17.0.0 |
| `Amazon.CDK.Lib` | 2.278.0 |
| `AWSSDK.Core` | 4.1.1.2 |
| `AWSSDK.Extensions.NETCore.Setup` | 4.1.0.3 |
| `AWSSDK.SSO`, `AWSSDK.SSOOIDC` | 4.1.0.3 |
| `AWSSDK.S3` | 4.1.2.1 |
| `AWSSDK.CloudFormation` | 4.1.3 |
| `AWSSDK.SecurityToken` | 4.1.1.1 |
| `AWSSDK.Lambda` | 4.1.4 |
| `AWSSDK.BedrockAgentCore` | 4.1.3 |

The `Microsoft.Extensions.*` packages that it uses start at 10.0.15, and the OpenTelemetry ones at 1.18.0.

An AppHost that deploys to AWS through `AddAWSCDKEnvironment` also needs AWS CDK CLI 2.1148.2 or later, for `aspire deploy` and for
`aspire publish`, which runs `cdk synth` when the environment has an AWS account and region. Local runs do not need it.

On Linux and macOS, the newer CDK runtime refuses its default package cache in the home folder when another user could change it:
when the folder or a parent belongs to somebody other than the current user or root, as in some containers without root, or
when the group or others may write to it. Set `JSII_RUNTIME_PACKAGE_CACHE_ROOT` to a folder of your own there.

### One AddLocalStack entry

Before:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack("localstack", awsConfig,
    options => options.WithCredentials("accessKey", "secretKey", "session-token"),
    container => container.LogLevel = LocalStackLogLevel.Debug);
```

After:

```csharp
using Microsoft.Extensions.Logging;

var localStack = builder.AddLocalStack("localstack",
        options => options.WithCredentials("accessKey", "secretKey", "session-token"))
    .WithReference(awsConfig)
    .WithLogLevel(LogLevel.Debug);
```

Drop Client-shaped options arguments and put their settings in the
`configure` callback or in AppHost configuration. `name` defaults to
`"localstack"`. Configure the container on the returned builder; see
[container settings](CONFIGURATION.md#quick-reference).

### Configure the container on the resource builder

`LocalStackContainerOptions` and its fluent extensions were removed. Recompile
the AppHost and replace the old callback settings with the following calls on
the builder returned by `AddLocalStack`:

| Before (container options) | After (resource builder) |
| --- | --- |
| `Lifetime = ContainerLifetime.Persistent` | `.WithLifetime(ContainerLifetime.Persistent)` |
| `ContainerRegistry = "mirror.example"` | `.WithImageRegistry("mirror.example")` |
| `ContainerImage = "team/localstack"` | `.WithImage("team/localstack", "my-tag")`; omitting the tag selects Aspire's `latest` |
| `ContainerImageTag = "my-tag"` | `.WithImageTag("my-tag")` |
| `DebugLevel = 1` | `.WithLogLevel(LogLevel.Debug)`; the package always sets `LS_LOG`, and LocalStack ignores `DEBUG` beside it |
| `LogLevel = LocalStackLogLevel.Debug` | `.WithLogLevel(LogLevel.Debug)` |
| `AdditionalEnvironmentVariables["PERSISTENCE"] = "1"` | `.WithEnvironment("PERSISTENCE", "1")` |
| `EagerLoadedServices = [AwsService.Sqs]` | `.WithEagerServices(AwsEmulatorService.Sqs)` |
| `EnableDockerSocket = true` | `.WithDockerSocket()` |
| `Port = 4567` | `.WithEndpoint("http", endpoint => endpoint.Port = 4567)` |
| `.WithLegacy()` | `.WithLegacyRuntime()` before native image overrides |
| `.WithAuthToken(literal)` (the `WithAuthToken(string)` overload is removed) | Secure AppHost configuration at `LOCALSTACK_AUTH_TOKEN`, or `.WithAuthToken(secretParameter)` |

In 13.x, persistent lifetime defaulted to host port `4566` only if `Port`
was unset; an explicit `Port` took precedence. The container target port was
`4566` in either case. In 17.0, let Aspire
[persist the allocated host port](CONFIGURATION.md#port-configuration), or set
an explicit host port.

### Migrate LocalStack log levels

`WithLogLevel` now takes `Microsoft.Extensions.Logging.LogLevel` on both AWS
backends. The `LocalStackLogLevel` enum and overload were removed; rebuild the
AppHost after updating its calls.

| Before (`LocalStackLogLevel`) | After |
| --- | --- |
| `Trace` | `LogLevel.Trace` |
| `TraceInternal` | `.WithEnvironment("LS_LOG", "trace-internal")` on LocalStack |
| `Debug` | `LogLevel.Debug` |
| `Info` | `LogLevel.Information` |
| `Warn`, `Warning` | `LogLevel.Warning` |
| `Error` | `LogLevel.Error` |

`LogLevel.Critical` and `LogLevel.None` have no equivalent on LocalStack. Passing
either to `WithLogLevel` on an enabled LocalStack resource throws
`ArgumentOutOfRangeException`.

### Migrate eager services to `AwsEmulatorService`

`WithEagerServices` now accepts `params AwsEmulatorService[]` on both
`IResourceBuilder<LocalStackResource>` and `IResourceBuilder<FlociAwsResource>`.
The Client's `AwsService` enum is no longer referenced by the hosting package, and
the provisional `LocalStackServices` string catalog and string overload were removed.

Before, in 13.6.0:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack(configureContainer: container =>
{
    container.EagerLoadedServices = [AwsService.Sqs, AwsService.DynamoDB, AwsService.S3];
});
```

Before, in an early 17.0 preview:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack()
    .WithEagerServices(LocalStackServices.Sqs, LocalStackServices.DynamoDb, LocalStackServices.S3);
```

After:

```csharp
var localStack = builder.AddLocalStack()
    .WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3);
```

- `AwsEmulatorService` is generated from the pinned AWS Service Ledger with explicit ordinals matching `LocalStack.Client`.
- Undefined enum values throw `ArgumentOutOfRangeException` at the call site on an enabled resource.
- Services not mapped for the selected runtime and services hidden from Floci's `/_floci/health` status (such as `AwsEmulatorService.Sts`, `AwsEmulatorService.Signin`, and `AwsEmulatorService.Ec2InstanceConnect`) fail before startup instead of hanging at runtime.
- Explicit requirements fail closed unless the container uses a cataloged official image (registry omitted, `docker.io`, or `index.docker.io`; exact image name and cataloged tag; no SHA-256 digest): a registry mirror (`WithImageRegistry`), a digest-pinned reference (`WithImageSHA256`), another tag, or a custom image fails before startup. Without `WithEagerServices`, all of those image overrides keep working with default health.
- On Floci, `WithEagerServices` writes no service-loading switches and verifies that the mapped external keys report `running` after `/_floci/init` completes. Ordinary SDK calls to hidden services such as STS remain unaffected.

### Activation token precedence

Before, the package selected a token from `WithAuthToken` on the container
options, then `AdditionalEnvironmentVariables`, then AppHost configuration.
A raw `WithEnvironment("LOCALSTACK_AUTH_TOKEN", …)` added after `AddLocalStack`
during model construction overrode the package binding, even if the raw value
was blank. On the current image, a blank override failed the activation check
instead of falling back.

After, `WithAuthToken(secretParameter)` takes precedence over nonblank
`LOCALSTACK_AUTH_TOKEN` in AppHost configuration, which takes precedence over
a raw `WithEnvironment` value set during model construction or `BeforeStart`.
When the package replaces a raw value, it logs one warning per resource start
and never logs the value. An event handler that adds
a raw value later can be [too late](CONFIGURATION.md#where-to-put-the-activation-token).

Before:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack()
    ?.WithEnvironment("LOCALSTACK_AUTH_TOKEN", token);
```

After, set `LOCALSTACK_AUTH_TOKEN` in user secrets, or pass a secret parameter:

```csharp
var activation = builder.AddParameter("localstack-activation", secret: true);
var localStack = builder.AddLocalStack().WithAuthToken(activation);
```

Delete the old `WithEnvironment` line when moving the token to a secret
parameter or AppHost configuration.

A missing token on the current image still fails the same way as in 13.x: the
LocalStack resource reaches `FailedToStart`, no container is created, the
resource log names the resource and `LOCALSTACK_AUTH_TOKEN`, and `StartAsync`
does not throw.

### Advertised addresses

Before, the package set `LOCALSTACK_HOST` on the emulator to the host's mapped
address, so LocalStack advertised that one address to every caller, including
workloads on the container network.

After, the package sets `SQS_ENDPOINT_STRATEGY=dynamic` and does not set
`LOCALSTACK_HOST`. An SQS `QueueUrl` follows the address its caller used.
LocalStack keeps its own container view for other advertised URLs, such as S3
virtual-host URLs, and those are not guaranteed to work from host workloads.
No code change is required. To set either variable yourself, call
`WithEnvironment` on the builder that `AddLocalStack` returns; see
[advertised addresses](CONFIGURATION.md#advertised-addresses).

### Check IsEnabled instead of null

Before:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack();
if (localStack is not null)
{
    builder.UseLocalStack(localStack);
}
```

After:

```csharp
var localStack = builder.AddLocalStack();
if (localStack.Resource.IsEnabled)
{
    // Your own logic that assumes a running container.
}
```

The builder is non-null even when disabled. `UseLocalStack` is removed; see
[declaring the emulator auto-wires AWS resources](#declaring-the-emulator-auto-wires-aws-resources). If the condition
only guarded `UseLocalStack`, delete it. Keep the `IsEnabled` check around your
own logic that assumes a running container.

### Declaring the emulator auto-wires AWS resources

Before:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack();
var resources = builder.AddAWSCloudFormationTemplate("resources", "app.template");
builder.UseLocalStack(localStack);
```

After, delete the `UseLocalStack` line:

```csharp
var localStack = builder.AddLocalStack();
var resources = builder.AddAWSCloudFormationTemplate("resources", "app.template");
```

An enabled emulator auto-wires every CloudFormation template, imported stack,
CDK stack and Lambda event-source poller in the model, whichever order they are
declared in. See [what auto-wiring covers](CONFIGURATION.md#what-auto-wiring-covers).

### CloudFormation and CDK resources no longer reference the emulator

In 13.6.0, `UseLocalStack(localStack)` wired the CloudFormation and CDK
resources already declared. When the model held a CDK stack, it added the
bootstrap immediately after LocalStack and made the CDK stacks wait for it.
An AppHost that did not call `UseLocalStack` wired the resources and the
bootstrap manually:

<!-- snippet: 13.x -->
```csharp
var cdkBootstrap = builder.AddAWSCDKBootstrapCloudFormationTemplateForLocalStack(localStack);
var template = builder.AddAWSCloudFormationTemplate("resources", "app.template")
    .WithReference(localStack);
var stack = builder.AddAWSCDKStack("stack", scope => new AppStack(scope, "stack"))
    .WithReference(localStack)
    .WaitFor(cdkBootstrap!);
```

After, with either path, delete the `UseLocalStack` line (see above), the
bootstrap helper, the `WithReference(localStack)` calls on CloudFormation and
CDK resources, and the `WaitFor(cdkBootstrap)` calls:

```csharp
var template = builder.AddAWSCloudFormationTemplate("resources", "app.template");
var stack = builder.AddAWSCDKStack("stack", scope => new AppStack(scope, "stack"));
```

The package adds `CDKBootstrap` and makes every CDK stack wait for it.
Aspire.Hosting.AWS deploys the bootstrap, as in 13.6.0. On restart, upstream
checks the template digest, not `BootstrapVersion`; an existing stack with a
missing or different digest can be updated to the bundled template.
See [bootstrap behavior](CONFIGURATION.md#cdk-bootstrap).

### Workload settings are written at startup

Before, the package added a referencing workload's `LocalStack__*` settings when
the emulator's connection string became available, after every other callback, so
its values won over a `WithEnvironment` from a `BeforeStart` handler:

<!-- snippet: 13.x -->
```csharp
builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
{
    worker.WithEnvironment("LocalStack__Config__EdgePort", "4567"); // 13.x: overwritten by the package
    return Task.CompletedTask;
});
```

After, the package adds its settings during startup. If the workload is already
in the model when the package's builder-phase `BeforeStart` handler runs, a later
handler can append a setting that goes unchecked and wins. See
[workload callback precedence](CONFIGURATION.md#conflicting-settings-stop-the-workload).

### The emulator has no connection string

Before, a referencing workload received `ConnectionStrings__localstack`, and
a test could read it through `Aspire.Hosting.Testing`:

<!-- snippet: 13.x -->
```csharp
using Aspire.Hosting.Testing;

var url = await app.GetConnectionStringAsync("localstack");
```

After, the emulator is an endpoint resource. Read its endpoint instead:

```csharp
using Aspire.Hosting.Testing;

var url = app.GetEndpoint("localstack", "http");
```

A .NET project still receives the `LocalStack__*` settings, together with
`AWS_ENDPOINT_URL`, and other workloads receive `AWS_ENDPOINT_URL`. Application
code that read `ConnectionStrings__localstack` should use those settings.

### Startup initialization callbacks

In 13.x, an AppHost could run initialization in an `OnResourceReady` callback by reading `resource.Options.Session` and `GetConnectionStringAsync`:

Before:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack()
    ?.OnResourceReady(async (resource, _, ct) =>
    {
        var sesConfig = new AmazonSimpleEmailServiceConfig
        {
            ServiceURL = await resource.GetConnectionStringAsync(ct),
            AuthenticationRegion = "us-east-1"
        };

        using var sesClient = new AmazonSimpleEmailServiceClient(
            new BasicAWSCredentials(resource.Options.Session.AwsAccessKeyId, resource.Options.Session.AwsAccessKey),
            sesConfig);

        await sesClient.VerifyEmailIdentityAsync(new VerifyEmailIdentityRequest
        {
            EmailAddress = "no-reply@example.com"
        }, ct);
    });
```

In 17.0, both `resource.Options` and `GetConnectionStringAsync` are removed. On [`LocalStackResource`](../src/Aspire.Hosting.LocalStack/LocalStackResource.cs), only `IsEnabled` and `PrimaryEndpoint` are public; the resolved region and local credentials live on the internal `Identity` property. An AppHost callback can read `await resource.PrimaryEndpoint.GetValueAsync(ct)`, but it cannot obtain the resolved region (including any `.WithReference(awsConfig)` fallback) or credentials from public API alone without duplicating them.

After, move initialization to a user-owned one-shot workload with `WaitForCompletion` (or an init script under `/etc/localstack/init/ready.d`):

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

The one-shot workload uses ordinary auto-wired `AWS_ENDPOINT_URL`, `AWS_REGION`, and credential variables with no manual callback wiring. In 17.0, LocalStack health includes successful ready-stage completion reported by `/_localstack/init/ready`; `WaitFor(localstack)` waits for it, and a failed script keeps the resource unhealthy and is named in the dashboard. See [Startup Initialization](CONFIGURATION.md#startup-initialization) for both routes and the [startup-init playground](../playground/aws/startup-init/). Tests: [`StartupInitScriptTests.cs`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitScriptTests.cs), [`StartupSeederTests.cs`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupSeederTests.cs), and [`StartupInitDisabledTests.cs`](../tests/Aspire.Hosting.LocalStack.Integration.Tests/LocalStack/StartupInitDisabledTests.cs).

### Every host process is auto-wired

Before, only a workload with `WithReference(localStack)`, or one that read
CloudFormation outputs, received settings:

<!-- snippet: 13.x -->
```csharp
builder.AddProject<Projects.Api>("api").WithReference(localStack);
builder.AddExecutable("worker", "node", "../worker", "index.js"); // 13.x: no settings, the developer's AWS identity
```

After, every project and executable is auto-wired with its
[connection style](CONFIGURATION.md#connection-styles), with or without the
reference:

```csharp
builder.AddProject<Projects.Api>("api");                          // LocalStackClient style
builder.AddExecutable("worker", "node", "../worker", "index.js"); // AwsSdk style
```

Keep `WithReference(localStack)` where you want the wait and the dashboard
relationship; auto-wiring adds neither. Select `Contained` for a host process
that must reach neither the emulator nor the real cloud.

### Containers that carried AWS credentials now need a connection style or a reference

Before, containers could start with independently supplied AWS credentials:

<!-- snippet: 13.x -->
```csharp
builder.AddContainer("consumer", "my-image")
    .WithEnvironment("AWS_ACCESS_KEY_ID", "example-key")
    .WithEnvironment("AWS_SECRET_ACCESS_KEY", "example-secret");
```

After, remove the supplied credentials and select a style so the container
receives the emulator's credentials:

```csharp
builder.AddContainer("consumer", "my-image")
    .WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk);
```

Use `WithReference(localStack)` to select the default style for containers and
wait for the emulator. Remove developer credential mounts as part of the
migration. See [identity sentinel errors](CONFIGURATION.md#the-identity-sentinel-rejects-aws-settings).

### Non-.NET workloads get the AWS SDK style

Before, a container with `WithReference(localStack)` received the `LocalStack__*`
settings:

<!-- snippet: 13.x -->
```csharp
builder.AddContainer("consumer", "my-image").WithReference(localStack); // 13.x: LocalStack__* settings
```

After, it receives `AWS_ENDPOINT_URL`, the credentials and `AWS_REGION`, plus
`LocalStack__UseLocalStack=False`. A workload that really uses LocalStack.Client
selects that style:

```csharp
builder.AddContainer("consumer", "my-image").WithReference(localStack)
    .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
```

The package no longer writes `LocalStack__Config__UseLegacyPorts`. A consumer
that read it gets LocalStack.Client's own default.

### .NET projects also receive the standard AWS endpoint

Before, a .NET project received only the `LocalStack__*` settings. Code that used
LocalStack.Client reached the emulator; an AWS SDK client that the project created
on its own did not:

<!-- snippet: 13.x -->
```csharp
builder.AddProject<Projects.Api>("api").WithReference(localStack);
// In the project: new AmazonS3Client() // 13.x: not the emulator
```

After, the LocalStack.Client style also writes `AWS_ENDPOINT_URL` and `AWS_REGION`,
with the same emulator address and region as the `LocalStack__*` settings, so both
kinds of client reach the emulator:

```csharp
builder.AddProject<Projects.Api>("api"); // LocalStack__*, AWS_ENDPOINT_URL and AWS_REGION
```

A project that reads `AWS_ENDPOINT_URL` and expected it to be absent, for example
to decide whether it runs against a custom endpoint, now sees the emulator's
address. Select `Contained` for a project that must not receive an endpoint. See
[one emulator in both setting families](CONFIGURATION.md#one-emulator-in-both-setting-families).

### Keep a custom global AWS endpoint

Before, a non-.NET workload could set its own `AWS_ENDPOINT_URL` alongside the
emulator's `LocalStack__*` settings:

<!-- snippet: 13.x -->
```csharp
builder.AddContainer("consumer", "my-image").WithReference(localStack)
    .WithEnvironment("AWS_ENDPOINT_URL", "http://minio:9000"); // 13.x: kept
```

After, the default `AwsSdk` style rejects a global endpoint that differs from the
emulator. Remove the setting to use the emulator, or keep the custom endpoint
with `WithAwsConnectionStyle(AwsConnectionStyle.Contained)`.

### Profile keys are removed from auto-wired workloads

Before, `WithReference(awsConfig)` on a workload passed its profile on:

<!-- snippet: 13.x -->
```csharp
var awsConfig = builder.AddAWSSDKConfig().WithProfile("dev");
builder.AddProject<Projects.Api>("api").WithReference(awsConfig); // 13.x: AWS_PROFILE=dev
```

After, an auto-wired workload gets the emulator's credentials and region
instead. A program on your machine sees no profile of yours at all: it gets
[AWS files of the emulator](CONFIGURATION.md#your-own-aws-profiles). A program that names one of your
profiles therefore stops. To use your profiles, disable the emulator for that AppHost. A single program that needs a
real account beside the emulator gets your files from the AppHost:

```csharp
var aws = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws");
builder.AddExecutable("upload", "aws", ".", "s3", "cp", "report.csv", "s3://my-real-bucket/", "--profile", "dev")
    .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
    .WithEnvironment("AWS_CONFIG_FILE", Path.Combine(aws, "config"))
    .WithEnvironment("AWS_SHARED_CREDENTIALS_FILE", Path.Combine(aws, "credentials"));
```

### Conflicting settings now fail the workload

Before, credentials or an endpoint next to the `LocalStack__*` settings produced
at most a warning:

<!-- snippet: 13.x -->
```csharp
builder.AddProject<Projects.Api>("api")
    .WithEnvironment("AWS_ACCESS_KEY_ID", "AKIA..."); // 13.x: kept, possibly a real identity
```

After, the workload fails to start with an error that names the setting. Remove
a key: beside an enabled emulator, a workload cannot use keys of its own. An
endpoint of its own is possible when you keep the workload away from both the
emulator and the real cloud:

```csharp
builder.AddProject<Projects.Api>("api")
    .WithEnvironment("AWS_ENDPOINT_URL", "http://localhost:9000")
    .WithAwsConnectionStyle(AwsConnectionStyle.Contained);
```

See [conflicting settings](CONFIGURATION.md#conflicting-settings-stop-the-workload).

### Use IResourceBuilder<LocalStackResource>

Before:

<!-- snippet: 13.x -->
```csharp
IResourceBuilder<ILocalStackResource> localStack = builder.AddLocalStack();
```

After:

```csharp
IResourceBuilder<LocalStackResource> localStack = builder.AddLocalStack();
```

`ILocalStackResource` is removed. `WithReference` on a workload takes the
builder that `AddLocalStack` returns.

### Reference LocalStack.Client yourself

Before, the hosting package brought `LocalStack.Client` into the AppHost.

After, the package has no `LocalStack.Client` dependency. An AppHost or workload
that uses `LocalStack.Client` types adds the reference itself:

```xml
<PackageReference Include="LocalStack.Client" />
```

### Use one AWS emulator, not LocalStack and toolkit Floci

Before, an AppHost could declare both:

<!-- snippet: 13.x -->
```csharp
builder.AddLocalStack("localstack");
builder.AddFlociAws("floci");
```

After, run mode rejects the pair before startup. Keep one AWS emulator, or
disable LocalStack:

```csharp
builder.AddLocalStack("localstack", options => options.WithEnabled(false));
builder.AddFlociAws("floci");
```

The toolkit's Floci Azure and GCP emulators can run alongside LocalStack.

### Multiple LocalStack resources require separate AppHosts

Before, one AppHost could declare multiple enabled LocalStack containers:

<!-- snippet: 13.x -->
```csharp
var billing = builder.AddLocalStack("billing");
var catalog = builder.AddLocalStack("catalog");
```

After, declare one enabled AWS cloud emulator per AppHost and share it across
its AWS resources:

```csharp
var localStack = builder.AddLocalStack();
```

Use separate AppHosts if you need independent emulator instances. Run mode
rejects multiple enabled LocalStack resources before startup.

### DynamoDB Local and LocalStack cannot both be enabled

Before, the check only ran when the AppHost called `UseLocalStack` with an
enabled LocalStack resource. If DynamoDB Local already existed, `UseLocalStack`
threw immediately; if it was declared later, the guard threw before startup.
An AppHost that did not call `UseLocalStack` could declare both resources:

<!-- snippet: 13.x -->
```csharp
builder.AddLocalStack("localstack");
builder.AddAWSDynamoDBLocal("dynamodb-local");
```

After, to keep DynamoDB Local, remove LocalStack or disable it:

```csharp
builder.AddLocalStack("localstack", options => options.WithEnabled(false));
builder.AddAWSDynamoDBLocal("dynamodb-local");
```

To keep LocalStack instead, remove `AddAWSDynamoDBLocal` and declare your
tables in a CloudFormation or CDK stack served by LocalStack. Only removing or
disabling LocalStack prevents startup rejection. See
[supported combinations](CONFIGURATION.md#supported-combinations).

### Enabled by default

Before, this call added no resource in an unconfigured AppHost:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack();
```

After, disable it explicitly to keep the container out of the model. You still
receive a builder:

```csharp
var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));
```

### Move to the canonical AppHost section

Before:

<!-- snippet: 13.x -->
```csharp
builder.Configuration["LocalStack:UseLocalStack"] = "true";
builder.Configuration["LocalStack:Session:RegionName"] = "eu-west-1";
var localStack = builder.AddLocalStack();
```

After:

```csharp
builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "true";
builder.Configuration["Aspire:Hosting:LocalStack:Region"] = "eu-west-1";
var localStack = builder.AddLocalStack();
```

| Legacy AppHost key | Replacement under `Aspire:Hosting:LocalStack` |
| --- | --- |
| `LocalStack:UseLocalStack` | `Enabled` (defaults to `true`) |
| `LocalStack:Session:RegionName` | `Region` |
| `LocalStack:Session:AwsAccessKeyId` | `AccessKeyId` |
| `LocalStack:Session:AwsAccessKey` | `SecretAccessKey` |
| `LocalStack:Session:AwsSessionToken` | `SessionToken` (optional) |
| `LocalStack:Config:UseSsl` | Remove. Hosting uses the HTTP edge endpoint. |
| `LocalStack:Config:UseLegacyPorts` | Remove. Hosting does not use per-service ports. |

Remove the old section from the AppHost after moving the values. If both
sections are present, only the [canonical section](CONFIGURATION.md#canonical-configuration)
is bound and the warning still appears.

### Region precedence

Before, the AWS reference could override an explicit region:

<!-- snippet: 13.x -->
```csharp
var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);
var localStack = builder.AddLocalStack("localstack", awsConfig,
    options => options.WithRegion("eu-north-1")); // ap-south-1
```

After, leave `Region` unset if the AWS configuration should supply it:

```csharp
var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);
var localStack = builder.AddLocalStack().WithReference(awsConfig); // ap-south-1
```

Set `Region` in the callback to override both configuration and the reference.

### Session token is optional

Before, enabled LocalStack required a nonblank resolved session token. The
package supplied a default, but `WithCredentials` required a third argument
when setting local placeholder credentials explicitly:

<!-- snippet: 13.x -->
```csharp
var localStack = builder.AddLocalStack("localstack", awsConfig: null,
    options => options.WithCredentials("accessKey", "secretKey", "session-token"));
```

After, omit the token for basic AWS SDK credentials:

```csharp
var localStack = builder.AddLocalStack(configure: options =>
    options.WithCredentials("accessKey", "secretKey"));
```

Keep the third argument if you need a session token. If omitted, event-source
pollers and auto-wired host processes receive an empty `AWS_SESSION_TOKEN`,
containers receive none, and the Client setting is omitted so LocalStack.Client
can apply its own default. Neither
behavior changes container activation. See [Host Configuration](CONFIGURATION.md#host-configuration).

### Existing AWS wiring

In 13.x, `UseLocalStack(localStack)` referenced the CloudFormation templates
and CDK stacks already declared, as well as their related projects and
executables when the template or stack had a CloudFormation reference. The
sweep also referenced the SQS and DynamoDB Streams event-source pollers
already declared. Those resources did not need a second, explicit
`WithReference(localStack)`. Imported CloudFormation stacks were outside the
template sweep and needed an explicit reference.

See [the CloudFormation and CDK migration example](#cloudformation-and-cdk-resources-no-longer-reference-the-emulator)
for how the automatic and manual bootstrap wiring worked in 13.6.0.

Ordinary referenced workloads received the `LocalStack__*` settings and
`ConnectionStrings__localstack` (the suffix followed the resource name);
they did not get a native AWS SDK endpoint from the package. The two pollers
received a named connection too, but used native `AWS_*` settings for their
endpoints, credentials (including the resolved session token), and region.
With `UseLocalStack`, the package warned when it observed both LocalStack.Client
proxy configuration and a native `AWS_ENDPOINT_URL*` setting on a
LocalStack-wired workload.
If the Floci toolkit supplied that endpoint, the same warning applied. The
check did not detect Floci itself, select a winner, or reject the workload.

For current workload wiring, see
[configuration integration](../README.md#configuration-integration) for
workloads and [session tokens](CONFIGURATION.md#host-configuration) for the
new behavior when no session token is configured.
