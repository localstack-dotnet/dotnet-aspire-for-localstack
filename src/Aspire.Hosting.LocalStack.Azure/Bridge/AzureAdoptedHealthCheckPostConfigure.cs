using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Replaces the health checks that Aspire gives to the children of an adopted Azure resource, because they sign in with
/// <c>DefaultAzureCredential</c>. The checks of the user and those of Azurite stay.
/// </summary>
internal sealed class AzureAdoptedHealthCheckPostConfigure(DistributedApplicationModel model)
    : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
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
            if (existing is null || !(AlwaysHasCheckFromAspire(resource) || IsFromAspire(existing)))
            {
                continue;
            }

            options.Registrations.Remove(existing);
            options.Registrations.Add(new HealthCheckRegistration(
                existing.Name,
                _ => new AdoptedStorageChildHealthCheck(emulator, resource),
                existing.FailureStatus,
                existing.Tags,
                existing.Timeout));
        }
    }

    /// <summary>The name of the check is taken here, so it cannot be a check of the user. The packages that declare these types are not a dependency of this one.</summary>
    private static bool AlwaysHasCheckFromAspire(IResource resource) => resource.GetType().Name
        is "AzureBlobStorageResource" or "AzureBlobStorageContainerResource"
        or "AzureQueueStorageResource" or "AzureQueueStorageQueueResource"
        or "AzureKustoReadWriteDatabaseResource";

    /// <summary>On another type the user can take the name, for example on tables. A newer Aspire can add a check there too, so the library that creates it decides.</summary>
    private static bool IsFromAspire(HealthCheckRegistration registration) => registration.Factory.Method.Module.Assembly.GetName().Name is { } library
        && (library.StartsWith("Aspire.Hosting.Azure", StringComparison.Ordinal) || library.StartsWith("HealthChecks.Azure.", StringComparison.Ordinal));

    private static bool IsChildOfEligibleAzureResource(IResource resource) =>
        AzureModelClassifier.SelfAndParents(resource).Skip(1).Any(static parent => parent is AzureBicepResource && AzureModelClassifier.IsEligible(parent));
}
