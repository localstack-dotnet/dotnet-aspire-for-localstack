using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzureCompositionGuard
{
    internal static IAzureEmulatorBackend? SingleEnabledEmulatorOrThrow(DistributedApplicationModel model)
    {
        IAzureEmulatorBackend[] enabled = [.. model.Resources.OfType<IAzureEmulatorBackend>().Where(backend => backend.IsEnabled)];
        if (enabled.Length > 1)
        {
            var names = string.Join(", ", enabled.Select(backend => $"'{backend.Name}'"));
            throw new DistributedApplicationException($"Only one Azure cloud emulator may be enabled per AppHost. Found: {names}.");
        }

        if (enabled is not [var emulator])
        {
            return null;
        }

        var toolkitEmulators = model.Resources
            .Where(resource => TypeNames.IsOrDerivesFrom(resource, CommunityToolkitAzureTypes.FlociAzureContainerResource))
            .ToArray();
        if (toolkitEmulators.Length > 0)
        {
            var names = string.Join(", ", toolkitEmulators.Select(resource => $"'{resource.Name}'"));
            throw new DistributedApplicationException(
                $"Azure cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with the CommunityToolkit Floci Azure emulator {names}. " +
                $"Use one Azure emulator per AppHost: remove one of them, or disable '{emulator.Name}'.");
        }

        return emulator;
    }

    internal static void RequireSequentialHostedStartup(IServiceProvider services, IAzureEmulatorBackend emulator)
    {
        // With concurrent startup, the Generic Host still starts Aspire's orchestrator after an earlier
        // hosted StartAsync fails, so pre-orchestrator checks could not stop provisioning.
        if (!services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStartConcurrently)
        {
            return;
        }

        throw new DistributedApplicationException(
            $"Azure cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with concurrent hosted-service startup: " +
            "the Azure cloud emulator needs sequential hosted-service startup. " +
            $"Set {nameof(HostOptions)}.{nameof(HostOptions.ServicesStartConcurrently)} to false, " +
            $"or disable '{emulator.Name}' ({emulator.EnabledConfigurationKey}=false).");
    }

    internal static void EnsureAllEligibleResourcesAdoptedOrThrow(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        var unadopted = AzureModelClassifier.GetEligibleResources(model)
            .Where(resource => !resource.Annotations.OfType<AzureAdoptedResourceAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            .ToArray();

        if (unadopted.Length == 0)
        {
            return;
        }

        var names = string.Join(", ", unadopted.Select(resource => $"'{resource.Name}'"));
        throw new DistributedApplicationException(
            $"Azure cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) found unadopted Azure resources before provisioning: {names}. " +
            "Every eligible Azure resource must be adopted by the enabled emulator before orchestration starts so it cannot reach real Azure.");
    }
}
