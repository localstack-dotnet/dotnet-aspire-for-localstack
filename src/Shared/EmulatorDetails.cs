using System.Collections.Immutable;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>
/// Shows in the dashboard which emulator a row is: its vendor and cloud, and once it is ready its version, whether it is
/// activated, its address for containers and the services it has to run. Both packages compile this file.
/// </summary>
internal static partial class EmulatorDetails
{
    /// <param name="builder">The emulator.</param>
    /// <param name="typeName">The vendor and the cloud, in place of "Container".</param>
    /// <param name="edge">The emulator's main endpoint.</param>
    /// <param name="httpClientName">The client of the emulator's health check.</param>
    /// <param name="infoPath">The path where the emulator describes itself.</param>
    /// <param name="requiredServices">The names of the services that have to run before the emulator is ready.</param>
    internal static void Show<T>(
        IResourceBuilder<T> builder, string typeName, EndpointReference edge, string httpClientName, string infoPath, Func<ImmutableArray<string>>? requiredServices = null)
        where T : ContainerResource =>
        builder.WithResourceTypeDisplayName(typeName).OnResourceReady((resource, ready, cancellationToken) =>
        {
            // Aspire holds waiting apps until this handler returns, so it does not wait for the emulator's answer.
            _ = PublishAsync(resource, ready.Services, edge.EndpointAnnotation, httpClientName, infoPath, requiredServices?.Invoke() ?? [], cancellationToken);
            return Task.CompletedTask;
        });

    private static async Task PublishAsync(
        ContainerResource emulator, IServiceProvider services, EndpointAnnotation edge, string httpClientName, string infoPath,
        ImmutableArray<string> requiredServices, CancellationToken cancellationToken)
    {
        List<ResourcePropertySnapshot> details =
        [
            Detail(3, "container-address", "Address for containers",
                new EndpointReference(emulator, edge, KnownNetworkIdentifiers.DefaultAspireContainerNetwork).Url),
        ];

        if (!requiredServices.IsEmpty)
        {
            details.Add(Detail(2, "required-services", "Required services", string.Join(", ", requiredServices)));
        }

        try
        {
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(httpClientName);
            var hostUrl = new EndpointReference(emulator, edge, KnownNetworkIdentifiers.LocalhostNetwork).Url;
            var answer = await client.GetStringAsync(new Uri(new Uri(hostUrl), infoPath), cancellationToken).ConfigureAwait(false);
            using var info = JsonDocument.Parse(answer);
            details.Add(Detail(0, "version", "Version", info.RootElement.GetProperty("version").GetString()));

            if (info.RootElement.TryGetProperty("is_license_activated", out var activated))
            {
                details.Add(Detail(1, "activated", "Activated", activated.GetBoolean() ? "Yes" : "No"));
            }
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            LogVersionUnknown(services.GetRequiredService<ResourceLoggerService>().GetLogger(emulator), failure.Message);
        }

        await services.GetRequiredService<ResourceNotificationService>().PublishUpdateAsync(emulator, snapshot => snapshot with
        {
            Properties = [.. snapshot.Properties.Where(property => details.TrueForAll(detail => detail.Name != property.Name)), .. details],
        }).ConfigureAwait(false);
    }

    /// <summary>The dashboard shows only the first details and sorts by name when they have no order.</summary>
    private static ResourcePropertySnapshot Detail(int order, string name, string displayName, string? value) =>
        new($"emulator.{name}", value) { DisplayName = displayName, IsHighlighted = true, SortOrder = order };

    [LoggerMessage(Level = LogLevel.Warning, Message = "The version of the emulator is not shown, because it could not be read: {Reason}")]
    private static partial void LogVersionUnknown(ILogger logger, string reason);
}
