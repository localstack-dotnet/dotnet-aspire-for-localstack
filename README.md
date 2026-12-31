# .NET Aspire Integrations for LocalStack

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE) [![CI/CD Pipeline](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/ci-cd.yml) [![Security](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/actions/workflows/github-code-scanning/codeql) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Flocalstack-dotnet%2Fdotnet-aspire-for-localstack%2Fmaster&label=Linux)](https://api.localstackfor.net/redirect/test-results/linux/localstack-dotnet/dotnet-aspire-for-localstack/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Flocalstack-dotnet%2Fdotnet-aspire-for-localstack%2Fmaster&label=Windows)](https://api.localstackfor.net/redirect/test-results/windows/localstack-dotnet/dotnet-aspire-for-localstack/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Flocalstack-dotnet%2Fdotnet-aspire-for-localstack%2Fmaster&label=macOS)](https://api.localstackfor.net/redirect/test-results/macos/localstack-dotnet/dotnet-aspire-for-localstack/master)

Run your Aspire app against a local AWS or Azure emulator, and against the real cloud, with the same AppHost and the same application code. One setting switches between them.
With the emulator on, nothing silently reaches the real cloud.

| Package | What it does | Released | Preview |
| --- | --- | --- | --- |
| `LocalStack.Aspire.Hosting` | [LocalStack](https://localstack.cloud/) and [Floci](https://github.com/floci-io/floci) for AWS. Extends the official [AWS integration for Aspire](https://github.com/aws/integrations-on-dotnet-aspire-for-aws) | [![NuGet Version](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FLocalStack.Aspire.Hosting)](https://www.nuget.org/packages/LocalStack.Aspire.Hosting) | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Flocalstack-dotnet%2FLocalStack.Aspire.Hosting%3Fprerelease%3Dtrue)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pkgs/nuget/LocalStack.Aspire.Hosting) |
| `LocalStack.Aspire.Hosting.Azure` | LocalStack and Floci for Azure. Uses Aspire's own Azure resources | Not yet | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Flocalstack-dotnet%2FLocalStack.Aspire.Hosting.Azure%3Fprerelease%3Dtrue)](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/pkgs/nuget/LocalStack.Aspire.Hosting.Azure) |

The [feature table](docs/feature-table.md) says what works on which emulator. Every option is in the [guide for AWS](docs/CONFIGURATION.md) and the [guide for Azure](docs/CONFIGURATION-AZURE.md).

## Installation

```bash
dotnet add package LocalStack.Aspire.Hosting
```

**This page describes 17.0.** While the badge under "Released" shows an earlier version, 17.0 is a preview: [take it from GitHub Packages](#preview-builds).

- **Your AppHost** needs Aspire 17 and .NET 10 or .NET 11. Your apps can target any framework.
- **Coming from 13.x?** That line gets no updates any more. Follow the [upgrade guide](docs/UPGRADING.md).
- **`aspire add` does not find our packages,** because it knows only names that start with `Aspire.Hosting.` or `CommunityToolkit.Aspire.Hosting.`.
- **AppHosts in TypeScript and Go** work too: [add the package to `aspire.config.json`](docs/CONFIGURATION.md#apphosts-in-typescript-and-go).

The package follows Aspire's major and minor version. Patch versions are our own, so update both packages together when Aspire's minor version changes. The [security policy](.github/SECURITY.md) says which releases get security fixes.

## AWS

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// Sets the region for the emulator and for real AWS.
var awsConfig = builder.AddAWSSDKConfig()
    .WithRegion(RegionEndpoint.USWest2);

// This line points the AWS resources and the apps at the emulator.
builder.AddLocalStack().WithReference(awsConfig);

// From here on, everything is the same with real AWS.
var awsResources = builder.AddAWSCloudFormationTemplate("resources", "template.yaml")
    .WithReference(awsConfig);

builder.AddDotnetProject("api", "../MyService/MyService.csproj")
    .WithReference(awsResources);

builder.Build().Run();
```

- **LocalStack needs a token.** Get one in the [LocalStack Web App](https://app.localstack.cloud/workspace/auth-tokens) and put it into the user secrets of the AppHost as `LOCALSTACK_AUTH_TOKEN`
  ([other places](docs/CONFIGURATION.md#where-to-put-the-activation-token)). It is no AWS key. `WithLegacyRuntime()` takes an older image that needs none.
- **Floci needs no token.** Write `AddFlociForAws()` in place of `AddLocalStack()`. The rest of the AppHost stays the same. One difference: the URLs that Floci returns, such as a `QueueUrl` of SQS,
  work on your machine and [not in a container](docs/CONFIGURATION.md#advertised-addresses).
- **Your apps** can use the plain AWS SDK or [LocalStack.NET Client](https://github.com/localstack-dotnet/localstack-dotnet-client). Both get the address, the region and the keys of the emulator.
- **An app that has to wait** until the emulator is ready needs `.WaitFor(localStack)`. A ready-made container that has no other link to AWS needs `.WithReference(localStack)`, which gives it the settings and waits too.

The emulator serves CloudFormation templates, CDK stacks, Lambda event sources and every program that the AppHost starts, in any order of declaration.
See [what auto-wiring covers](docs/CONFIGURATION.md#what-auto-wiring-covers).

## Azure (preview)

```csharp
builder.AddFlociForAzure();

var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
builder.AddDotnetProject("api", "../MyService/MyService.csproj").WithReference(blobs);
```

Aspire deploys the resources to the emulator. You need the Bicep compiler, but no Azure account and no login. See [which services were tried](docs/CONFIGURATION-AZURE.md).

`AddLocalStackForAzure()` runs LocalStack. It needs a token whose license includes Azure, and [the Docker socket for Storage](docs/CONFIGURATION-AZURE.md#what-works-on-localstack-azure-today).

## Turn the emulator off

An emulator is on when it is declared. In `appsettings.json` of the AppHost:

```json
{
  "Aspire": {
    "Hosting": {
      "LocalStack": { "Enabled": false }
    }
  }
}
```

As an environment variable, it is `Aspire__Hosting__LocalStack__Enabled=false`. The names for [Floci](docs/CONFIGURATION.md#floci-backend) and for [Azure](docs/CONFIGURATION-AZURE.md) are in the guide.

**Your apps and AWS resources then use real AWS,** with the profile and the keys that they find.

While an emulator is on, one program can still work with a real account, when you give it [your AWS files](docs/CONFIGURATION.md#your-own-aws-profiles) or [your Azure login](docs/CONFIGURATION-AZURE.md#which-apps-get-settings) in the AppHost.
An emulator that cannot start is an error and never a switch to the real cloud.

## Limits

- **DynamoDB Local** cannot run beside an AWS emulator. See [supported combinations](docs/CONFIGURATION.md#supported-combinations).
- **Lambda event sources outside `us-east-1`** need one more line in the AppHost: those of DynamoDB Streams on both emulators, those of SQS on Floci. The package warns about it. See
  [the line](docs/CONFIGURATION.md#lambda-event-sources-outside-us-east-1).
- **With the emulator off,** `Aspire.Hosting.AWS` 17.0.0 does not upload [the files of a CDK stack](docs/CONFIGURATION.md#files-of-a-cdk-stack) to AWS. In TypeScript and Go, deploy such a stack [with `cdk deploy`](docs/CONFIGURATION.md#a-cloudformation-template-in-typescript-or-go).
- **An app with keys or an address of its own** does not start beside an emulator. See [conflicting settings](docs/CONFIGURATION.md#conflicting-settings-stop-the-workload).

## Examples

| Example | What it shows |
| --- | --- |
| [Lambda](playground/aws/lambda/) | A URL shortener with Lambda, API Gateway, DynamoDB, S3 and SQS |
| [Provisioning](playground/aws/provisioning/) | SNS, SQS and DynamoDB, with a CloudFormation template and with a CDK stack |
| [Startup initialization](playground/aws/startup-init/) | Data that exists before the apps start |
| [Azure Functions](playground/azure/functions/) | The URL shortener on Azure Functions, with blobs, queues and tables |
| [AWS and Azure together](playground/sqs-to-blob/) | One app that takes messages from SQS and writes them to Azure Blob |

[How to run them](playground/README.md).

## Preview builds

GitHub Packages asks for a [personal access token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/creating-a-personal-access-token) with `read:packages`:

```bash
dotnet nuget add source https://nuget.pkg.github.com/localstack-dotnet/index.json \
  --name github-localstack-for-aspire \
  --username YOUR_GITHUB_USERNAME \
  --password YOUR_GITHUB_TOKEN

dotnet add package LocalStack.Aspire.Hosting --prerelease --source github-localstack-for-aspire

# The Azure package exists only here
dotnet add package LocalStack.Aspire.Hosting.Azure --prerelease --source github-localstack-for-aspire
```

NuGet encrypts a stored token only on Windows. On Linux and macOS, add `--store-password-in-clear-text`, which writes it unencrypted into your NuGet configuration.

## Contributing

Issues, ideas and pull requests are welcome. The [contributing guide](.github/CONTRIBUTING.md) has the setup and the rules, and
[Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions) is the place for questions. The [changelog](CHANGELOG.md) lists what changed.

## License

[MIT](LICENSE)
