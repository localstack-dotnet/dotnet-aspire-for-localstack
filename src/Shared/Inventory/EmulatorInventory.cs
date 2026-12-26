using System.Collections.Immutable;
using System.Text;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>Lists what is inside an emulator, for the rows of the dashboard and for the command.</summary>
internal static class EmulatorInventory
{
    internal const string CommandName = "list-resources";

    /// <summary>Adds the command. The command line and AI agents can use it too.</summary>
    internal static void AddCommand<T>(IResourceBuilder<T> builder, string description) where T : ContainerResource, IEmulatorWithInventory =>
        builder.WithCommand(CommandName, "List resources", async context =>
        {
            // The dashboard disables the command until then. The command line and agents can call it all the same.
            if (!context.Services.GetRequiredService<ResourceNotificationService>().TryGetCurrentState(builder.Resource.Name, out var current) || current.Snapshot.HealthStatus is not HealthStatus.Healthy)
            {
                return CommandResults.Failure($"'{builder.Resource.Name}' is not ready.");
            }

            try
            {
                var inventory = await ReadAsync(builder.Resource, context.Services.GetRequiredService<IHttpClientFactory>(), context.CancellationToken).ConfigureAwait(false);
                return CommandResults.Success(string.Empty, ToMarkdown(inventory, builder.Resource.Region), CommandResultFormat.Markdown, displayImmediately: true);
            }
            catch (Exception failure) when (!context.CancellationToken.IsCancellationRequested)
            {
                return CommandResults.Failure($"The emulator could not list its resources: {failure.Message}");
            }
        }, new CommandOptions
        {
            Description = description,
            IconName = "TextBulletListSquareSearch",
            IsHighlighted = true,
            UpdateState = OnlyWhenHealthy,
        });

    /// <summary>Every service that holds something or could not be listed, by name.</summary>
    internal static async Task<ImmutableArray<ServiceInventory>> ReadAsync(IEmulatorWithInventory emulator, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        using var client = await emulator.ConnectAsync(clients, cancellationToken).ConfigureAwait(false);
        var inventory = await emulator.ReadInventoryAsync(client, cancellationToken).ConfigureAwait(false);
        return
        [
            .. inventory.Where(static service => service.Items.Length > 0 || service.Failure is not null)
                .Select(static service => service with { Items = [.. service.Items.OrderBy(static item => item.Name, StringComparer.Ordinal)] })
                .OrderBy(static service => service.Service.Key, StringComparer.Ordinal),
        ];
    }

    internal static ResourceCommandState OnlyWhenHealthy(UpdateCommandStateContext context) =>
        context.ResourceSnapshot.HealthStatus is HealthStatus.Healthy ? ResourceCommandState.Enabled : ResourceCommandState.Disabled;

    private static string ToMarkdown(ImmutableArray<ServiceInventory> inventory, string? region)
    {
        if (inventory.IsEmpty)
        {
            return region is null ? "The emulator holds no resources." : $"The emulator holds no resources in {region}.";
        }

        var text = new StringBuilder();
        foreach (var service in inventory)
        {
            text.Append("### ").AppendLine(service.Service.Title).AppendLine().AppendLine(service.Count(region)).AppendLine();
            foreach (var item in service.Items)
            {
                text.Append("- **").Append(service.NameOf(item)).Append("**").AppendLine(item.Address == item.Name ? string.Empty : $" `{item.Address}`");
            }

            if (service.Gap is { } gap)
            {
                text.AppendLine().AppendLine(gap);
            }

            text.AppendLine();
        }

        return text.ToString();
    }
}
