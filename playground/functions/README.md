# QR codes on Azure Functions

The [URL shortener of the Lambda sample](../lambda/), as an Azure developer writes it. It has the same page, and everything runs on your machine.

- **`LocalStack.Functions.AppHost`** declares an Azure emulator, a storage account, the Functions app and the page.
- **`LocalStack.Functions.UrlShortener`** is the Functions app. It uses Aspire's normal clients for blobs, queues and tables. Nothing in it knows that there is an emulator.
- **The page** is [`LocalStack.Lambda.Frontend`](../lambda/LocalStack.Lambda.Frontend/). It reads the links from the Azure tables here, and from DynamoDB in the Lambda sample.

## Run it

You need Docker, the [Bicep compiler](../../docs/CONFIGURATION.md#deployments-run-on-your-machine) and the
[Azure Functions Core Tools 4](https://learn.microsoft.com/azure/azure-functions/functions-run-local#install-the-azure-functions-core-tools), which take about 1.3 GB on
disk. This needs no token, no cloud account and no login:

```sh
dotnet run --project playground/functions/LocalStack.Functions.AppHost
```

1. Open the dashboard and wait until `frontend` runs. For the first seconds the page can say "Connection lost", until the functions have created their tables.
2. Open the address of `frontend` and shorten a URL. The QR code appears about a second later.
3. Open the short URL. The page counts the hit.

## What happens

| Step | Lambda sample | Here |
| --- | --- | --- |
| The addresses | API Gateway and three Lambda functions | Three functions with an HTTP trigger; Azure needs no gateway |
| The links and the analytics | DynamoDB | Azure Table Storage |
| What starts the QR code | A change in the DynamoDB table | A message in the queue `qr-jobs` |
| The QR images | S3 | Azure Blob Storage |
| The analytics events | SQS | The queue `url-analytics-events` |

The functions, their triggers and the Functions host sign in with a managed identity. There is no storage key.

## Choose the vendor

`Playground__Emulator` accepts `floci`, which is also the default. On LocalStack Azure, [an app cannot sign in yet](../../docs/CONFIGURATION.md#what-works-on-localstack-azure-today).

To use real Azure, turn the emulator off with `Aspire__Hosting__Floci__Azure__Enabled=false`. `aspire deploy` puts the two apps into Azure Container Apps. We checked the
files that it generates, but never deployed them.

On Windows and macOS, a .NET app outside a container [does not trust Floci's certificate](../../docs/CONFIGURATION.md#certificates-on-floci-azure), so this sample needs Linux for now.
