using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>Reads the image that Aspire will start, after everybody has changed it. That image decides about the token.</summary>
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
        foreach (var emulator in model.Resources.OfType<IActivatedLocalStack>())
        {
            emulator.TryGetContainerImageName(out var reference);
            emulator.Activation.PreparedImageReference = reference;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
