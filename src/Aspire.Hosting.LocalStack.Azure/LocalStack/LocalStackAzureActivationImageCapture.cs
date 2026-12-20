using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

internal sealed class LocalStackAzureActivationImageCapture(DistributedApplicationModel model) : IHostedService
{
    internal static void Register(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(LocalStackAzureActivationImageCapture)))
        {
            return;
        }

        services.AddSingleton<LocalStackAzureActivationImageCapture>();
        AzurePreOrchestratorHostedService.Add<LocalStackAzureActivationImageCapture>(services);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var resource in model.Resources.OfType<LocalStackAzureResource>())
        {
            resource.TryGetContainerImageName(out var reference);
            resource.PreparedImageReference = reference;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
