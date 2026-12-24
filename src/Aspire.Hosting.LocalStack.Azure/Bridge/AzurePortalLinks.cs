using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>Aspire links every deployment to the real Azure portal. A resource inside the emulator does not exist there.</summary>
internal sealed class AzurePortalLinks(ResourceNotificationService notifications) : BackgroundService
{
    /// <summary>Aspire adds the link again with each deployment.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var update in notifications.WatchAsync(stoppingToken).ConfigureAwait(false))
        {
            if (update.Snapshot.Urls.Any(IsPortal) && update.Resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>())
            {
                await notifications.PublishUpdateAsync(update.Resource, static snapshot => snapshot with { Urls = snapshot.Urls.RemoveAll(IsPortal) }).ConfigureAwait(false);
            }
        }
    }

    private static bool IsPortal(UrlSnapshot url) => url.Url.StartsWith("https://portal.azure.com/", StringComparison.OrdinalIgnoreCase);
}
