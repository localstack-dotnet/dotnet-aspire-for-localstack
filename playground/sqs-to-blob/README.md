# From SQS to Azure Blob

One app, two clouds: it takes messages from an AWS queue and writes each one to Azure Blob Storage. Both clouds run on your machine.

- **`LocalStack.SqsToBlob.AppHost`** declares an AWS emulator, an Azure emulator, a CloudFormation template with one queue, and an Azure Storage account.
- **`LocalStack.SqsToBlob.Archiver`** is the app. It uses `IAmazonSQS` and `AddAzureBlobServiceClient`, the normal clients. Nothing in it knows that there is an emulator.

## Run it

You need Docker and the [Bicep compiler](../../docs/CONFIGURATION.md#deployments-run-on-your-machine). This needs no token and no cloud account:

```sh
Playground__Emulator=floci dotnet run --project playground/sqs-to-blob/LocalStack.SqsToBlob.AppHost
```

1. Open the dashboard and wait until `archiver` runs.
2. Choose **Send a message** in the actions of `archiver`. The app sends a message to the queue.
3. Open the address of `archiver`. It lists the blobs with their text.

## Choose the vendor

Only the declaration of the emulator changes, never the app.

| Setting | AWS runs on |
| --- | --- |
| `Playground__Emulator=floci` | Floci |
| none | LocalStack, with your [activation token](../../docs/CONFIGURATION.md#where-to-put-the-activation-token) |
| `Playground__LocalStack__UseLegacy=true` | The older LocalStack image, without a token |

Azure runs on Floci. `Playground__AzureEmulator=localstack` takes LocalStack instead. It needs an activation token with a
[license that includes Azure](../../docs/CONFIGURATION.md#azure-emulators-preview), and the sample gives it the Docker socket.

On Windows and macOS, Floci needs [Aspire's developer certificate](../../docs/CONFIGURATION.md#certificates-on-floci-azure) as a trusted certificate. `aspire run` sets it up at its first start, or run `dotnet dev-certs https --trust` once.
