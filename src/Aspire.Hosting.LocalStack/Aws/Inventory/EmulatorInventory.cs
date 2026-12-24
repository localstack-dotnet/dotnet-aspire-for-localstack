using System.Collections.Immutable;
using System.Text;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>Lists what is inside an AWS emulator, for the rows of the dashboard and for the command.</summary>
internal static class EmulatorInventory
{
    internal const string CommandName = "list-resources";

    /// <summary>Adds the command. The command line and AI agents can use it too.</summary>
    internal static void AddCommand<T>(IResourceBuilder<T> builder) where T : ContainerResource, IAwsEmulatorBackend
    {
        if (!builder.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            return;
        }

        builder.WithCommand(CommandName, "List resources", async context =>
        {
            try
            {
                var inventory = await ReadAsync(builder.Resource, context.Services.GetRequiredService<IHttpClientFactory>(), context.CancellationToken).ConfigureAwait(false);
                return CommandResults.Success(string.Empty, ToMarkdown(inventory, builder.Resource.Identity.Region), CommandResultFormat.Markdown, displayImmediately: true);
            }
            catch (Exception failure) when (!context.CancellationToken.IsCancellationRequested)
            {
                return CommandResults.Failure($"The emulator could not list its resources: {failure.Message}");
            }
        }, new CommandOptions
        {
            Description = "Shows the AWS resources inside the emulator, by service.",
            IconName = "TextBulletListSquareSearch",
            IsHighlighted = true,
            UpdateState = static context => context.ResourceSnapshot.HealthStatus is HealthStatus.Healthy ? ResourceCommandState.Enabled : ResourceCommandState.Disabled,
        });
    }

    /// <summary>Every service that holds something or could not be listed, by name.</summary>
    internal static async Task<ImmutableArray<ServiceInventory>> ReadAsync(IAwsEmulatorBackend emulator, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        using var client = Connect(emulator, clients);
        var inventory = await emulator.ReadInventoryAsync(client, cancellationToken).ConfigureAwait(false);
        return
        [
            .. inventory.Where(static service => service.Items.Length > 0 || service.Failure is not null)
                .Select(static service => service with { Items = [.. service.Items.OrderBy(static item => item.Name, StringComparer.Ordinal)] })
                .OrderBy(static service => service.Service.Key, StringComparer.Ordinal),
        ];
    }

    internal static HttpClient Connect(IAwsEmulatorBackend emulator, IHttpClientFactory clients)
    {
        var client = clients.CreateClient(AwsEmulatorHealthClient.ClientName);
        client.BaseAddress = new Uri(new EndpointReference(emulator, emulator.Edge.EndpointAnnotation, KnownNetworkIdentifiers.LocalhostNetwork).Url);
        return client;
    }

    private static string ToMarkdown(ImmutableArray<ServiceInventory> inventory, string region)
    {
        if (inventory.IsEmpty)
        {
            return $"The emulator holds no resources in {region}.";
        }

        var text = new StringBuilder();
        foreach (var service in inventory)
        {
            text.Append("### ").AppendLine(service.Service.Title).AppendLine().AppendLine(service.Count(region)).AppendLine();
            foreach (var item in service.Items)
            {
                text.Append("- **").Append(service.NameOf(item)).Append("**").AppendLine(item.Address == item.Name ? string.Empty : $" `{item.Address}`");
            }

            text.AppendLine();
        }

        return text.ToString();
    }
}
