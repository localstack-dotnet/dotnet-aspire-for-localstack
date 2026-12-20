using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Cleans up per-run temporary CA bundle directories created for enabled <see cref="FlociAzureResource"/> instances
/// when the AppHost stops.
/// </summary>
internal sealed class FlociAzureCaBundleLifetime(DistributedApplicationModel model) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var floci in model.Resources.OfType<FlociAzureResource>())
        {
            floci.CleanupScopedCaBundleDirectory();
        }

        return Task.CompletedTask;
    }
}
