# LocalStack .NET Aspire Playground

This directory contains complete working examples demonstrating how to use `LocalStack.Aspire.Hosting` for local AWS development with .NET Aspire.

## Available Examples

### 🎮 [Provisioning Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/provisioning)

Complete messaging flow with real-time UI

Demonstrates AWS resource provisioning using CloudFormation templates and CDK stacks with LocalStack. Features both auto-configuration and manual configuration approaches.

- **Technologies**: SNS, SQS, DynamoDB, S3
- **Provisioning**: CloudFormation templates vs CDK stacks
- **Configuration**: Auto-configure vs manual reference management
- **UI**: Real-time Blazor frontend with live DynamoDB monitoring

### 🚀 [Lambda Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/lambda)

Serverless development with hybrid emulators

Shows how LocalStack integrates with AWS Lambda and API Gateway emulators for serverless development. Builds a URL shortener service with QR code generation and analytics processing.

- **Technologies**: Lambda, API Gateway, DynamoDB, S3, SQS
- **Architecture**: Hybrid (AWS emulators + LocalStack services)
- **Configuration**: Auto-configure approach (recommended)
- **Demo**: Complete URL shortener with QR codes and event-driven analytics

### AWS and Azure Together

See [sqs-to-blob/](sqs-to-blob/) for one app that takes messages from an SQS queue and writes them to Azure Blob Storage, with an emulator for each cloud. It needs no token and no cloud account.

### Azure Functions

See [functions/](functions/) for the URL shortener of the Lambda example on Azure Functions, with the same page. It uses blobs, queues and tables on an Azure emulator, and needs no token
and no cloud account.

### Startup Initialization Examples

See [startup-init/](startup-init/) for creating emulator-only resources (SES v1 email identities) using LocalStack ready-stage init scripts (`WithContainerFiles` into `/etc/localstack/init/ready.d`) and a guarded one-shot .NET seeder workload with `WaitForCompletion`.

## Choose Your Path

| If you want to learn... | Go to... |
|------------------------|----------|
| **Resource provisioning** (CloudFormation, CDK) | [Provisioning Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/provisioning) |
| **Serverless development** (Lambda, API Gateway) | [Lambda Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/lambda) |
| **Manual configuration** examples | [Provisioning Examples](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/provisioning) |
| **Auto-configuration** examples | Both examples use this approach |

## Prerequisites

- .NET 10.0 or later
- Docker Desktop (for the emulator containers)
- Node.js 18+ and AWS CDK v2 (needed by both examples: the Lambda example and the provisioning CDK AppHost deploy CDK stacks)
- For the current LocalStack image: activation through secure AppHost configuration. Without a token,
  `Playground__LocalStack__UseLegacy=true` selects the older LocalStack image, and `Playground__Emulator=floci` runs the
  provisioning and Lambda examples on Floci. See [runtime selection and activation](../docs/CONFIGURATION.md#runtime-selection-and-container-activation).

## Building the examples

Aspire restores and builds the frontends when you run an example. A standalone
build of the Lambda AppHost prebuilds its four function projects for the Lambda
emulator. Build `LocalStack.slnx` to compile both frontends ahead of time.

---

**Next Steps**: Explore the individual README files in each example directory for detailed setup instructions and architectural explanations.
