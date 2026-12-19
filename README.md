# .NET Aspire Integrations for LocalStack

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE) [![NuGet Version](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FLocalStack.Aspire.Hosting%3Fprerelease%3Dtrue)](https://www.nuget.org/packages/LocalStack.Aspire.Hosting) [![CI/CD Pipeline](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml) [![Security](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Flocalstack-dotnet%2Fdotnet-aspire-for-localstack%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/localstack-dotnet/dotnet-aspire-for-localstack/master)

A .NET Aspire hosting integration for [LocalStack](https://localstack.cloud/) that enables local development and testing of cloud applications using AWS services. This package extends the official [AWS integrations for .NET Aspire](https://github.com/aws/integrations-on-dotnet-aspire-for-aws) to provide LocalStack-specific functionality.

**Scope of this branch:** the examples below use LocalStack for AWS. The [17.0 design](docs/adr/0002-one-package-per-cloud.md) places LocalStack and Floci in each cloud's package, with a separate Azure preview. The [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) tracks which integrations are ready. Changing the container image alone does not provide the planned Floci integration.

## Installation

```bash
dotnet add package LocalStack.Aspire.Hosting
```

> **Package Note**: The package is named `LocalStack.Aspire.Hosting` but uses the namespace `Aspire.Hosting.LocalStack` to align with .NET Aspire hosting conventions. This ensures consistency with other Aspire hosting integrations while maintaining a unique package identity.

**AppHost requirements:** the integration in this branch supports Aspire 17 AppHosts on .NET 10 and .NET 11. Workloads can target their own frameworks. The 13.x integration is no longer maintained.

## Version Policy

This package follows Aspire's **major.minor** versioning but releases **patch versions** independently.

Earlier package lines tracked the corresponding Aspire releases: 9.5, 13.1, 13.4, and 13.6.

We may ship features and fixes between Aspire releases. When upgrading Aspire's minor version, upgrade this package to match.

## Usage

> 💡 **Prefer learning by example?** Check out our [complete working examples](#examples) in the playground (CloudFormation, CDK, Lambda). Clone, run, explore - then come back here for configuration details.

When explicitly disabled, this integration leaves resources on the official AWS path, which may require real AWS credentials. This is different from an enabled LocalStack runtime missing activation: that is an error, never an automatic switch to AWS or downgrade to an older image.

### Host Configuration (AppHost)

Configure LocalStack integration in your Aspire AppHost project using the package-owned hosting API:

Since 13.6.0 the package defaults to a qualified current LocalStack image, which
requires a `LOCALSTACK_AUTH_TOKEN` binding and suitable LocalStack entitlement.
AWS access keys in the example are separate from this activation token.
See [runtime selection and activation](docs/CONFIGURATION.md#runtime-selection-and-container-activation)
for deferred secret parameters, precedence, custom images and the explicit
token-free `WithLegacyRuntime()` compatibility preset. This selects the LocalStack
container image independently of the AppHost version.

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// 1. Set up AWS SDK configuration (optional)
var awsConfig = builder.AddAWSSDKConfig()
    .WithProfile("default")
    .WithRegion(RegionEndpoint.USWest2);

// 2. Add LocalStack container with hosting options
var localStack = builder.AddLocalStack(configure: options =>
        options.WithCredentials("accessKey", "secretKey"))
    .WithReference(awsConfig);

// 3. Add your AWS resources as usual
var awsResources = builder.AddAWSCloudFormationTemplate("resources", "template.yaml")
    .WithReference(awsConfig);

var project = builder.AddDotnetProject("api", "../MyService/MyService.csproj")
    .WithReference(awsResources);

// 4. Wire the declared template and its project to LocalStack
builder.UseLocalStack(localStack);

builder.Build().Run();
```

`awsConfig` supplies the region here because no explicit region is configured.
See [region and identity settings](docs/CONFIGURATION.md#host-configuration).

Simpler configurations are also supported:

```csharp
// Minimal: everything from configuration
var localStack = builder.AddLocalStack();

// Named resource
var localStack = builder.AddLocalStack("localstack");

// Named resource with an AWS region reference and container settings
var localStack = builder.AddLocalStack("localstack").WithReference(awsConfig)
    .WithLifetime(ContainerLifetime.Session);
```

`AddLocalStack` is enabled by default. When disabled, it still returns a builder,
but `localStack.Resource.IsEnabled` is false and no container is added.

Call `UseLocalStack(localStack)` after declaring the resources to wire. It:

- References CloudFormation templates and CDK stacks, and adds the CDK bootstrap and waits when needed.
- References projects and executables related to a template or stack with a CloudFormation reference.
- References SQS and DynamoDB Streams event-source pollers.

Use an explicit `WithReference(localStack)` for imported CloudFormation stacks
or workloads outside the sweep.

#### AppHost Configuration

Host-level LocalStack settings use the canonical configuration section `Aspire:Hosting:LocalStack`:

```json
{
  "Aspire": {
    "Hosting": {
      "LocalStack": {
        "Enabled": true,
        "Region": "us-east-1",
        "AccessKeyId": "accessKey",
        "SecretAccessKey": "secretKey"
      }
    }
  }
}
```

Environment variable equivalents use standard double-underscore naming:

```text
Aspire__Hosting__LocalStack__Enabled=true
Aspire__Hosting__LocalStack__Region=us-east-1
```

See the [upgrade guide](docs/UPGRADING.md) to migrate the legacy AppHost section.

#### Container Configuration

Configure container behavior on the returned resource builder:

```csharp
builder.AddLocalStack()
    .WithEagerServices(LocalStackServices.Sqs, LocalStackServices.DynamoDb, LocalStackServices.S3)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithEnvironment("DEBUG", "1")
    .WithLogLevel(LocalStackLogLevel.Debug)
    .WithEndpoint("http", endpoint => endpoint.Port = 4566);
```

> **Enabled, preloaded and health-required services are different sets.** The package emits `EAGER_SERVICE_LOADING=1` and `SERVICES=<list>`, and requires every requested service to report `running`. Backend provider availability, mandatory dependencies and strict-loading settings can change the enabled set; this is not a guarantee that every unlisted service is unavailable. See [service loading](docs/CONFIGURATION.md#service-loading-strategy).

For detailed configuration guide and best practices, see [Configuration Documentation](docs/CONFIGURATION.md).

#### Manual Configuration

For fine-grained control, you can manually configure each resource:

```csharp
var awsResources = builder.AddAWSCloudFormationTemplate("resources", "template.yaml")
    .WithReference(localStack)  // Manual LocalStack reference
    .WithReference(awsConfig);

var project = builder.AddDotnetProject("api", "../MyService/MyService.csproj")
    .WithReference(localStack)  // Manual project reference
    .WithReference(awsResources);
```

### Client Configuration (Service Projects)

Configure AWS services in your service projects using [LocalStack.NET Client](https://github.com/localstack-dotnet/localstack-dotnet-client) (2M+ downloads, production-tested):

```csharp
var builder = WebApplication.CreateBuilder(args);

// Add LocalStack configuration
builder.Services.AddLocalStack(builder.Configuration);

// Register AWS services - automatically configured for LocalStack when enabled
builder.Services.AddAwsService<IAmazonS3>();
builder.Services.AddAwsService<IAmazonDynamoDB>();
builder.Services.AddAwsService<IAmazonSimpleNotificationService>();

var app = builder.Build();
```

This configuration automatically detects if LocalStack is enabled and configures the AWS SDK clients accordingly. If LocalStack is not enabled, it falls back to the official AWS SDK configuration without requiring code changes.

> Alternatively, `AddAWSServiceLocalStack` can be used to prevent mix-up between LocalStack.Client's `AddAwsService` and the AWS SDK's [`AddAWSService`](https://docs.aws.amazon.com/sdk-for-net/v3/developer-guide/net-dg-config-netcore.html).

For more details on client configuration options, see the [LocalStack.NET Client documentation](https://github.com/localstack-dotnet/localstack-dotnet-client).

### Configuration Integration

Workloads wired to LocalStack through `UseLocalStack` or an explicit reference
get a named connection string (`ConnectionStrings__localstack` for the default
resource name). Ordinary workloads also get `LocalStack__*` settings for
LocalStack.Client, not a package-supplied native AWS SDK endpoint. SQS and
DynamoDB Streams event-source pollers use native `AWS_*` endpoint, credential,
and region settings instead of the Client settings.

The Client settings follow the standard [.NET configuration hierarchy](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0#configuration-providers): appsettings.json files -> Environment variables (can override appsettings) -> Command line arguments

**Important**: Ensure your service projects include the [EnvironmentVariablesConfigurationProvider](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0) in the correct order for automatic configuration to work.

## Features

- **Auto-Configuration**: A single `UseLocalStack(localStack)` call [wires supported resources](#host-configuration-apphost)
- **Manual Configuration**: Fine-grained control with explicit `WithReference()` calls for each resource
- **AWS Service Integration**: Works with CloudFormation templates, CDK stacks, and AWS service clients
- **Automatic Fallback**: Falls back to real AWS services when LocalStack is disabled
- **Container Lifecycle Management**: Configurable container with session/persistent lifetime options
- **Eager Service Loading**: Pre-load specific AWS services for faster startup in CI/CD environments
- **Extension-Based**: Works alongside official AWS integrations for .NET Aspire without code changes
- **Lambda Event Sources**: SQS and DynamoDB Streams event-source emulators (`WithSQSEventSource`, `WithDynamoDBStreamsEventSource`) are automatically wired to LocalStack

## Development Builds

[![Github Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Flocalstack-dotnet%2FLocalStack.Aspire.Hosting%3Fprerelease%3Dtrue)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pkgs/nuget/LocalStack.Aspire.Hosting)

For access to the latest features and bug fixes:

```bash
# Add GitHub Packages source
dotnet nuget add source https://nuget.pkg.github.com/localstack-dotnet/index.json \
  --name github-localstack-for-aspire \
  --username YOUR_GITHUB_USERNAME \
  --password YOUR_GITHUB_TOKEN

# Install development packages
dotnet add package LocalStack.Aspire.Hosting --prerelease --source github-localstack-for-aspire
```

> **Note**: GitHub Packages requires a [Personal Access Token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/creating-a-personal-access-token) with `read:packages` permission.

> **Note**: NuGet can only encrypt stored credentials on Windows. On Linux and macOS add `--store-password-in-clear-text`, which writes the token unencrypted into your NuGet config.

## Known Limitations

- **DynamoDB Local cannot run alongside an enabled LocalStack AWS cloud emulator.** To keep DynamoDB Local, disable or remove the emulator; removing `UseLocalStack()` alone does not make that combination valid. See [supported combinations](docs/CONFIGURATION.md#supported-combinations).
- **DynamoDB Streams event sources currently require `us-east-1`.** The AWS Lambda Test Tool's bundled AWS SDK signs requests for `us-east-1` whenever a custom endpoint (such as LocalStack) is configured, regardless of the configured region. LocalStack namespaces resources per signing region, so the stream poller only finds tables deployed to `us-east-1`. This is an upstream SDK defect; this package's configuration is correct and needs no change once the upstream fix ships. SQS event sources are not affected.
- **Do not combine LocalStack.Client proxy configuration with `AWS_ENDPOINT_URL*`.** If `LocalStack__UseLocalStack=true`, LocalStack.Client configures an AWS SDK proxy. Native endpoint variables can also populate `ClientConfig.ServiceURL`, creating a mixed configuration where traffic follows the Client proxy while signing behavior follows the custom endpoint. On affected AWSSDK.Core versions, a request configured for a non-default region can silently be signed for `us-east-1`. This package does not automatically emit, remove, or overwrite `AWS_ENDPOINT_URL*` values on your service projects or AWS resources. (The internal SQS and DynamoDB Streams event-source helper resources are the exception: they are external Lambda Test Tool processes with no LocalStack.Client, so they are routed through `AWS_ENDPOINT_URL*` by design.) Use either the LocalStack.Client integration or an explicit native AWS SDK endpoint setup, not both. Bare AWS SDK custom-endpoint users are also subject to the upstream signing-region defect. See [LocalStack.Client #27](https://github.com/localstack-dotnet/localstack-dotnet-client/issues/27#issuecomment-4937111791) for the verified runtime matrix.
- **The conflict warning is best-effort.** When the package can observe coexistence of LocalStack.Client proxy configuration and native `AWS_ENDPOINT_URL*` variables on the same workload, it emits a read-only warning via the resource logger. The warning does not add, remove, or overwrite environment values, and it sees the `LocalStack__*` settings the package adds to a referenced workload. It cannot observe environment callbacks appended after the package adapts that workload, which happens when the LocalStack connection string becomes available.

## Examples

### Complete Working Examples

- **[Provisioning Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/provisioning)** - SNS, SQS, DynamoDB with CloudFormation & CDK
- **[Serverless Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/lambda)** - Lambda functions with API Gateway and hybrid emulators

Both examples demonstrate auto-configuration and manual configuration approaches.

## What is LocalStack?

[LocalStack](https://localstack.cloud/) is a cloud service emulator that runs in a single container on your laptop or in your CI environment. It provides a fully functional local AWS cloud stack, allowing you to develop and test your cloud applications offline.

## Contributing

We welcome contributions from the community! Here's how you can get involved:

- **Try it out**: Clone the repository and test the playground examples
- **Report issues**: Share bugs or feature requests via GitHub issues
- **Submit improvements**: Pull requests for enhancements and bug fixes
- **Share feedback**: [Join discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions) about the implementation and roadmap

For detailed contribution guidelines, development setup, and coding standards, see our [Contributing Guide](.github/CONTRIBUTING.md).

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for a detailed history of changes, new features, and breaking changes for each release.

## Related Projects

- [Aspire](https://github.com/microsoft/aspire) - Aspire is a unified toolchain that simplifies building, debugging, and deploying observable, production-ready distributed apps through a code-first app model.
- [AWS Integrations for .NET Aspire](https://github.com/aws/integrations-on-dotnet-aspire-for-aws) - Official AWS integrations that this project extends
- [LocalStack .NET Client](https://github.com/localstack-dotnet/localstack-dotnet-client) - The .NET client library for LocalStack that we integrate with

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
