using System.Collections.Immutable;
using System.Text.Json;
using System.Xml.Linq;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Internal;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.LocalStack;

/// <summary>
/// Asks each AWS service of LocalStack for its resources. LocalStack has no listing of everything, and a request starts a
/// service that does not run yet. So this asks only what already runs.
/// </summary>
internal static class LocalStackInventory
{
    private static readonly ImmutableArray<Listing> Listings =
    [
        Json("dynamodb", "DynamoDB_20120810.ListTables", "TableNames", "LastEvaluatedTableName", "ExclusiveStartTableName", static table => new(table.GetString()!, table.GetString()!)),
        new("lambda",
            static (identity, page) => EmulatorRequest.Get(identity, "lambda", page is null ? "/2015-03-31/functions/" : $"/2015-03-31/functions/?Marker={Uri.EscapeDataString(page)}"),
            static answer => ReadJson(answer, "Functions", "NextMarker", static function => new(Text(function, "FunctionName"), Text(function, "FunctionArn")))),
        new("s3",
            static (identity, _) => EmulatorRequest.Get(identity, "s3", "/"),
            static answer => ReadXml(answer, "Bucket", static bucket => new(Text(bucket, "Name"), $"arn:aws:s3:::{Text(bucket, "Name")}"))),
        Json("secretsmanager", "secretsmanager.ListSecrets", "SecretList", "NextToken", "NextToken", static secret => new(Text(secret, "Name"), Text(secret, "ARN"))),
        new("sns",
            static (identity, page) => EmulatorRequest.Post(identity, "sns", "/",
                $"Action=ListTopics&Version=2010-03-31{(page is null ? string.Empty : $"&NextToken={Uri.EscapeDataString(page)}")}", "application/x-www-form-urlencoded"),
            static answer => ReadXml(answer, "member", static topic => new(LastPart(Text(topic, "TopicArn"), ':'), Text(topic, "TopicArn")))),
        Json("sqs", "AmazonSQS.ListQueues", "QueueUrls", "NextToken", "NextToken", static queue => new(LastPart(queue.GetString()!, '/'), queue.GetString()!)),
        Json("ssm", "AmazonSSM.DescribeParameters", "Parameters", "NextToken", "NextToken", static parameter => new(Text(parameter, "Name"), Text(parameter, "Name"))),
    ];

    internal static async Task<ImmutableArray<ServiceInventory>> ReadAsync(HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        var healthPage = await client.GetStringAsync(new Uri(Constants.LocalStackHealthPath, UriKind.Relative), cancellationToken).ConfigureAwait(false);
        using var health = JsonDocument.Parse(healthPage);
        var states = health.RootElement.GetProperty("services");
        List<ServiceInventory> inventory = [];
        foreach (var listing in Listings.Where(listing => states.TryGetProperty(listing.Key, out var state) && state.ValueEquals("running")))
        {
            var service = AwsServices.Find(listing.Key);
            try
            {
                var items = await ReadAllPagesAsync(client, identity, listing, cancellationToken).ConfigureAwait(false);
                inventory.Add(new ServiceInventory(service, [.. items.Select(item => new InventoryItem(service.Kind, item.Name, item.Address))]));
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                inventory.Add(new ServiceInventory(service, [], failure.Message));
            }
        }

        return [.. inventory];
    }

    internal static ImmutableArray<QueueMessage> ReadMessages(string answer) =>
        [.. XDocument.Parse(answer).Descendants().Where(static entry => entry.Name.LocalName is "Message").Select(static message => new QueueMessage(Text(message, "MessageId"), Text(message, "Body")))];

    private static async Task<List<Entry>> ReadAllPagesAsync(HttpClient client, AwsEmulatorIdentity identity, Listing listing, CancellationToken cancellationToken)
    {
        List<Entry> entries = [];
        string? next = null;
        do
        {
            var answer = await EmulatorRequest.SendAsync(client, listing.Request(identity, next), cancellationToken).ConfigureAwait(false);
            var page = listing.Read(answer);
            entries.AddRange(page.Entries);
            next = page.Next;
        }
        while (!string.IsNullOrEmpty(next));

        return entries;
    }

    private static Listing Json(string key, string target, string array, string next, string sendNext, Func<JsonElement, Entry> read) => new(key,
        (identity, page) => EmulatorRequest.Post(identity, key, "/", page is null ? "{}" : JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { [sendNext] = page }), "application/x-amz-json-1.1", target),
        answer => ReadJson(answer, array, next, read));

    /// <summary>Some services leave the array out when it is empty.</summary>
    private static Page ReadJson(string answer, string array, string next, Func<JsonElement, Entry> read)
    {
        using var document = JsonDocument.Parse(answer);
        return new Page(
            document.RootElement.TryGetProperty(array, out var entries) ? [.. entries.EnumerateArray().Select(read)] : [],
            document.RootElement.TryGetProperty(next, out var token) ? token.GetString() : null);
    }

    private static Page ReadXml(string answer, string element, Func<XElement, Entry> read)
    {
        var elements = XDocument.Parse(answer).Descendants().ToArray();
        return new Page([.. elements.Where(entry => entry.Name.LocalName == element).Select(read)], elements.FirstOrDefault(static entry => entry.Name.LocalName is "NextToken")?.Value);
    }

    private static string Text(JsonElement entry, string property) => entry.GetProperty(property).GetString()!;

    private static string Text(XElement entry, string child) => entry.Elements().First(element => element.Name.LocalName == child).Value;

    private static string LastPart(string address, char separator) => address[(address.AsSpan().LastIndexOf(separator) + 1)..];

    /// <param name="Key">The service on the health page, which is also its signing name.</param>
    /// <param name="Request">Asks for the first page, or for the page with the given token.</param>
    /// <param name="Read">Reads one page.</param>
    private sealed record Listing(string Key, Func<AwsEmulatorIdentity, string?, HttpRequestMessage> Request, Func<string, Page> Read);

    private sealed record Entry(string Name, string Address);

    private sealed record Page(ImmutableArray<Entry> Entries, string? Next);
}
