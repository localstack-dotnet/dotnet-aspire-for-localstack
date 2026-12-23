# LocalStack Provisioning Examples

This directory contains examples demonstrating how to use the `LocalStack.Aspire.Hosting` package to develop AWS applications locally using LocalStack with .NET Aspire.

## Overview

These examples are **adapted from the official [AWS Aspire integration examples](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/tree/main/playground/CloudFormationProvisioning)** with minimal changes to work with LocalStack. They demonstrate how to easily migrate existing AWS Aspire applications to use LocalStack for local development.

**New Features Added to the official AWS Aspire integration examples:**

- **Interactive Frontend**: Real-time messaging application with auto-refreshing DynamoDB viewer
- **Complete Message Flow**: SNS → SQS → DynamoDB → Live UI updates
- **Two Configuration Approaches**: Manual reference management vs automatic configuration

The application demonstrates a typical AWS messaging flow: messages are published to SNS, delivered to SQS via subscription, processed by a background service, and stored in DynamoDB with real-time UI monitoring.

## Projects Structure

### AppHost Projects (Provisioning Methods)

Both projects create the same **messaging resources** (SNS topic, SQS queue, subscription, DynamoDB table) but use different provisioning approaches — the CDK stack additionally creates an S3 bucket:

- **`LocalStack.Provisioning.CloudFormation.AppHost`** - Uses [CloudFormation template](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost/app-resources.template) for AWS resource provisioning
- **`LocalStack.Provisioning.CDK.AppHost`** - Uses [AWS CDK Stack](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CDK.AppHost/CustomStack.cs) for AWS resource provisioning

### Application Projects

- **`LocalStack.Provisioning.Frontend`** - Blazor Server Command Center with a live pipeline visualization, instant message feed, DynamoDB browser, and configuration drawer
- **`LocalStack.Playground.Aws.ServiceDefaults`** (lives in `playground/aws/`, shared with the Lambda example) - Shared service defaults and configurations

**Note**: The Frontend application behaves identically regardless of which AppHost you use.

## Quick Comparison

| Aspect | CloudFormation AppHost | CDK AppHost |
|--------|----------------------|-------------|
| **Provisioning** | [JSON Template](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost/app-resources.template) | [C# CDK Stack](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CDK.AppHost/CustomStack.cs) |
| **Configuration** | See [Program.cs](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost/Program.cs) | See [Program.cs](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CDK.AppHost/Program.cs) |
| **Resources Created** | SNS, SQS, DynamoDB | SNS, SQS, DynamoDB, S3 |
| **Frontend Behavior** | Identical | Identical |
| **Learning Focus** | CloudFormation templates | CDK programmatic approach |

**🔍 Explore the Code**: Check the `Program.cs` files to see manual vs auto-configure examples with detailed comments.

## Configuration Approaches

Both AppHosts use current-runtime activation from secure `LOCALSTACK_AUTH_TOKEN`
configuration by default. Their explicit `Playground__LocalStack__UseLegacy=true`
setting selects the token-free compatibility preset without changing the AWS
identity. See [runtime selection](../../../docs/CONFIGURATION.md#runtime-selection-and-container-activation).

Declaring an enabled LocalStack resource auto-wires the AWS resources. No further call is needed:

```csharp
// 1. Add LocalStack container
var localstack = builder.AddLocalStack("localstack").WithReference(awsConfig)
    .WithLogLevel(Microsoft.Extensions.Logging.LogLevel.Debug);

// 2. Add your AWS resources normally; the declaration above auto-wires them
var awsResources = builder.AddAWSCloudFormationTemplate("resources", "app-resources.template")
    .WithReference(awsConfig);
```

To run the same AppHost on Floci, set `Playground__Emulator=floci`. Only the declaration
of the emulator changes. The stacks, the template and the Frontend stay the same, and
Floci needs no activation token:

```csharp
builder.AddFlociForAws("floci").WithReference(awsConfig);
```

Each emulator has its own switch. `Aspire:Hosting:LocalStack:Enabled` in `appsettings.json` does nothing once Floci is
chosen; `Aspire:Hosting:Floci:Aws:Enabled=false` switches Floci off.

The Frontend reads the stack outputs, so it also receives the LocalStack.Client
settings. See [what auto-wiring covers](../../../docs/CONFIGURATION.md#what-auto-wiring-covers).

## Getting Started

### Prerequisites

- .NET 10.0 or later
- Docker Desktop
- AWS CLI (optional, for manual testing)

### Running the Examples

Choose your preferred provisioning method:

#### Option 1: CloudFormation Template Approach

```bash
aspire run --apphost LocalStack.Provisioning.CloudFormation.AppHost
```

👀 **Explore**: [Program.cs](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost/Program.cs) | [Template](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost/app-resources.template)

#### Option 2: AWS CDK Approach

```bash
aspire run --apphost LocalStack.Provisioning.CDK.AppHost
```

👀 **Explore**: [Program.cs](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CDK.AppHost/Program.cs) | [CDK Stack](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground/aws/provisioning/LocalStack.Provisioning.CDK.AppHost/CustomStack.cs)

Both create the same messaging infrastructure and provide identical frontend functionality.

## LocalStack.Aspire.Hosting Integration

The `LocalStack.Aspire.Hosting` package provides seamless integration between .NET Aspire and LocalStack, enabling local development of AWS applications.

### Key Features

- **Auto-Wiring**: Declaring an enabled LocalStack resource configures every CloudFormation and CDK resource
- **Container Lifecycle Management**: Configurable container cleanup behavior
- **Service Configuration**: Automatic AWS SDK configuration for LocalStack endpoints
- **Resource Provisioning**: Support for CloudFormation and CDK resource provisioning
- **Development Experience**: Hot reload, logging, and debugging support

## Frontend Application

The Frontend application (`LocalStack.Provisioning.Frontend`) is a Blazor Server single-screen Command Center:

### Using the Command Center

Open the Frontend endpoint from the Aspire Dashboard:

- **Publish bar** publishes a `ChatMessage` to the SNS topic via AWS.Messaging.
- **Live pipeline** mirrors the flow (Frontend → SNS → SQS → in-process handler → DynamoDB). Segments pulse the moment a message is published and again when the handler stores it; the header shows the measured publish-to-store latency. The S3 bucket from the CDK stack is shown as a passive node.
- **Chat messages** is a live feed: new messages appear instantly via an in-process notifier (the SQS handler runs in the same process as the UI), with a 10-second reconciliation scan picking up external writes (paused while the tab is hidden).
- **DynamoDB browser** lists all tables with their raw attributes.
- **⚙ AppHost configuration** opens a drawer with the stack outputs, LocalStack options, and the actual client endpoints (routed to the local emulator).

## Message Flow Architecture

```
User Input (Frontend)
    ↓
SNS Topic (ChatTopic)
    ↓
SQS Queue (ChatMessagesQueue)
    ↓
Message Handler (ChatMessageHandler)
    ↓
DynamoDB Table (ChatMessages)
    ↓
Instant UI update (in-process MessageFlowNotifier)
```

## AWS Resources Provisioned

Both provisioning approaches create these resources. The names below are the CloudFormation/CDK logical IDs; only the DynamoDB table has a pinned physical name, the rest get auto-generated ones:

- **SNS Topic**: `ChatTopic` for message publishing (physical topic name generated)
- **SQS Queue**: `ChatMessagesQueue` with configurable visibility timeout (physical queue name generated)
- **SNS Subscription**: Connects SNS topic to SQS queue
- **Queue Policy**: Allows SNS to send messages to SQS
- **DynamoDB Table**: `ChatMessagesTable`, physically named `ChatMessages`, with composite key (MessageId, Timestamp) and global secondary index
- **S3 Bucket**: `Bucket` (CDK approach only) Additional storage demonstration

## Testing

### Using the Web Interface

1. Run either AppHost project
2. Navigate to the Frontend application in Aspire Dashboard
3. Enter a recipient and message and click "Publish"
4. Watch the pipeline segments pulse and the message land in the chat feed instantly

### Using AWS CLI

For manual testing and verification, you can use AWS CLI commands to test the SNS→SQS→DynamoDB integration:

> **💡 Get LocalStack Endpoint**: Aspire dynamically assigns host and port numbers. Get the actual LocalStack endpoint URL from the Aspire Dashboard.

#### Quick Test Commands

1. **List all resources**

   ```bash
   aws sns list-topics --endpoint-url {LOCALSTACK_ENDPOINT} --region us-west-2
   aws sqs list-queues --endpoint-url {LOCALSTACK_ENDPOINT} --region us-west-2
   aws dynamodb list-tables --endpoint-url {LOCALSTACK_ENDPOINT} --region us-west-2
   ```

2. **Test message flow**

   ```bash
   # Publish to SNS (replace <topic_arn> with actual ARN from Aspire dashboard)
   aws sns publish --topic-arn <topic_arn> --message "Test message from CLI" --endpoint-url {LOCALSTACK_ENDPOINT} --region us-west-2

   # Check DynamoDB for processed message
   aws dynamodb scan --table-name ChatMessages --endpoint-url {LOCALSTACK_ENDPOINT} --region us-west-2
   ```

## Development Benefits

- **Local Development**: No need for real AWS resources during development
- **Fast Feedback**: Instant testing without cloud deployment delays
- **Cost Effective**: No AWS charges for development and testing
- **Isolated Environment**: Each developer has their own local AWS environment
- **Easy Migration**: Minimal changes from existing AWS Aspire applications
- **Debugging**: Full debugging capabilities with LocalStack logs and Aspire dashboard
