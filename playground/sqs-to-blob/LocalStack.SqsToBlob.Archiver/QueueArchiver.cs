using Amazon.SQS;
using Amazon.SQS.Model;
using Azure.Storage.Blobs;

namespace LocalStack.SqsToBlob.Archiver;

/// <summary>Writes each message of the SQS queue to a blob of its own.</summary>
internal sealed class QueueArchiver(IAmazonSQS sqs, BlobServiceClient blobs, IConfiguration configuration) : BackgroundService
{
    internal const string ContainerName = "messages";

    /// <summary>The output <c>QueueUrl</c> of the CloudFormation stack that the AppHost references.</summary>
    internal static string QueueUrl(IConfiguration configuration) =>
        configuration["AWS:Resources:QueueUrl"] ?? throw new InvalidOperationException("The AppHost gave no QueueUrl.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queueUrl = QueueUrl(configuration);
        var container = blobs.GetBlobContainerClient(ContainerName);
        await container.CreateIfNotExistsAsync(cancellationToken: stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            var response = await sqs.ReceiveMessageAsync(
                new ReceiveMessageRequest { QueueUrl = queueUrl, WaitTimeSeconds = 20 }, stoppingToken).ConfigureAwait(false);
            foreach (var message in response.Messages ?? [])
            {
                // The blob first: when the upload fails, the message stays in the queue and comes again.
                await container.GetBlobClient(message.MessageId)
                    .UploadAsync(new BinaryData(message.Body), overwrite: true, stoppingToken).ConfigureAwait(false);
                await sqs.DeleteMessageAsync(queueUrl, message.ReceiptHandle, stoppingToken).ConfigureAwait(false);
            }
        }
    }
}
