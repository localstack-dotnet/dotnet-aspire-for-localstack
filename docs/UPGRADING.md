# Upgrading an AppHost

## 13.x to 17.0

The "before" examples describe 13.6.0, the last 13.x release; earlier 13.x
versions did not have every feature shown.

Migrate and rebuild the AppHost. Already compiled calls to removed signatures
cannot bind to their replacements. These changes apply to hosting code, not to
workloads that configure LocalStack.Client themselves.

### One AddLocalStack entry

Before:

```csharp
var localStack = builder.AddLocalStack("localstack", awsConfig,
    options => options.WithCredentials("accessKey", "secretKey", "session-token"),
    container => container.LogLevel = LocalStackLogLevel.Debug);
```

After:

```csharp
var localStack = builder.AddLocalStack("localstack",
        options => options.WithCredentials("accessKey", "secretKey", "session-token"))
    .WithReference(awsConfig)
    .WithLogLevel(LocalStackLogLevel.Debug);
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
| `DebugLevel = 1` | `.WithEnvironment("DEBUG", "1")`; no `DEBUG` is set by default |
| `LogLevel = LocalStackLogLevel.Debug` | `.WithLogLevel(LocalStackLogLevel.Debug)` |
| `AdditionalEnvironmentVariables["PERSISTENCE"] = "1"` | `.WithEnvironment("PERSISTENCE", "1")` |
| `EagerLoadedServices = [AwsService.Sqs]` | `.WithEagerServices(LocalStackServices.Sqs)` |
| `EnableDockerSocket = true` | `.WithDockerSocket()` |
| `Port = 4567` | `.WithEndpoint("http", endpoint => endpoint.Port = 4567)` |
| `.WithLegacy()` | `.WithLegacyRuntime()` before native image overrides |
| `.WithAuthToken(literal)` (the `WithAuthToken(string)` overload is removed) | Secure AppHost configuration at `LOCALSTACK_AUTH_TOKEN`, or `.WithAuthToken(secretParameter)` |

In 13.x, persistent lifetime defaulted to host port `4566` only if `Port`
was unset; an explicit `Port` took precedence. The container target port was
`4566` in either case. In 17.0, let Aspire
[persist the allocated host port](CONFIGURATION.md#port-configuration), or set
an explicit host port.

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
and never logs the value. For handlers that add a raw value later, see the
[activation timing exceptions](CONFIGURATION.md#activation-is-not-aws-identity).

```csharp
// Before
var localStack = builder.AddLocalStack()
    ?.WithEnvironment("LOCALSTACK_AUTH_TOKEN", token);

// After: set LOCALSTACK_AUTH_TOKEN in user secrets, or pass a secret parameter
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
    builder.UseLocalStack(localStack);
}
```

If the condition only guarded `UseLocalStack`, you can remove it:
`UseLocalStack` ignores disabled resources. Keep the `IsEnabled` check
around your own logic that assumes a running container.

### Multiple LocalStack resources require separate AppHosts

Before, one AppHost could declare multiple enabled LocalStack containers:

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
tables in a CloudFormation or CDK stack served by LocalStack. Removing
`UseLocalStack` alone does not prevent startup rejection. See
[supported combinations](CONFIGURATION.md#supported-combinations).

### Enabled by default

Before, this call added no resource in an unconfigured AppHost:

```csharp
var localStack = builder.AddLocalStack();
```

After, disable it explicitly when you need the same behavior:

```csharp
var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));
```

### Move to the canonical AppHost section

Before:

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

The AppHost warns before startup if the legacy section is present.
**`LocalStack:UseLocalStack=false` no longer disables the emulator.** To keep it
disabled, set `Aspire:Hosting:LocalStack:Enabled=false` instead.

Move `LocalStack:Session:AwsAccessKeyId`, `AwsAccessKey`, and `AwsSessionToken` to
`AccessKeyId`, `SecretAccessKey`, and `SessionToken` under the canonical section.
Remove `LocalStack:Config:UseSsl` and `UseLegacyPorts`: the hosting integration
uses the HTTP edge endpoint and does not use legacy service ports.

### Region precedence

Before, the AWS reference could override an explicit region:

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

```csharp
var localStack = builder.AddLocalStack("localstack", awsConfig: null,
    options => options.WithCredentials("accessKey", "secretKey", "session-token"));
```

After, omit the token for basic AWS SDK credentials:

```csharp
var localStack = builder.AddLocalStack(configure: options =>
    options.WithCredentials("accessKey", "secretKey"));
```

Keep the third argument if you need a session token. If omitted, AWS SDK
event-source pollers receive an empty `AWS_SESSION_TOKEN`, while the Client
setting is omitted so LocalStack.Client can apply its own default. Neither
behavior changes container activation. See [Host Configuration](CONFIGURATION.md#host-configuration).

### Existing AWS wiring

In 13.x, `UseLocalStack(localStack)` referenced the CloudFormation templates
and CDK stacks already declared, as well as their related projects and
executables when the template or stack had a CloudFormation reference. The
sweep also referenced the SQS and DynamoDB Streams event-source pollers
already declared. Those resources did not need a second, explicit
`WithReference(localStack)`. Imported CloudFormation stacks were outside the
template sweep and needed an explicit reference.

The CDK sweep created a bootstrap template immediately after LocalStack and
added waits to the CDK stacks it wired. The bootstrap helper and manual
`WaitFor` were the alternative for an AppHost that wired the CDK stack itself.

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
