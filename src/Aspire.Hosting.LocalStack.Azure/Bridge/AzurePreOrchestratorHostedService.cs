using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzurePreOrchestratorHostedService
{
    internal const string AspireOrchestratorHostService = "Aspire.Hosting.Orchestrator.OrchestratorHostService";

    internal static void Add<TService>(IServiceCollection services) where TService : class, IHostedService
    {
        var orchestrator = services.SingleOrDefault(service =>
            service.ServiceType == typeof(IHostedService) && !service.IsKeyedService &&
            service.ImplementationType is { } type && type.Assembly == typeof(DistributedApplication).Assembly &&
            type.FullName == AspireOrchestratorHostService)
            ?? throw new InvalidOperationException("The Aspire orchestrator hosted service registration was not found.");

        // Generic Host finishes the StartingAsync phase, then invokes synchronous starts in registration order.
        services.Insert(services.IndexOf(orchestrator),
            ServiceDescriptor.Singleton<IHostedService>(provider => provider.GetRequiredService<TService>()));
    }
}
