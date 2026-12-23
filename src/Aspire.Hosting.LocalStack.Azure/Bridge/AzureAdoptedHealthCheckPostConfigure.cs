using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Replaces stock Azure Storage child health checks (which use <c>DefaultAzureCredential</c>)
/// exclusively for resources whose ancestor is an eligible adopted Azure resource, preserving
/// Azurite emulator checks and neighboring user checks.
/// </summary>
internal sealed class AzureAdoptedHealthCheckPostConfigure(DistributedApplicationModel model)
    : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var enabledEmulators = model.Resources.OfType<IAzureEmulatorBackend>().Where(static b => b.IsEnabled).ToArray();
        if (enabledEmulators is not [var emulator])
        {
            return;
        }

        foreach (var resource in model.Resources)
        {
            if (!IsChildOfEligibleAzureResource(resource))
            {
                continue;
            }

            var expectedCheckKey = $"{resource.Name}_check";
            var hasStockCheck = resource.Annotations.OfType<HealthCheckAnnotation>()
                .Any(annotation => string.Equals(annotation.Key, expectedCheckKey, StringComparison.Ordinal));
            if (!hasStockCheck)
            {
                continue;
            }

            var existing = options.Registrations.FirstOrDefault(
                registration => string.Equals(registration.Name, expectedCheckKey, StringComparison.Ordinal));
            if (existing is null)
            {
                continue;
            }

            options.Registrations.Remove(existing);
            options.Registrations.Add(new HealthCheckRegistration(
                existing.Name,
                _ => emulator.CreateAdoptedStorageChildHealthCheck(resource),
                existing.FailureStatus,
                existing.Tags,
                existing.Timeout));
        }
    }

    private static bool IsChildOfEligibleAzureResource(IResource resource)
    {
        if (resource is not IResourceWithParent)
        {
            return false;
        }

        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        var current = resource is IResourceWithParent withParent ? withParent.Parent : null;
        while (current is not null && visited.Add(current))
        {
            if (current is AzureBicepResource && AzureModelClassifier.IsEligible(current))
            {
                return true;
            }

            current = current is IResourceWithParent parent ? parent.Parent : null;
        }

        return false;
    }
}
