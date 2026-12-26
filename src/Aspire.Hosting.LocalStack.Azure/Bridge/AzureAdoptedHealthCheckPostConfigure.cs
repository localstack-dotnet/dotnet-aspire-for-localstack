using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Replaces the health checks that Aspire gives to blobs, queues and their children in an adopted Azure Storage, because they sign in with
/// <c>DefaultAzureCredential</c>. The new check asks a question of Storage, so it fits nothing else. <see cref="RefuseUnknown"/> stops the start for
/// what is left. The checks of the user and those of Azurite stay.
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

        foreach (var (resource, existing) in ChecksOfAdoptedResources(model, options).Where(static check => HasNameFromAspire(check) && IsPartOfStorage(check.Resource)).ToArray())
        {
            options.Registrations.Remove(existing);
            options.Registrations.Add(new HealthCheckRegistration(
                existing.Name,
                _ => new AdoptedStorageChildHealthCheck(emulator, resource),
                existing.FailureStatus,
                existing.Tags,
                existing.Timeout));
        }
    }

    /// <summary>
    /// Stops the start for a check that can sign in to real Azure and was not replaced. Two things tell that it is from Aspire: its name, or the
    /// package that creates it. Nobody but Aspire knows how to ask such a resource, so there is no right check to put in its place.
    /// </summary>
    internal static void RefuseUnknown(DistributedApplicationModel model, HealthCheckServiceOptions options, IAzureEmulatorBackend emulator)
    {
        foreach (var check in ChecksOfAdoptedResources(model, options))
        {
            var library = check.Registration.Factory.Method.Module.Assembly.GetName().Name ?? string.Empty;
            var isFromAzurePackage = library == "Aspire.Hosting.Azure" || library.StartsWith("Aspire.Hosting.Azure.", StringComparison.Ordinal);
            var isReplaced = check.Registration.Factory.Method.Module == typeof(AdoptedStorageChildHealthCheck).Module;

            if (isReplaced || !(isFromAzurePackage || HasNameFromAspire(check)))
            {
                continue;
            }

            var name = check.Registration.Name;
            var advice = isFromAzurePackage ? "Use" : $"If the check is yours, give it another name than '{name}'. If it is not, use";
            throw new DistributedApplicationException(
                $"'{check.Resource.Name}' runs on the Azure emulator '{emulator.Name}', but its health check '{name}' comes from '{library}' and could sign in to real Azure. " +
                $"{advice} a newer version of LocalStack.Aspire.Hosting.Azure, or disable '{emulator.Name}'.");
        }
    }

    /// <summary>What Aspire runs on the machine by itself, such as Foundry Local with its models, asks nothing in Azure, so its checks are left out.</summary>
    private static IEnumerable<ResourceCheck> ChecksOfAdoptedResources(DistributedApplicationModel model, HealthCheckServiceOptions options) =>
        from resource in model.Resources
        let owners = AzureModelClassifier.SelfAndParents(resource).ToArray()
        where owners.Any(AzureModelClassifier.IsEligible) && !owners.Any(static owner => owner.IsEmulator())
        from key in resource.Annotations.OfType<HealthCheckAnnotation>().Select(static annotation => annotation.Key).Distinct(StringComparer.Ordinal)
        from registration in options.Registrations
        where string.Equals(registration.Name, key, StringComparison.Ordinal)
        select new ResourceCheck(resource, registration);

    /// <summary>These four always have a check from Aspire. The package that declares them is not a dependency of this one.</summary>
    private static bool IsPartOfStorage(IResource resource) => resource.GetType().Name
        is "AzureBlobStorageResource" or "AzureBlobStorageContainerResource"
        or "AzureQueueStorageResource" or "AzureQueueStorageQueueResource";

    private static bool HasNameFromAspire(ResourceCheck check) =>
        string.Equals(check.Registration.Name, $"{check.Resource.Name}_check", StringComparison.Ordinal);

    private sealed record ResourceCheck(IResource Resource, HealthCheckRegistration Registration);
}
