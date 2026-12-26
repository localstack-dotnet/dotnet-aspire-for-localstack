# URL shortener on AWS Lambda

A URL shortener with QR codes on AWS Lambda. Everything runs on your machine: the functions and the API Gateway in AWS's own local tools, and DynamoDB, S3 and SQS in the emulator.

## Run it

You need Docker, Node.js and the AWS CDK CLI. With Floci, you need no token and no cloud account:

```sh
Playground__Emulator=floci dotnet run --project playground/aws/lambda/LocalStack.Lambda.AppHost
```

1. Open the dashboard and wait until `Frontend` runs.
2. Open the address of `Frontend` and shorten a URL. The QR code appears after a moment.
3. Open the short URL. The page counts the hit.

| Setting | The emulator is |
| --- | --- |
| `Playground__Emulator=floci` | Floci |
| none | LocalStack, with your [activation token](../../../docs/CONFIGURATION.md#where-to-put-the-activation-token) |
| `Playground__LocalStack__UseLegacy=true` | The older LocalStack image, without a token |

The region is `us-west-2`, or the one in `Playground__Region`. Outside `us-east-1`, the event sources need [one more line](../../../docs/CONFIGURATION.md#lambda-event-sources-outside-us-east-1), which the AppHost has.

## What happens

```text
┌───────────────┐     POST /shorten            ┌────────────────────┐
│  API Gateway  ├─────────────────────────────▶│ UrlShortenerFn     │
│   Emulator    │                              │    (Lambda)         │
└──────┬────────┘                              └──────────┬──────────┘
       │                                                  │ write (QrStatus=Pending)
 GET /{slug} → 302                                        │ + url_created event
       │                                                  ▼
       ▼                                        ┌────────────────────┐
┌───────────────┐   lookup slug                 │ DynamoDB (Urls)    │
│  RedirectorFn ├───────────────────────────────▶│   (LocalStack)     │
│   (Lambda)    │                                └──────────┬──────────┘
└──────┬────────┘                                           │
       │ 302 & url_accessed event                           │ DynamoDB Streams
       ▼                                                    │ (INSERT only)
 User Browser                                               ▼
                                                   ┌────────────────────┐
GET /{slug}/qr → 202 pending / 302 to QR PNG      │ QrCodeGeneratorFn  │
PNG (served by RedirectorFn as QrStatusLambda)    │     (Lambda)        │
                                                   └──────────┬──────────┘
                                                              │ PNG bytes, then
                                                              │ update QrStatus=Ready
                                                              ▼
                                                   ┌────────────────────┐
                                                   │ S3 bucket           │
                                                   │ `qr-bucket`         │
                                                   │ (LocalStack)        │
                                                   └────────────────────┘

                   Analytics Event Flow
┌─────────────────┐                ┌─────────────┐
│ UrlShortenerFn   │──url_created──▶│             │
└─────────────────┘                │ SQS Queue   │
                                   │ (LocalStack)│
┌─────────────────┐                │             │
│ RedirectorFn     │──url_accessed─▶│             │
└─────────────────┘                └──────┬──────┘
                                          │
                                          │ SQS Event Source
                                          ▼
                                   ┌─────────────┐
                                   │ AnalyzerFn  │
                                   │  (Lambda)   │
                                   └──────┬──────┘
                                          │ write
                                          ▼
                                   ┌────────────────────┐
                                   │ DynamoDB           │
                                   │ (UrlAnalytics)     │
                                   │ (LocalStack)       │
                                   └────────────────────┘
```

- **Two kinds of events start functions.** The analytics go through an SQS queue. The QR code starts with the new row in DynamoDB, through DynamoDB Streams, so `UrlShortener` sends no second message.
- **`Redirector` serves two routes,** so the dashboard shows it twice, as `RedirectorLambda` and `QrStatusLambda`.
- **`QrCodeGenerator` ignores changes of a row.** Otherwise it would start itself again when it writes `QrStatus = Ready`.
- **The QR code has a trace of its own.** DynamoDB Streams do not pass on the trace of the request.

## The projects

| Project | What it does |
| --- | --- |
| `LocalStack.Lambda.AppHost` | Declares the emulator, a CDK stack with the tables, the queue and the bucket, the functions and the API Gateway |
| `LocalStack.Lambda.UrlShortener` | `POST /shorten` |
| `LocalStack.Lambda.Redirector` | `GET /{slug}` and `GET /{slug}/qr` |
| `LocalStack.Lambda.QrCodeGenerator` | Draws the QR code and stores it in S3 |
| `LocalStack.Lambda.Analyzer` | Writes the events from SQS to DynamoDB |
| `LocalStack.Lambda.Frontend` | The page. It shows live what the functions do |

## Call it yourself

Take the address of `APIGatewayEmulator` from the dashboard:

```sh
curl -d '{"Url":"https://aws.amazon.com"}' -H "Content-Type: application/json" {GATEWAY}/shorten
# { "Id":"abc123", "QrStatus":"Pending", "QrPath":"/abc123/qr" }

curl -i {GATEWAY}/abc123/qr   # 202 while the QR code is not ready, then 302 to the image in S3
curl -i {GATEWAY}/abc123      # 302 to https://aws.amazon.com
```

To call one function alone, open the [Lambda test tool](https://github.com/aws/integrations-on-dotnet-aspire-for-aws/issues/17) from the dashboard. The AppHost has example payloads in `.aws-lambda-testtool/`.

To look into the emulator, use its [rows and commands in the dashboard](../../../docs/CONFIGURATION.md#in-the-dashboard), or the AWS CLI with the address of the emulator:

```sh
aws dynamodb scan --table-name UrlAnalytics --endpoint-url {EMULATOR} --region us-west-2
```

## In a test

Each function sends its traces at the end of a call and waits for that. In a test with `Aspire.Hosting.Testing` nobody receives them, and every call takes seconds longer. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to an empty
value on the functions there, as [our own fixture](../../../tests/Aspire.Hosting.LocalStack.Integration.Tests/TestInfrastructure/LocalStackLambdaFixture.cs) does.
