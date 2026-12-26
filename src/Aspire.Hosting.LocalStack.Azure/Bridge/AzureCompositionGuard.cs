using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzureCompositionGuard
{
    internal static IAzureEmulatorBackend? SingleEnabledEmulatorOrThrow(DistributedApplicationModel model) =>
        CloudEmulators.SingleEnabledOrThrow<IAzureEmulatorBackend>(model, "Azure", CommunityToolkitAzureTypes.FlociAzureContainerResource,
            static name => $"remove one of them, or disable '{name}'");

    internal static void EnsureAllEligibleResourcesAdoptedOrThrow(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        var unadopted = AzureModelClassifier.GetEligibleResources(model)
            .Where(static resource => !AzureModelClassifier.IsAdopted(resource))
            .ToArray();

        if (unadopted.Length == 0)
        {
            return;
        }

        throw new DistributedApplicationException(
            $"Azure cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) found unadopted Azure resources before provisioning: {CloudEmulators.Names(unadopted)}. " +
            "Every eligible Azure resource must be adopted by the enabled emulator before orchestration starts so it cannot reach real Azure.");
    }
}
