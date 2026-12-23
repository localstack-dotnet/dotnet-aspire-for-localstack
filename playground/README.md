# Examples

Each example is an AppHost with its apps. They run on emulators on your machine, so you need no cloud account. No example uses a file of another one. They share
`LocalStack.Playground.ServiceDefaults`, with the usual telemetry and health checks. The AWS examples take it through `aws/LocalStack.Playground.Aws.ServiceDefaults`, which adds the traces of the AWS SDK.

| Example | Cloud | What it shows | Emulators | You need, besides .NET 10 and Docker |
| --- | --- | --- | --- | --- |
| [Lambda](aws/lambda/) | AWS | A URL shortener with QR codes: Lambda, API Gateway, DynamoDB, S3 and SQS | LocalStack, Floci | Node.js and the AWS CDK CLI |
| [Provisioning](aws/provisioning/) | AWS | Messages through SNS, SQS and DynamoDB, once with a CloudFormation template and once with a CDK stack | LocalStack, Floci | Node.js and the AWS CDK CLI, for the CDK stack |
| [Startup initialization](aws/startup-init/) | AWS | Data that exists before the apps start, from a script in the emulator or from a program of your own | LocalStack, Floci | |
| [Azure Functions](azure/functions/) | Azure | The URL shortener with QR codes: Functions, blobs, queues and tables | Floci | The Bicep compiler and the Azure Functions Core Tools 4. Tried on Linux only |
| [From SQS to Azure Blob](sqs-to-blob/) | Both | One app that takes messages from AWS and writes them to Azure | LocalStack or Floci for AWS, Floci for Azure | The Bicep compiler, and on Windows and macOS a trusted developer certificate |

## Choose the emulator

- **LocalStack** is the default of the AWS examples. The current image needs an [activation token](../docs/CONFIGURATION.md#where-to-put-the-activation-token).
  `Playground__LocalStack__UseLegacy=true` takes the older image, which needs none.
- **Floci** needs no token. Set `Playground__Emulator=floci`.
