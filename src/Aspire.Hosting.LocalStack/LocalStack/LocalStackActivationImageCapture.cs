using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal sealed class LocalStackActivationImageCapture(DistributedApplicationModel model) : IHostedService
{
    internal static void Register(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(LocalStackActivationImageCapture)))
        {
            return;
        }

        services.AddSingleton<LocalStackActivationImageCapture>();
        PreOrchestratorHostedService.Add<LocalStackActivationImageCapture>(services);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Every StartingAsync has completed; no resource allocation or restart updates this snapshot.
        foreach (var resource in model.Resources.OfType<LocalStackResource>())
        {
            resource.TryGetContainerImageName(out var reference);
            resource.PreparedImageReference = reference;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
