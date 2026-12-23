#pragma warning disable // SPIKE: throwaway code, not for merging.
using System.IO.Compression;
using System.Text;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.S3;
using Amazon.SQS;
using Amazon.SimpleNotificationService;

var app = WebApplication.CreateBuilder(args).Build();
using var sqs = new AmazonSQSClient();
using var http = new HttpClient();
var endpoint = Environment.GetEnvironmentVariable("AWS_ENDPOINT_URL")!;

// The two resources that appear later, on request. The secret opens a service that held nothing before.
app.MapPost("/more", async () =>
{
    await sqs.CreateQueueAsync("returns");
    await SendAsync("secretsmanager", "/", """{"Name":"payment-api-key","SecretString":"not-a-secret","ClientRequestToken":"11111111-1111-1111-1111-111111111111"}""", "secretsmanager.CreateSecret");
    return Results.Ok();
});
// For the noise and load check.
app.MapPost("/many/{count:int}", async (int count) =>
{
    foreach (var index in Enumerable.Range(1, count))
    {
        await sqs.CreateQueueAsync($"tenant-{index:000}-events");
    }

    return Results.Ok();
});
app.MapPost("/delete", async () => await sqs.DeleteQueueAsync((await sqs.GetQueueUrlAsync("returns")).QueueUrl) is null ? Results.Problem() : Results.Ok());

app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    await Task.Delay(TimeSpan.FromSeconds(5));
    await sqs.CreateQueueAsync("orders");
    await sqs.CreateQueueAsync("invoices");
    using var tables = new AmazonDynamoDBClient();
    await tables.CreateTableAsync(new CreateTableRequest
    {
        TableName = "customers", BillingMode = BillingMode.PAY_PER_REQUEST,
        AttributeDefinitions = [new("id", ScalarAttributeType.S)], KeySchema = [new("id", KeyType.HASH)],
    });
    using var buckets = new AmazonS3Client(new AmazonS3Config { ForcePathStyle = true });
    await buckets.PutBucketAsync("uploads");
    using var topics = new AmazonSimpleNotificationServiceClient();
    await topics.CreateTopicAsync("order-events");
    using var zip = new MemoryStream();
    using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
    {
        using var file = new StreamWriter(archive.CreateEntry("index.py").Open());
        file.Write("def handler(event, context): return 'ok'");
    }

    await SendAsync("lambda", "/2015-03-31/functions", $$$"""{"FunctionName":"resize-image","Runtime":"python3.13","Handler":"index.handler","Role":"arn:aws:iam::000000000000:role/spike","Code":{"ZipFile":"{{{Convert.ToBase64String(zip.ToArray())}}}"}}""", null);
    app.Logger.LogInformation("Created two queues, a table, a bucket, a topic and a function");
}).ContinueWith(task => app.Logger.LogError(task.Exception, "Creation failed"), TaskContinuationOptions.OnlyOnFaulted));

await app.RunAsync();

// Two services without a client package in this repository.
async Task SendAsync(string service, string path, string body, string? target)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint + path) { Content = new StringContent(body) { Headers = { ContentType = new(target is null ? "application/json" : "application/x-amz-json-1.1") } } };
    request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential=test/20260101/us-east-1/{service}/aws4_request, SignedHeaders=host, Signature=0");
    if (target is not null)
    {
        request.Headers.TryAddWithoutValidation("X-Amz-Target", target);
    }

    using var response = await http.SendAsync(request);
    app.Logger.LogInformation("{Service} answered {Status}", service, (int)response.StatusCode);
    response.EnsureSuccessStatusCode();
}
