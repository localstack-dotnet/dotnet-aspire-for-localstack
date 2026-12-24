using System.Collections.Immutable;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>One resource inside the emulator. The address is its ARN or its URL.</summary>
internal sealed record InventoryItem(string Kind, string Name, string Address);

/// <summary>What one service holds. With a failure, the items are what could be listed all the same.</summary>
internal sealed record ServiceInventory(EmulatorService Service, ImmutableArray<InventoryItem> Items, string? Failure = null)
{
    /// <summary>For example "2 queues in eu-central-1", or the reason why the service could not be listed.</summary>
    internal string Count(string? region)
    {
        if (Failure is not null && Items.IsEmpty)
        {
            return $"Could not be listed: {Failure}";
        }

        var kind = Items.All(item => item.Kind == Service.Kind) ? Service.Kind : "resource";
        return $"{Items.Length} {kind}{(Items.Length == 1 ? string.Empty : "s")}{(Service.IsRegional ? $" in {region}" : string.Empty)}";
    }

    internal string CountWithNames(string? region)
    {
        var gap = Gap is null ? string.Empty : $". {Gap}";
        return Items.IsEmpty ? Count(region) : $"{Count(region)}: {string.Join(", ", Items.Select(NameOf))}{gap}";
    }

    internal string? Gap => Failure is null || Items.IsEmpty ? null : $"Not everything could be listed: {Failure}";

    /// <summary>Names the kind too when the title of the service does not already say it.</summary>
    internal string NameOf(InventoryItem item) => item.Kind == Service.Kind ? item.Name : $"{item.Name} ({item.Kind})";
}
