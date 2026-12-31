using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Verifies Azure emulator composition, resource adoption, health checks, and late workload auto-wiring right before
/// Aspire's orchestrator starts DCP and Azure provisioning.
/// </summary>
internal sealed class AzurePreOrchestratorGuard(
    IDistributedApplicationBuilder builder,
    DistributedApplicationModel model,
    IOptions<HealthCheckServiceOptions> healthChecks) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var emulator = AzureCompositionGuard.SingleEnabledEmulatorOrThrow(model);

        if (emulator is null)
        {
            return Task.CompletedTask;
        }

        AzureBridge.AdoptGeneratedChildrenOfAdoptedResources(model);
        AzureCompositionGuard.EnsureAllEligibleResourcesAdoptedOrThrow(model, emulator);
        AzureAdoptedHealthCheckPostConfigure.RefuseUnknown(model, healthChecks.Value, emulator);
        AzureWorkloadAutoWire.WireAndInspectModel(builder, model, emulator);
        AzureWorkloadAutoWire.TakeLoginFromProgramsWithoutReference(model, emulator);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
