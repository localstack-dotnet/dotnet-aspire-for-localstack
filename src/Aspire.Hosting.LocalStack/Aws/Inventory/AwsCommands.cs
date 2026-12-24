using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>What the commands of the AWS rows ask the emulator.</summary>
internal static class AwsCommands
{
    /// <summary>The longest name of a queue. A bucket has at most 63.</summary>
    private const int MaxNameLength = 80;

    internal static void AddTo(IResourceBuilder<EmulatorServiceRow> row)
    {
        switch (row.Resource.Service.Key)
        {
            case "sqs":
                EmulatorCommands.AddQueueCommands(row, LookAtMessagesAsync, SendMessageAsync, PurgeQueueAsync);
                break;
            case "s3":
                EmulatorCommands.AddUpload(row, "a bucket", "aws s3 cp", UploadAsync);
                break;
            case "lambda":
                EmulatorCommands.Add(row, "invoke", "Invoke", "Runs a function that is in the emulator and shows its result. A Lambda project of the AppHost has its own test tool.", "Play",
                    [EmulatorCommands.Text("payload", "Payload", placeholder: "{}")], InvokeAsync);
                break;
        }
    }

    internal static void AddTo<T>(IResourceBuilder<T> emulator) where T : ContainerResource, IAwsEmulatorBackend
    {
        if (!emulator.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            return;
        }

        EmulatorInventory.AddCommand(emulator, "Shows the AWS resources inside the emulator, by service.");
        EmulatorCommands.AddCreate(emulator, "create-queue", "Create a queue", "Creates an SQS queue. A name that ends in .fifo makes a FIFO queue.", "MailInboxAdd", MaxNameLength, CreateQueueAsync);
        EmulatorCommands.AddCreate(emulator, "create-bucket", "Create a bucket", "Creates an S3 bucket.", "FolderAdd", MaxNameLength, CreateBucketAsync);
    }

    private static async Task<ExecuteCommandResult> LookAtMessagesAsync(EmulatorCall call)
    {
        var queueUrl = await GetQueueUrlAsync(call).ConfigureAwait(false);
        // Not ReceiveMessage: it counts as a receive, and can move a message to the dead-letter queue.
        var request = EmulatorRequest.Get(Identity(call), "sqs", $"/_aws/sqs/messages?QueueUrl={Uri.EscapeDataString(queueUrl)}&ShowInvisible=true&ShowDelayed=true");
        return await EmulatorCommands.AnswerAsync(call, request, (_, answer) =>
        {
            var messages = ((IAwsEmulatorBackend)call.Emulator).ReadMessages(answer);
            return EmulatorCommands.ShowMessages(call.Name, messages.Length, [.. messages.Take(EmulatorCommands.MaxMessages)]);
        }).ConfigureAwait(false);
    }

    private static async Task<ExecuteCommandResult> SendMessageAsync(EmulatorCall call)
    {
        var body = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["QueueUrl"] = await GetQueueUrlAsync(call).ConfigureAwait(false),
            ["MessageBody"] = call.Arguments.GetString("message")!,
        };
        if (call.Name.EndsWith(".fifo", StringComparison.Ordinal))
        {
            body["MessageGroupId"] = "aspire-dashboard";
            body["MessageDeduplicationId"] = Guid.NewGuid().ToString();
        }

        return await EmulatorCommands.AnswerAsync(call, Sqs(call, "SendMessage", body), static (_, answer) =>
        {
            using var sent = JsonDocument.Parse(answer);
            return EmulatorCommands.ShowSent(sent.RootElement.GetProperty("MessageId").GetString());
        }).ConfigureAwait(false);
    }

    private static async Task<ExecuteCommandResult> PurgeQueueAsync(EmulatorCall call)
    {
        var queueUrl = await GetQueueUrlAsync(call).ConfigureAwait(false);
        return await EmulatorCommands.AnswerAsync(call, Sqs(call, "PurgeQueue", new { QueueUrl = queueUrl }), (_, _) => EmulatorCommands.Show($"The queue '{call.Name}' is empty.")).ConfigureAwait(false);
    }

    private static Task<ExecuteCommandResult> CreateQueueAsync(EmulatorCall call)
    {
        object body = call.Name.EndsWith(".fifo", StringComparison.Ordinal)
            ? new { QueueName = call.Name, Attributes = new { FifoQueue = "true" } }
            : new { QueueName = call.Name };
        return EmulatorCommands.AnswerAsync(call, Sqs(call, "CreateQueue", body), (_, _) => EmulatorCommands.Show($"The queue '{call.Name}' is ready."));
    }

    private static async Task<ExecuteCommandResult> CreateBucketAsync(EmulatorCall call)
    {
        // AWS takes no location for us-east-1.
        var region = Identity(call).Region;
        using var body = new StringContent(region is "us-east-1"
            ? string.Empty
            : $"<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>{region}</LocationConstraint></CreateBucketConfiguration>");
        using var request = EmulatorRequest.Put(Identity(call), "s3", $"/{Uri.EscapeDataString(call.Name)}", body);
        return await EmulatorCommands.AnswerAsync(call, request, (_, _) => EmulatorCommands.Show($"The bucket '{call.Name}' is ready.")).ConfigureAwait(false);
    }

    private static Task<ExecuteCommandResult> UploadAsync(EmulatorCall call, string name, HttpContent content) =>
        EmulatorCommands.AnswerAsync(call, EmulatorRequest.Put(Identity(call), "s3", $"/{Uri.EscapeDataString(call.Name)}/{EmulatorCommands.EscapePath(name)}", content),
            (_, _) => EmulatorCommands.Show($"Stored as s3://{call.Name}/{name}"));

    private static Task<ExecuteCommandResult> InvokeAsync(EmulatorCall call)
    {
        var payload = call.Arguments.GetString("payload") is { Length: > 0 } given ? given : "{}";
        var request = EmulatorRequest.Post(Identity(call), "lambda", $"/2015-03-31/functions/{Uri.EscapeDataString(call.Name)}/invocations", payload, "application/json");
        return EmulatorCommands.AnswerAsync(call, request, (response, result) =>
        {
            if (response.Headers.Contains("X-Amz-Function-Error"))
            {
                return CommandResults.Failure($"The function '{call.Name}' failed.", EmulatorCommands.Cut(result));
            }

            return EmulatorCommands.Show(result.Length == 0 ? "The function returned nothing." : EmulatorCommands.Cut(result));
        });
    }

    private static async Task<string> GetQueueUrlAsync(EmulatorCall call)
    {
        var request = Sqs(call, "GetQueueUrl", new { QueueName = call.Name });
        using var answer = JsonDocument.Parse(await EmulatorRequest.SendAsync(call.Client, request, call.CancellationToken).ConfigureAwait(false));
        return answer.RootElement.GetProperty("QueueUrl").GetString()!;
    }

    private static HttpRequestMessage Sqs(EmulatorCall call, string operation, object body) =>
        EmulatorRequest.Post(Identity(call), "sqs", "/", JsonSerializer.Serialize(body), "application/x-amz-json-1.0", $"AmazonSQS.{operation}");

    private static AwsEmulatorIdentity Identity(EmulatorCall call) => ((IAwsEmulatorBackend)call.Emulator).Identity;
}
