using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Verifies Azure emulator composition and resource adoption right before Aspire's orchestrator starts
/// DCP and Azure provisioning.
/// </summary>
internal sealed class AzurePreOrchestratorGuard(DistributedApplicationModel model) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var emulator = AzureCompositionGuard.SingleEnabledEmulatorOrThrow(model);
        if (emulator is null)
        {
            return Task.CompletedTask;
        }

        AzureCompositionGuard.EnsureAllEligibleResourcesAdoptedOrThrow(model, emulator);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
