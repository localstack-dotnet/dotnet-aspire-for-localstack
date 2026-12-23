#pragma warning disable // SPIKE: throwaway code, not for merging.
using System.Collections.Immutable;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Amazon.Runtime;
using Amazon.Runtime.Internal.Auth;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Floci;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>One row per AWS service below the emulator. Hidden until the service holds something.</summary>
internal sealed class EmulatorServiceResource(string name, IResource parent) : Resource(name), IResourceWithParent
{
    public IResource Parent { get; } = parent;
}

internal sealed record InventoryItem(string Service, string Name, string Id);

/// <summary>How to ask one service for its resources. Adding a service is adding one of these lines.</summary>
internal sealed record ServiceListing(
    string Key, string Title, string One, string Many, string Icon, string SigningName, string Items, string? Target = null, string? Query = null, string? Path = null, string? Id = null);

internal static class EmulatorInventory
{
    // Items: the JSON array (or XML element) that holds the resources. Id: the property of one entry; null when the entry is the id.
    private static readonly ServiceListing[] Services =
    [
        new("sqs", "SQS", "queue", "queues", "MailInbox", "sqs", "QueueUrls", Target: "AmazonSQS.ListQueues"),
        new("dynamodb", "DynamoDB", "table", "tables", "Table", "dynamodb", "TableNames", Target: "DynamoDB_20120810.ListTables"),
        new("s3", "S3", "bucket", "buckets", "Archive", "s3", "Bucket/Name", Path: "/"),
        new("sns", "SNS", "topic", "topics", "Megaphone", "sns", "member/TopicArn", Query: "Action=ListTopics&Version=2010-03-31"),
        new("lambda", "Lambda", "function", "functions", "Flash", "lambda", "Functions", Path: "/2015-03-31/functions/", Id: "FunctionArn"),
        new("events", "EventBridge", "rule", "rules", "CalendarClock", "events", "Rules", Target: "AWSEvents.ListRules", Id: "Arn"),
        new("secretsmanager", "Secrets Manager", "secret", "secrets", "Key", "secretsmanager", "SecretList", Target: "secretsmanager.ListSecrets", Id: "ARN"),
        new("ssm", "Parameter Store", "parameter", "parameters", "Options", "ssm", "Parameters", Target: "AmazonSSM.DescribeParameters", Id: "Name"),
        new("kinesis", "Kinesis", "stream", "streams", "DataLine", "kinesis", "StreamNames", Target: "Kinesis_20131202.ListStreams"),
        new("stepfunctions", "Step Functions", "state machine", "state machines", "Flowchart", "states", "stateMachines", Target: "AWSStepFunctions.ListStateMachines", Id: "stateMachineArn"),
        new("logs", "CloudWatch Logs", "log group", "log groups", "TextBulletListSquare", "logs", "logGroups", Target: "Logs_20140328.DescribeLogGroups", Id: "logGroupName"),
    ];

    // Resource Explorer names two services differently from LocalStack's health page.
    private static string Key(string service) => service switch { "states" => "stepfunctions", _ => service };

    internal static void Add<T>(IResourceBuilder<T> emulator) where T : Resource, IAwsEmulatorBackend
    {
        var builder = emulator.ApplicationBuilder;
        var config = builder.Configuration.GetSection("InventorySpike");
        var view = config["View"] ?? "rows"; // rows | details | command
        var last = ImmutableArray<InventoryItem>.Empty;
        var rows = new Dictionary<string, EmulatorServiceResource>();
        if (view == "rows")
        {
            foreach (var service in Services)
            {
                var row = new EmulatorServiceResource($"{emulator.Resource.Name}-{service.Key}", emulator.Resource);
                rows[service.Key] = row;
                builder.AddResource(row).ExcludeFromManifest().WithDisplayOrder(-1).WithTags($"inside {emulator.Resource.Name}").WithInitialState(new CustomResourceSnapshot
                {
                    ResourceType = "AWS " + service.Title, Properties = [], IsHidden = true, IconName = service.Icon,
                });
            }
        }

        emulator.WithCommand("list-resources", "List resources", async context =>
        {
            var items = await ListAsync(emulator.Resource, context.ServiceProvider, config["Source"], context.CancellationToken);
            return CommandResults.Success("", Markdown(items), CommandResultFormat.Markdown, true);
        }, new CommandOptions { IconName = "TextBulletListSquareSearch", IsHighlighted = true });

        var started = 0;
        emulator.OnResourceReady((resource, ready, cancellationToken) =>
        {
            if (view == "command" || Interlocked.Exchange(ref started, 1) == 1)
            {
                return Task.CompletedTask;
            }

            var stop = ready.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            _ = Task.Run(async () =>
            {
                var notifications = ready.Services.GetRequiredService<ResourceNotificationService>();
                var logger = ready.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InventorySpike");
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.GetValue("Seconds", 5)));
                do
                {
                    try
                    {
                        var items = await ListAsync(resource, ready.Services, config["Source"], stop);
                        if (items.SequenceEqual(last))
                        {
                            continue;
                        }

                        last = items;
                        await (view == "rows" ? PublishRowsAsync(notifications, rows, items) : PublishDetailsAsync(notifications, resource, items));
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException || !stop.IsCancellationRequested)
                    {
                        logger.LogWarning("Listing failed: {Reason}", failure.Message);
                    }
                }
                while (await timer.WaitForNextTickAsync(stop));
            }, stop);
            return Task.CompletedTask;
        });
    }

    private static async Task PublishRowsAsync(ResourceNotificationService notifications, Dictionary<string, EmulatorServiceResource> rows, ImmutableArray<InventoryItem> items)
    {
        foreach (var service in Services)
        {
            var mine = items.Where(item => item.Service == service.Key).ToArray();
            await notifications.PublishUpdateAsync(rows[service.Key], snapshot => snapshot with
            {
                IsHidden = mine.Length == 0,
                Properties = [new(CustomResourceKnownProperties.Source, $"{Count(service, mine.Length)}: {string.Join(", ", mine.Select(item => item.Name))}"), .. mine.Select((item, index) => new ResourcePropertySnapshot($"item.{item.Name}", item.Id) { DisplayName = item.Name, IsHighlighted = true, SortOrder = index })],
            });
        }
    }

    private static Task PublishDetailsAsync(ResourceNotificationService notifications, IResource emulator, ImmutableArray<InventoryItem> items) =>
        notifications.PublishUpdateAsync(emulator, snapshot => snapshot with
        {
            Properties =
            [
                .. snapshot.Properties.Where(property => !property.Name.StartsWith("inventory.", StringComparison.Ordinal)),
                .. Services.Select((service, index) => (service, index, mine: items.Where(item => item.Service == service.Key).ToArray())).Where(entry => entry.mine.Length > 0)
                    .Select(entry => new ResourcePropertySnapshot($"inventory.{entry.service.Key}", string.Join(", ", entry.mine.Select(item => item.Name)))
                    {
                        DisplayName = $"{entry.service.Title}: {Count(entry.service, entry.mine.Length)}", IsHighlighted = true, SortOrder = 10 + entry.index,
                    }),
            ],
        });

    private static string Count(ServiceListing service, int count) => $"{count} {(count == 1 ? service.One : service.Many)}";

    private static string Markdown(ImmutableArray<InventoryItem> items) => items.IsEmpty ? "The emulator holds no resources." : string.Join("\n\n", Services
        .Select(service => (service, mine: items.Where(item => item.Service == service.Key).ToArray())).Where(entry => entry.mine.Length > 0)
        .Select(entry => $"### {entry.service.Title}: {Count(entry.service, entry.mine.Length)}\n\n" + string.Join("\n", entry.mine.Select(item => $"- **{item.Name}** `{item.Id}`"))));

    private static async Task<ImmutableArray<InventoryItem>> ListAsync(IAwsEmulatorBackend emulator, IServiceProvider services, string? source, CancellationToken cancellationToken)
    {
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(AwsEmulatorHealthClient.ClientName);
        client.BaseAddress = new Uri(new EndpointReference(emulator, emulator.Edge.EndpointAnnotation, KnownNetworkIdentifiers.LocalhostNetwork).Url);
        var items = emulator is FlociAwsResource && source != "services"
            ? await ListWithResourceExplorerAsync(client, emulator.Identity, cancellationToken)
            : await ListEachServiceAsync(client, emulator.Identity, cancellationToken);
        return [.. items.OrderBy(item => item.Service, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.Ordinal)];
    }

    /// <summary>Floci: one request returns everything.</summary>
    private static async Task<List<InventoryItem>> ListWithResourceExplorerAsync(HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        List<InventoryItem> items = [];
        string? next = null;
        do
        {
            var body = next is null ? "{}" : JsonSerializer.Serialize(new { NextToken = next });
            using var answer = JsonDocument.Parse(await SendAsync(client, identity, "resource-explorer-2", HttpMethod.Post, "/ListResources", body, "application/json", null, cancellationToken));
            items.AddRange(answer.RootElement.GetProperty("Resources").EnumerateArray().Select(entry => Item(Key(entry.GetProperty("Service").GetString()!), entry.GetProperty("Arn").GetString()!)));
            next = answer.RootElement.TryGetProperty("NextToken", out var token) ? token.GetString() : null;
        }
        while (!string.IsNullOrEmpty(next));
        return items;
    }

    /// <summary>LocalStack: ask only the services that already run, because a listing starts a service that does not.</summary>
    private static async Task<List<InventoryItem>> ListEachServiceAsync(HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        using var health = JsonDocument.Parse(await client.GetStringAsync("/_localstack/health", cancellationToken));
        var states = health.RootElement.GetProperty("services");
        List<InventoryItem> items = [];
        foreach (var service in Services.Where(service => states.TryGetProperty(service.Key, out var state) && state.GetString() == "running"))
        {
            var text = service switch
            {
                { Target: { } target } => await SendAsync(client, identity, service.SigningName, HttpMethod.Post, "/", "{}", "application/x-amz-json-1.1", target, cancellationToken),
                { Query: { } query } => await SendAsync(client, identity, service.SigningName, HttpMethod.Post, "/", query, "application/x-www-form-urlencoded", null, cancellationToken),
                _ => await SendAsync(client, identity, service.SigningName, HttpMethod.Get, service.Path!, "", null, null, cancellationToken),
            };
            items.AddRange(Read(service, text).Select(id => Item(service.Key, id)));
        }

        return items;
    }

    private static IEnumerable<string> Read(ServiceListing service, string text)
    {
        if (text.StartsWith('<'))
        {
            var names = service.Items.Split('/');
            return [.. XDocument.Parse(text).Descendants().Where(element => element.Name.LocalName == names[1] && element.Parent?.Name.LocalName == names[0]).Select(element => element.Value)];
        }

        using var answer = JsonDocument.Parse(text);
        return answer.RootElement.TryGetProperty(service.Items, out var entries)
            ? [.. entries.EnumerateArray().Select(entry => service.Id is null ? entry.GetString()! : entry.GetProperty(service.Id).GetString()!)]
            : [];
    }

    private static InventoryItem Item(string service, string id) => new(service, id[(id.LastIndexOfAny(['/', ':']) + 1)..], id);

    /// <summary>An AWS request signed with AWSSDK.Core, without a client package for the service.</summary>
    private static async Task<string> SendAsync(HttpClient client, AwsEmulatorIdentity identity, string signingName, HttpMethod method, string path, string body, string? contentType, string? target, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        using var request = new HttpRequestMessage(method, path);
        if (contentType is not null)
        {
            request.Content = new StringContent(body) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } };
        }

        SortedDictionary<string, string> headers = new(StringComparer.Ordinal) { ["host"] = client.BaseAddress!.Authority, ["x-amz-content-sha256"] = hash, ["x-amz-date"] = stamp };
        if (target is not null)
        {
            headers["x-amz-target"] = target;
        }

        if (identity.SessionToken is { } token)
        {
            headers["x-amz-security-token"] = token;
        }

        var signed = string.Join(';', headers.Keys);
        var canonical = $"{method.Method}\n{path}\n\n{string.Concat(headers.Select(header => $"{header.Key}:{header.Value}\n"))}\n{signed}\n{hash}";
        var signature = AWS4Signer.ComputeSignature(new ImmutableCredentials(identity.AccessKeyId, identity.SecretAccessKey, identity.SessionToken), identity.Region, now, signingName, signed, canonical);
        foreach (var header in headers.Where(header => header.Key != "host"))
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        request.Headers.TryAddWithoutValidation("Authorization", signature.ForAuthorizationHeader);
        using var response = await client.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return response.IsSuccessStatusCode ? text : throw new HttpRequestException($"{signingName} answered {(int)response.StatusCode}: {text[..Math.Min(200, text.Length)]}");
    }
}
