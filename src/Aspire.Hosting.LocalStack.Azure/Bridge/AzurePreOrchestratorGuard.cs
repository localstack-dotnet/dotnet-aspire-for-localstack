using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Verifies Azure emulator composition, resource adoption, and late workload auto-wiring right before
/// Aspire's orchestrator starts DCP and Azure provisioning.
/// </summary>
internal sealed class AzurePreOrchestratorGuard(
    IDistributedApplicationBuilder builder,
    DistributedApplicationModel model) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var emulator = AzureCompositionGuard.SingleEnabledEmulatorOrThrow(model);
        if (emulator is null)
        {
            return Task.CompletedTask;
        }

        AzureBridge.AdoptGeneratedChildrenOfAdoptedResources(model, emulator);
        AzureCompositionGuard.EnsureAllEligibleResourcesAdoptedOrThrow(model, emulator);
        AzureWorkloadAutoWire.WireAndInspectModel(builder, model, emulator);
        AzureWorkloadAutoWire.TakeLoginFromProgramsWithoutReference(model, emulator);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
