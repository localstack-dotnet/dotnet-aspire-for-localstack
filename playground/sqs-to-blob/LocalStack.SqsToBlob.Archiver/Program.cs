using Amazon.SQS;
using Azure.Storage.Blobs;
using LocalStack.SqsToBlob.Archiver;
using OpenTelemetry.Trace;

// The normal clients of AWS and Azure. Nothing here knows that there is an emulator.
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(static options => options.ConfigureTracingAfterDefaults(static tracing => tracing.AddAWSInstrumentation()));
builder.Services.AddDefaultAWSOptions(builder.Configuration.GetAWSOptions());
builder.Services.AddAWSService<IAmazonSQS>();
builder.AddAzureBlobServiceClient("blobs");
builder.Services.AddHostedService<QueueArchiver>();

var app = builder.Build();
app.MapDefaultEndpoints();

app.MapPost("/messages", static async (IAmazonSQS sqs, IConfiguration configuration, CancellationToken cancellationToken) =>
{
    var body = $"Hello, it is {TimeProvider.System.GetUtcNow():O}";
    await sqs.SendMessageAsync(QueueArchiver.QueueUrl(configuration), body, cancellationToken).ConfigureAwait(false);
    return Results.Accepted();
});

app.MapGet("/", static async (BlobServiceClient blobs, CancellationToken cancellationToken) =>
{
    var container = blobs.GetBlobContainerClient(QueueArchiver.ContainerName);
    var messages = new Dictionary<string, string>(StringComparer.Ordinal);
    await foreach (var blob in container.GetBlobsAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
    {
        var content = await container.GetBlobClient(blob.Name).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
        messages[blob.Name] = content.Value.Content.ToString();
    }

    return messages;
});

await app.RunAsync().ConfigureAwait(false);
