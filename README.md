# .NET Aspire Integrations for LocalStack

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE) [![NuGet Version](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FLocalStack.Aspire.Hosting%3Fprerelease%3Dtrue)](https://www.nuget.org/packages/LocalStack.Aspire.Hosting) [![CI/CD Pipeline](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml) [![Security](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Flocalstack-dotnet%2Fdotnet-aspire-for-localstack%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/localstack-dotnet/dotnet-aspire-for-localstack/master)

A .NET Aspire hosting integration for [LocalStack](https://localstack.cloud/) that enables local development and testing of cloud applications using AWS services. This package extends the official [AWS integrations for .NET Aspire](https://github.com/aws/integrations-on-dotnet-aspire-for-aws) to provide LocalStack-specific functionality.

**Scope of this branch:** the examples below use LocalStack for AWS. The [17.0 design](docs/adr/0002-one-package-per-cloud.md) places LocalStack and Floci in each cloud's package, with a separate Azure preview. The [roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md) tracks which integrations are ready. To use Floci for AWS, declare [`AddFlociForAws`](docs/CONFIGURATION.md#floci-backend) rather than changing the LocalStack image.

## Installation

```bash
dotnet add package LocalStack.Aspire.Hosting
```

`aspire add` does not find this package: it lists only packages whose names start with `Aspire.Hosting.` or `CommunityToolkit.Aspire.Hosting.`. For an AppHost in TypeScript or Go, add
the package to `aspire.config.json` and run `aspire restore`. See [AppHosts in TypeScript and Go](docs/CONFIGURATION.md#apphosts-in-typescript-and-go).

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

// 2. Add LocalStack container with hosting options. Declaring it auto-wires the AWS resources.
var localStack = builder.AddLocalStack(configure: options =>
        options.WithCredentials("accessKey", "secretKey"))
    .WithReference(awsConfig);

// 3. Add your AWS resources as usual
var awsResources = builder.AddAWSCloudFormationTemplate("resources", "template.yaml")
    .WithReference(awsConfig);

var project = builder.AddDotnetProject("api", "../MyService/MyService.csproj")
    .WithReference(awsResources)
    .WithReference(localStack);

builder.Build().Run();
```

`awsConfig` supplies the region here because no explicit region is configured.
See [region and identity settings](docs/CONFIGURATION.md#host-configuration).

Simpler configurations are also supported. Take everything from configuration:

```csharp
var localStack = builder.AddLocalStack();
```

Name the resource, take the region from the AWS configuration and set the container's lifetime:

```csharp
var localStack = builder.AddLocalStack("localstack").WithReference(awsConfig)
    .WithLifetime(ContainerLifetime.Session);
```

`AddLocalStack` is enabled by default. When disabled, it still returns a builder,
but `localStack.Resource.IsEnabled` is false and no container is added.

An enabled emulator automatically, in any declaration order:

- Auto-wires CloudFormation templates, imported stacks, CDK stacks and Lambda event-source pollers
- Deploys the CDK bootstrap stack when the AppHost has a CDK stack
- Gives every project and program, and each container that refers to the emulator or to an AWS resource, the settings to reach the emulator

See [what auto-wiring covers](docs/CONFIGURATION.md#what-auto-wiring-covers).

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
    .WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithLogLevel(Microsoft.Extensions.Logging.LogLevel.Debug)
    .WithEndpoint("http", endpoint => endpoint.Port = 4566);
```

> **On LocalStack, `WithEagerServices` switches off every service that you do not name,** except what a named one needs. See [service loading](docs/CONFIGURATION.md#service-loading-strategy).

The [configuration guide](docs/CONFIGURATION.md) has every option.

#### Explicit References

Auto-wiring needs no reference. Add `WithReference(localStack)` to a workload that must wait for
the emulator, and to a ready-made container that has no other reference to AWS:

```csharp
var project = builder.AddDotnetProject("api", "../MyService/MyService.csproj")
    .WithReference(localStack);

var worker = builder.AddContainer("worker", "my-image")
    .WithReference(localStack);
```

### Startup Initialization

`LocalStack.Aspire.Hosting` does not ship a dedicated seed API or seed resource in 17.0. To create emulator-only resources at startup (such as an SES v1 email identity when CloudFormation cannot provision `AWS::SES::EmailIdentity`), use Aspire's own mechanisms:

- **Init scripts on the emulator container:** mount scripts into `/etc/localstack/init/ready.d` with `WithBindMount` or `WithContainerFiles` on `IResourceBuilder<LocalStackResource>`. `WaitFor(localstack)` waits for the ready stage to complete successfully. A failed script keeps the resource unhealthy, and the dashboard names it. See [Startup Initialization](docs/CONFIGURATION.md#startup-initialization) for the `/_localstack/init/ready` evidence.
- **User-owned one-shot workload:** declare a .NET project or container seeder, guard it so it stays absent when emulation is off and from publish output, and order consumers with `WaitForCompletion(seeder)`.

See [Startup Initialization](docs/CONFIGURATION.md#startup-initialization) for behavior, caveats, and test links, the [startup-init playground](playground/aws/startup-init/) for both routes, and the [upgrade guide](docs/UPGRADING.md#startup-initialization-callbacks) if migrating a 13.x `OnResourceReady` callback.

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

The `LocalStack.Aspire.Hosting` host automatically transfers LocalStack configuration to service projects via environment variables. This works with the standard [.NET configuration hierarchy](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0#configuration-providers): appsettings.json files -> Environment variables (can override appsettings) -> Command line arguments

**Important**: Ensure your service projects include the [EnvironmentVariablesConfigurationProvider](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-9.0) in the correct order for automatic configuration to work.

## Features

- **Auto-Wiring**: Declaring an enabled emulator configures every CloudFormation and CDK resource; no further call is needed
- **Explicit References**: `WithReference(localStack)` gives a workload the emulator settings and a dashboard reference
- **AWS Service Integration**: Works with CloudFormation templates, CDK stacks, and AWS service clients
- **One Switch**: With the emulator off, the same AppHost and application code use real AWS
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

# The Azure package is a preview and exists only here
dotnet add package LocalStack.Aspire.Hosting.Azure --prerelease --source github-localstack-for-aspire
```

> **Note**: GitHub Packages requires a [Personal Access Token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/creating-a-personal-access-token) with `read:packages` permission.

> **Note**: NuGet can only encrypt stored credentials on Windows. On Linux and macOS add `--store-password-in-clear-text`, which writes the token unencrypted into your NuGet config.

## Known Limitations

- **DynamoDB Local cannot run alongside an enabled LocalStack AWS cloud emulator.** To keep DynamoDB Local, disable or remove the emulator. See [supported combinations](docs/CONFIGURATION.md#supported-combinations).
- **Outside `us-east-1`, a Lambda function with a DynamoDB Streams event source needs one more line in the AppHost; on Floci also one with an SQS event source.** Without it, on a machine that has no Lambda test tool yet, the function never runs; the package warns about it. See [Lambda event sources outside us-east-1](docs/CONFIGURATION.md#lambda-event-sources-outside-us-east-1).
- **Each workload gets one connection style.** .NET projects get the LocalStack.Client settings together with an `AWS_ENDPOINT_URL` and `AWS_REGION` that name the same emulator and region, and every other auto-wired workload gets the standard `AWS_ENDPOINT_URL` settings; a workload that carries conflicting settings fails to start. See [connection styles](docs/CONFIGURATION.md#connection-styles).
- **An environment callback appended after the package's callbacks can override its settings.** See [workload callback precedence](docs/CONFIGURATION.md#conflicting-settings-stop-the-workload).

## Examples

### Complete Working Examples

- **[Provisioning Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning)** - SNS, SQS, DynamoDB with CloudFormation & CDK
- **[Serverless Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/lambda)** - Lambda functions with API Gateway and hybrid emulators
- **[Azure Functions](playground/azure/functions/)** - The URL shortener with QR codes on Azure Functions, with blobs, queues and tables
- **[AWS and Azure together](playground/sqs-to-blob/)** - One app takes messages from SQS and writes them to Azure Blob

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
