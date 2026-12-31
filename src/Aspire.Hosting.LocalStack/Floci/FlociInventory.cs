using System.Collections.Immutable;
using System.Text.Json;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Floci;

/// <summary>Reads everything that Floci holds from its AWS Resource Explorer. It also returns the resources of other regions, which this leaves out.</summary>
internal static class FlociInventory
{
    internal static async Task<ImmutableArray<ServiceInventory>> ReadAsync(HttpClient client, AwsEmulatorIdentity identity, CancellationToken cancellationToken)
    {
        List<(EmulatorService Service, InventoryItem Item)> found = [];
        string? next = null;
        do
        {
            var body = next is null ? "{}" : JsonSerializer.Serialize(new { NextToken = next });
            var request = EmulatorRequest.Post(identity, "resource-explorer-2", "/ListResources", body, "application/json");
            var answer = await EmulatorRequest.SendAsync(client, request, cancellationToken).ConfigureAwait(false);
            using var page = JsonDocument.Parse(answer);
            found.AddRange(page.RootElement.GetProperty("Resources").EnumerateArray()
                .Select(static resource => (Arn: Arn.Parse(resource.GetProperty("Arn").GetString()), Type: resource.GetProperty("ResourceType").GetString()!))
                .Where(resource => resource.Arn.Region.Length == 0 || string.Equals(resource.Arn.Region, identity.Region, StringComparison.Ordinal))
                .Select(static resource => (Service: AwsServices.Find(resource.Arn.Service, resource.Arn.Region.Length > 0),
                    Item: new InventoryItem(resource.Type[(resource.Type.IndexOf(':', StringComparison.Ordinal) + 1)..], resource.Arn.Name, resource.Arn.Value)))
                .Where(resource => !IsMadeByFloci(resource.Item, identity.Region)));
            next = page.RootElement.TryGetProperty("NextToken", out var token) ? token.GetString() : null;
        }
        while (!string.IsNullOrEmpty(next));

        return [.. found.GroupBy(static resource => resource.Service, static resource => resource.Item).Select(static group => new ServiceInventory(group.Key, [.. group]))];
    }

    internal static ImmutableArray<QueueMessage> ReadMessages(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        return [.. document.RootElement.GetProperty("messages").EnumerateArray().Select(static message => new QueueMessage(message.GetProperty("MessageId").GetString()!, message.GetProperty("Body").GetString()!))];
    }

    /// <summary>Real AWS has the network parts and the event bus too. The bucket holds the code of Lambda functions.</summary>
    private static bool IsMadeByFloci(InventoryItem item, string region) => item.Kind switch
    {
        "internet-gateway" => item.Name is "igw-default",
        "route-table" => item.Name is "rtb-default",
        "security-group" => item.Name == $"sg-default-{region}",
        "subnet" => item.Name.StartsWith($"subnet-default-{region}-", StringComparison.Ordinal),
        "vpc" => item.Name == $"vpc-default-{region}",
        "event-bus" => item.Name is "default",
        "bucket" => item.Name == $"awslambda-{region}-tasks",
        _ => false,
    };

    private sealed record Arn(string Value, string Service, string Region, string Name)
    {
        internal static Arn Parse(string? value)
        {
            // arn:partition:service:region:account:resource, where the resource can start with its type.
            if (value?.Split(':', 6) is not [_, _, var service, var region, _, var resource])
            {
                throw new InvalidOperationException($"Floci returned '{value}' in place of an ARN.");
            }

            var name = resource[(resource.IndexOfAny(['/', ':']) + 1)..];
            return new Arn(value, service, region, service switch
            {
                "secretsmanager" when name.Length > "-AbCdEf".Length => name[..^"-AbCdEf".Length], // AWS adds a hyphen and six characters.
                "ssm" when name.Contains('/', StringComparison.Ordinal) => $"/{name}", // The ARN drops the first slash of a path.
                _ => name,
            });
        }
    }
}
