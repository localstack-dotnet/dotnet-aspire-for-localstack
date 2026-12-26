# Messages through SNS, SQS and DynamoDB

One app and the same AWS resources twice: once from a CloudFormation template and once from a CDK stack. Everything runs on your machine.

| AppHost | The resources come from | Resources |
| --- | --- | --- |
| `LocalStack.Provisioning.CloudFormation.AppHost` | [A template](LocalStack.Provisioning.CloudFormation.AppHost/app-resources.template) | An SNS topic, an SQS queue that subscribes to it, a DynamoDB table |
| `LocalStack.Provisioning.CDK.AppHost` | [A CDK stack](LocalStack.Provisioning.CDK.AppHost/CustomStack.cs) | The same, and an S3 bucket |

`LocalStack.Provisioning.Frontend` is the app. It does not know which of the two created its resources, or that there is an emulator. In both AppHosts, the declaration of the emulator is enough: no resource refers to it.

The example comes from [AWS's own one](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/tree/main/playground/CloudFormationProvisioning).

## Run it

You need Docker, and for the CDK stack also Node.js and the AWS CDK CLI. With Floci, you need no token and no cloud account:

```sh
Playground__Emulator=floci dotnet run --project playground/aws/provisioning/LocalStack.Provisioning.CloudFormation.AppHost
```

1. Open the dashboard and wait until `Frontend` runs.
2. Open the address of `Frontend`, write a message and choose **Publish**.
3. The message appears in the list. The page also shows the way that it took, and the content of the table.

| Setting | The emulator is |
| --- | --- |
| `Playground__Emulator=floci` | Floci |
| none | LocalStack, with your [activation token](../../../docs/CONFIGURATION.md#where-to-put-the-activation-token) |
| `Playground__LocalStack__UseLegacy=true` | The older LocalStack image, without a token |

## What happens

```text
Frontend → SNS topic → SQS queue → handler in the Frontend → DynamoDB table → page
```

- **The app gets the names of the resources from the outputs of the stack,** all of them with `WithReference(awsResources)`, and single ones with `GetOutput`.
- **Only the table has a fixed name,** `ChatMessages`. The emulator makes up the other names.

## Look into the emulator

Use its [rows and commands in the dashboard](../../../docs/CONFIGURATION.md#in-the-dashboard), or the AWS CLI with the address of the emulator:

```sh
aws dynamodb scan --table-name ChatMessages --endpoint-url {EMULATOR} --region us-west-2
```
