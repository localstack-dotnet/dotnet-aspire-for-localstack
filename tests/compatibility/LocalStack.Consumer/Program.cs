using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (args.Length != 1)
{
    return 2;
}

var loadedAssembly = typeof(LocalStackResource).Assembly.Location;
var content = await File.ReadAllBytesAsync(loadedAssembly);
var loadedHash = Convert.ToHexString(SHA256.HashData(content));

if (!string.Equals(loadedHash, args[0], StringComparison.OrdinalIgnoreCase))
{
    return 3;
}

var builder = DistributedApplication.CreateBuilder([]);

// Disabled by configuration: the entry point still returns a builder.
builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
var disabled = builder.AddLocalStack("disabled");

if (disabled is null || disabled.Resource.IsEnabled)
{
    return 4;
}

// Disabled by callback option: fluent methods stay safe no-ops.
var disabledByOption = builder.AddLocalStack("disabled-option", options => options.WithEnabled(false));

if (disabledByOption is null || disabledByOption.Resource.IsEnabled
    || !ReferenceEquals(disabledByOption.WithLegacyRuntime(), disabledByOption)
    || !ReferenceEquals(disabledByOption.WithDockerSocket(), disabledByOption))
{
    return 4;
}

disabledByOption.WithEagerServices(AwsEmulatorService.Sqs);

var parameter = builder.AddParameter("activation", () => "synthetic-consumer-probe", secret: true);
var enabled = builder.AddLocalStack("enabled", options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test"))
    .WithLegacyRuntime()
    .WithAuthToken(parameter)
    .WithDockerSocket()
    .WithLifetime(ContainerLifetime.Session)
    .WithLogLevel(LogLevel.Information)
    .WithEnvironment("CONSUMER_PROBE", "1");
enabled.WithEagerServices(AwsEmulatorService.Sqs);

if (!enabled.Resource.IsEnabled)
{
    return 5;
}

var worker = builder.AddExecutable("worker", "dotnet", ".", "--version")
    .WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk);
var contained = builder.AddExecutable("contained", "dotnet", ".", "--version")
    .WithAwsConnectionStyle(AwsConnectionStyle.Contained);

if (!ReferenceEquals(worker.WithReference(enabled), worker)
    || !ReferenceEquals(worker.WithReference(disabled), worker)
    || !ReferenceEquals(worker.WithReference(disabledByOption), worker))
{
    return 6;
}

if (worker.Resource.Annotations.OfType<WaitAnnotation>().Count(wait => ReferenceEquals(wait.Resource, enabled.Resource)) != 1
    || worker.Resource.Annotations.OfType<WaitAnnotation>().Any(wait => ReferenceEquals(wait.Resource, disabled.Resource) || ReferenceEquals(wait.Resource, disabledByOption.Resource))
    || worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>().Any(rel => ReferenceEquals(rel.Resource, disabled.Resource) || ReferenceEquals(rel.Resource, disabledByOption.Resource)))
{
    return 7;
}

await using var app = builder.Build();
var model = app.Services.GetRequiredService<DistributedApplicationModel>();

if (model.Resources.Any(resource => ReferenceEquals(resource, disabled.Resource) || ReferenceEquals(resource, disabledByOption.Resource)))
{
    return 8;
}

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
await app.StartAsync(timeout.Token);

var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
await notifications.WaitForResourceHealthyAsync("enabled", timeout.Token);

var workerState = await notifications.WaitForResourceAsync("worker",
    update => Enumerable.Contains(KnownResourceStates.TerminalStates, update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal)
        || string.Equals(update.Snapshot.State?.Text, KnownResourceStates.Running, StringComparison.Ordinal),
    timeout.Token);
var containedState = await notifications.WaitForResourceAsync("contained",
    update => Enumerable.Contains(KnownResourceStates.TerminalStates, update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal)
        || string.Equals(update.Snapshot.State?.Text, KnownResourceStates.Running, StringComparison.Ordinal),
    timeout.Token);

var endpoint = new Uri(enabled.Resource.PrimaryEndpoint.Url);
var isLoopback = string.Equals(endpoint.Host, "localhost", StringComparison.OrdinalIgnoreCase)
    || (IPAddress.TryParse(endpoint.Host, out var ip) && IPAddress.IsLoopback(ip));

if (!string.Equals(endpoint.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) || !isLoopback)
{
    return 9;
}

var workerEnv = workerState.Snapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
    .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
var containedEnv = containedState.Snapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
    .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
var expectedEndpoint = endpoint.ToString().TrimEnd('/');

if (workerEnv.GetValueOrDefault("LocalStack__UseLocalStack") != "False"
    || !workerEnv.TryGetValue("AWS_ENDPOINT_URL", out var workerEndpoint)
    || workerEndpoint.TrimEnd('/') != expectedEndpoint
    || workerEnv.GetValueOrDefault("AWS_REGION") != "us-east-1"
    || containedEnv.GetValueOrDefault("LocalStack__UseLocalStack") != "False"
    || containedEnv.Keys.Any(key => key.StartsWith("AWS_ENDPOINT_URL", StringComparison.Ordinal)))
{
    return 10;
}

const string payload = "localstack-consumer-roundtrip";
var queueName = "consumer-probe-" + Guid.NewGuid().ToString("N")[..12];
using var sqs = new AmazonSQSClient(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig
{
    ServiceURL = endpoint.ToString(),
    AuthenticationRegion = "us-east-1",
    MaxErrorRetry = 0,
});
var created = await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = queueName }, timeout.Token);
await sqs.SendMessageAsync(new SendMessageRequest
{
    QueueUrl = created.QueueUrl,
    MessageBody = payload,
}, timeout.Token);
var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
{
    QueueUrl = created.QueueUrl,
    MaxNumberOfMessages = 1,
    WaitTimeSeconds = 5,
}, timeout.Token);

if (received.Messages.Count != 1 || !string.Equals(received.Messages[0].Body, payload, StringComparison.Ordinal))
{
    return 11;
}

Console.WriteLine("ROUNDTRIP_OK");
Console.WriteLine("ABI_OK");
return 0;
