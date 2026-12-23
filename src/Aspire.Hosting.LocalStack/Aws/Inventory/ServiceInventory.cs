using System.Collections.Immutable;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>One resource inside the emulator. The address is its ARN or its URL.</summary>
internal sealed record InventoryItem(string Kind, string Name, string Address);

/// <summary>What one service holds, or why it could not be listed.</summary>
internal sealed record ServiceInventory(AwsService Service, ImmutableArray<InventoryItem> Items, string? Failure = null)
{
    /// <summary>For example "2 queues in eu-central-1", or the reason why the service could not be listed.</summary>
    internal string Count(string region)
    {
        if (Failure is not null)
        {
            return $"Could not be listed: {Failure}";
        }

        var kind = Items.All(item => item.Kind == Service.Kind) ? Service.Kind : "resource";
        return $"{Items.Length} {kind}{(Items.Length == 1 ? string.Empty : "s")}{(Service.IsRegional ? $" in {region}" : string.Empty)}";
    }

    internal string CountWithNames(string region) => Items.IsEmpty ? Count(region) : $"{Count(region)}: {string.Join(", ", Items.Select(NameOf))}";

    /// <summary>Names the kind too when the title of the service does not already say it.</summary>
    internal string NameOf(InventoryItem item) => item.Kind == Service.Kind ? item.Name : $"{item.Name} ({item.Kind})";
}
