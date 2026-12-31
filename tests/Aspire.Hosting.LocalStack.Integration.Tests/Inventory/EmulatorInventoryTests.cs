using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Inventory;

[NotInParallel(TestLocks.Emulators)]
public sealed class EmulatorInventoryTests
{
    private const string Region = "eu-central-1";
    private const string Account = "123456789012";
    private const string SecretValue = "never-shown-7f3a";

    /// <summary>One more than the emulators put on a page.</summary>
    private const int TopicCount = 101;

    private const string EmptyZip = "UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==";

    [Test]
    [Timeout(300_000)]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task The_Dashboard_Shows_What_An_App_Created_In_The_Region_And_Account_Of_The_Emulator(string emulatorName, CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        // The emulators take an access key of twelve digits as the account.
        IResourceBuilder<ContainerResource> added = emulatorName is ProbeScenario.FlociName
            ? builder.AddFlociForAws("emulator", static options => options.WithRegion(Region).WithCredentials(Account, "secret"))
            : runtime.ConfigureContainer(builder.AddLocalStack("emulator", static options => options.WithRegion(Region).WithCredentials(Account, "secret")));
        var emulator = (IAwsEmulatorBackend)added.Resource;
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        if (emulatorName is ProbeScenario.LocalStackName)
        {
            await runtime.WriteStartedImageReceiptAsync(app, "emulator", "inventory", cancellationToken);
        }

        await app.ResourceNotifications.WaitForResourceHealthyAsync("emulator", cancellationToken);
        var before = await ListAsync(app, added.Resource, cancellationToken);
        await Assert.That(before).IsEqualTo($"The emulator holds no resources in {Region}.");

        using var client = app.CreateHttpClient("emulator", "http");
        await CreateAsync(client, emulator.Identity, cancellationToken);
        await CreateQueueAsync(client, emulator.Identity with { Region = "ap-south-1" }, "in-another-region", cancellationToken);
        await CreateQueueAsync(client, emulator.Identity with { AccessKeyId = "210987654321" }, "in-another-account", cancellationToken);

        await WaitForRowAsync(app, "dynamodb", $"1 table in {Region}: customers", cancellationToken);
        await WaitForRowAsync(app, "lambda", $"1 function in {Region}: resize-image", cancellationToken);
        await WaitForRowAsync(app, "s3", "1 bucket: uploads", cancellationToken);
        await WaitForRowAsync(app, "secretsmanager", $"1 secret in {Region}: payment-api-key", cancellationToken);
        await WaitForRowAsync(app, "sns", $"{TopicCount} topics in {Region}: {string.Join(", ", Enumerable.Range(0, TopicCount).Select(TopicName))}", cancellationToken);
        await WaitForRowAsync(app, "sqs", $"1 queue in {Region}: orders", cancellationToken);
        await WaitForRowAsync(app, "ssm", $"1 parameter in {Region}: /shop/db/password", cancellationToken);

        var listed = await ListAsync(app, added.Resource, cancellationToken);
        await Assert.That(listed).Contains("- **orders** `").And.Contains($"arn:aws:sns:{Region}:{Account}:{TopicName(100)}")
            .And.DoesNotContain("in-another").And.DoesNotContain(SecretValue);

        await UseTheCommandsAsync(app, client, emulator.Identity, cancellationToken);

        await SendAsync(client, EmulatorRequest.Post(emulator.Identity, "secretsmanager", "/", """{"SecretId":"payment-api-key","ForceDeleteWithoutRecovery":true}""", "application/x-amz-json-1.1", "secretsmanager.DeleteSecret"), cancellationToken);
        await app.ResourceNotifications.WaitForResourceAsync("emulator-secretsmanager", static row => row.Snapshot.IsHidden, cancellationToken);
    }

    private static async Task UseTheCommandsAsync(DistributedApplication app, HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        await AssertSucceedsAsync("emulator-sqs", "send-message", ("queue", "orders"), ("message", "<hello>"));
        // Nobody can answer a question here, as in a call from the command line or from an agent.
        var unanswered = await RunAsync(app, "emulator-sqs", "empty-queue", cancellationToken, ("queue", "orders"));
        await Assert.That(unanswered.Message).IsEqualTo("A queue can be emptied only from the dashboard.");
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var looked = await RunAsync(app, "emulator-sqs", "look-at-messages", cancellationToken, ("queue", "orders"));
            await Assert.That(looked.Data?.Value).StartsWith("orders holds 1 message.").And.Contains("<hello>");
        }

        var queue = await SendAsync(client, Sqs("GetQueueUrl", """{"QueueName":"orders"}"""), cancellationToken);
        var queueUrl = JsonElement.Parse(queue).GetProperty("QueueUrl").GetString();
        var received = await SendAsync(client, Sqs("ReceiveMessage", $$"""{"QueueUrl":"{{queueUrl}}","AttributeNames":["All"]}"""), cancellationToken);
        await Assert.That(JsonElement.Parse(received).GetProperty("Messages")[0].GetProperty("Attributes").GetProperty("ApproximateReceiveCount").GetString()).IsEqualTo("1");

        await AssertSucceedsAsync("emulator", "create-queue", ("name", "orders.fifo"));
        await AssertSucceedsAsync("emulator-sqs", "send-message", ("queue", "orders.fifo"), ("message", "hello"));
        await AssertRefusedAsync("emulator-sqs", "send-message", ("queue", "ordres"), ("message", "hello"));

        await AssertSucceedsAsync("emulator-s3", "upload", ("bucket", "uploads"), ("text", "hello"), ("name", "notes/to do.txt"));
        var uploaded = await SendAsync(client, EmulatorRequest.Get(identity, "s3", "/uploads/notes/to%20do.txt"), cancellationToken);
        await Assert.That(uploaded).IsEqualTo("hello");

        await AssertRefusedAsync("emulator-s3", "upload", ("bucket", "uploads"), ("text", "hello"), ("name", "../elsewhere/file"));
        await AssertRefusedAsync("emulator-s3", "upload", ("bucket", "uploads"), ("text", "hello"), ("name", "note"), ("file", "/etc/hostname"));

        await AssertSucceedsAsync("emulator", "create-bucket", ("name", "reports"));
        await WaitForRowAsync(app, "s3", "2 buckets: reports, uploads", cancellationToken);

        async Task AssertSucceedsAsync(string resource, string command, params (string Name, string Value)[] arguments)
        {
            var result = await RunAsync(app, resource, command, cancellationToken, arguments);
            await Assert.That(result.Success).IsTrue().Because(command);
        }

        // Refused by the package. A refusal of the emulator has another message.
        async Task AssertRefusedAsync(string resource, string command, params (string Name, string Value)[] arguments)
        {
            var refused = await RunAsync(app, resource, command, cancellationToken, arguments);
            await Assert.That(refused.Success).IsFalse();
            await Assert.That(refused.Message).DoesNotContain("The emulator");
        }

        HttpRequestMessage Sqs(string operation, string body) => EmulatorRequest.Post(identity, "sqs", "/", body, "application/x-amz-json-1.0", $"AmazonSQS.{operation}");
    }

    private static Task<ExecuteCommandResult> RunAsync(DistributedApplication app, string resource, string command, CancellationToken cancellationToken, params (string Name, string Value)[] arguments) =>
        app.Services.GetRequiredService<ResourceCommandService>().ExecuteCommandAsync(resource, command,
            new InteractionInputCollection([.. arguments.Select(static argument => new InteractionInput { Name = argument.Name, InputType = InputType.Text, Value = argument.Value })]), cancellationToken);

    private static string TopicName(int number) => $"topic-{number:000}";

    private static async Task CreateAsync(HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        await CreateQueueAsync(client, identity, "orders", cancellationToken);
        for (var number = 0; number < TopicCount; number++)
        {
            await SendAsync(client, EmulatorRequest.Post(identity, "sns", "/", $"Action=CreateTopic&Version=2010-03-31&Name={TopicName(number)}", "application/x-www-form-urlencoded"), cancellationToken);
        }

        await SendAsync(client, EmulatorRequest.Post(identity, "dynamodb", "/", """{"TableName":"customers","BillingMode":"PAY_PER_REQUEST","AttributeDefinitions":[{"AttributeName":"id","AttributeType":"S"}],"KeySchema":[{"AttributeName":"id","KeyType":"HASH"}]}""", "application/x-amz-json-1.0", "DynamoDB_20120810.CreateTable"), cancellationToken);
        await SendAsync(client, Json("secretsmanager", "secretsmanager.CreateSecret", $$"""{"Name":"payment-api-key","SecretString":"{{SecretValue}}","ClientRequestToken":"11111111-1111-1111-1111-111111111111"}"""), cancellationToken);
        await SendAsync(client, Json("ssm", "AmazonSSM.PutParameter", $$"""{"Name":"/shop/db/password","Value":"{{SecretValue}}","Type":"SecureString"}"""), cancellationToken);
        await SendAsync(client, EmulatorRequest.Post(identity, "lambda", "/2015-03-31/functions", $$$"""{"FunctionName":"resize-image","Runtime":"python3.13","Handler":"index.handler","Role":"arn:aws:iam::{{{Account}}}:role/any","Code":{"ZipFile":"{{{EmptyZip}}}"}}""", "application/json"), cancellationToken);
        var bucket = EmulatorRequest.Post(identity, "s3", "/uploads", $"<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>{Region}</LocationConstraint></CreateBucketConfiguration>", "application/xml");
        bucket.Method = HttpMethod.Put;
        await SendAsync(client, bucket, cancellationToken);

        HttpRequestMessage Json(string service, string target, string body) => EmulatorRequest.Post(identity, service, "/", body, "application/x-amz-json-1.1", target);
    }

    private static Task<string> CreateQueueAsync(HttpClient client, AwsEmulatorIdentity identity, string name, CancellationToken cancellationToken) =>
        SendAsync(client, EmulatorRequest.Post(identity, "sqs", "/", $$"""{"QueueName":"{{name}}"}""", "application/x-amz-json-1.0", "AmazonSQS.CreateQueue"), cancellationToken);

    private static Task<string> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken) => EmulatorRequest.SendAsync(client, request, cancellationToken);

    private static Task<ResourceEvent> WaitForRowAsync(DistributedApplication app, string service, string text, CancellationToken cancellationToken) =>
        app.ResourceNotifications.WaitForResourceAsync($"emulator-{service}", row => !row.Snapshot.IsHidden &&
            row.Snapshot.Properties.Any(property => property.Name == CustomResourceKnownProperties.Source && text.Equals(property.Value)), cancellationToken);

    private static async Task<string> ListAsync(DistributedApplication app, IResource emulator, CancellationToken cancellationToken)
    {
        var result = await app.Services.GetRequiredService<ResourceCommandService>().ExecuteCommandAsync(emulator, EmulatorInventory.CommandName, cancellationToken);
        await Assert.That(result.Success).IsTrue().Because(result.Message ?? "the command has to succeed");
        return result.Data!.Value;
    }
}
