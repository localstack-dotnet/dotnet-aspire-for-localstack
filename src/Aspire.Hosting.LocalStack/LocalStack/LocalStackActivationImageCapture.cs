using Aspire.Hosting.ApplicationModel;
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
        // Aspire registers its orchestrator before integrations can register hosted services.
        // Prepend the synchronous capture so DCP preparation cannot start first, even with concurrent startup.
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(provider => provider.GetRequiredService<LocalStackActivationImageCapture>()));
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
