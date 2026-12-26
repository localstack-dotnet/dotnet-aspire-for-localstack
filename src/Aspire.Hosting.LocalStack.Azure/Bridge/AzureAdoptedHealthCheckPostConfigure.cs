using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Replaces the health checks that Aspire gives to an adopted Azure resource and its children, because they sign in with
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

        foreach (var (resource, existing) in ChecksOfEligibleResources(model, options).Where(static check => IsFromAspire(check.Resource, check.Registration)).ToArray())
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
    /// Stops the start when a check has the name that Aspire gives its own and was not replaced: nobody knows whether it signs in to real Azure.
    /// What Aspire runs on the machine by itself, such as Foundry Local with its models, asks nothing in Azure.
    /// </summary>
    internal static void RefuseUnknown(DistributedApplicationModel model, HealthCheckServiceOptions options, IAzureEmulatorBackend emulator)
    {
        foreach (var (resource, registration) in ChecksOfEligibleResources(model, options))
        {
            var isReplaced = registration.Factory.Method.Module == typeof(AdoptedStorageChildHealthCheck).Module;
            var runsOnThisMachine = AzureModelClassifier.SelfAndParents(resource).Any(static owner => owner.IsEmulator());

            if (HasNameFromAspire(resource, registration) && !isReplaced && !runsOnThisMachine)
            {
                throw new DistributedApplicationException(
                    $"'{resource.Name}' runs on the Azure emulator '{emulator.Name}', but its health check '{registration.Name}' comes from '{LibraryOf(registration)}' and could sign in to real Azure. " +
                    $"If the check is yours, give it another name than '{registration.Name}'. If it is not, use a newer version of LocalStack.Aspire.Hosting.Azure, or disable '{emulator.Name}'.");
            }
        }
    }

    private static IEnumerable<ResourceCheck> ChecksOfEligibleResources(DistributedApplicationModel model, HealthCheckServiceOptions options) =>
        from resource in model.Resources
        where BelongsToEligibleAzureResource(resource)
        from key in resource.Annotations.OfType<HealthCheckAnnotation>().Select(static annotation => annotation.Key).Distinct(StringComparer.Ordinal)
        from registration in options.Registrations
        where string.Equals(registration.Name, key, StringComparison.Ordinal)
        select new ResourceCheck(resource, registration);

    /// <summary>
    /// A check from Aspire's Azure packages is never one of the user. Aspire creates the checks of Storage with a library that the user can call too,
    /// so there the name counts, and on a resource that is deployed itself, such as a key vault, such a check is the user's.
    /// </summary>
    private static bool IsFromAspire(IResource resource, HealthCheckRegistration registration)
    {
        var library = LibraryOf(registration);

        return library.StartsWith("Aspire.Hosting.Azure", StringComparison.Ordinal)
            || (HasNameFromAspire(resource, registration)
                && (AlwaysHasCheckFromAspire(resource) || (resource is not AzureBicepResource && library.StartsWith("HealthChecks.Azure.", StringComparison.Ordinal))));
    }

    /// <summary>The name of the check is taken here, so it cannot be a check of the user. The package that declares these types is not a dependency of this one.</summary>
    private static bool AlwaysHasCheckFromAspire(IResource resource) => resource.GetType().Name
        is "AzureBlobStorageResource" or "AzureBlobStorageContainerResource"
        or "AzureQueueStorageResource" or "AzureQueueStorageQueueResource";

    private static bool HasNameFromAspire(IResource resource, HealthCheckRegistration registration) =>
        string.Equals(registration.Name, $"{resource.Name}_check", StringComparison.Ordinal);

    private static string LibraryOf(HealthCheckRegistration registration) => registration.Factory.Method.Module.Assembly.GetName().Name ?? string.Empty;

    private static bool BelongsToEligibleAzureResource(IResource resource) =>
        AzureModelClassifier.SelfAndParents(resource).Any(static parent => parent is AzureBicepResource && AzureModelClassifier.IsEligible(parent));

    private sealed record ResourceCheck(IResource Resource, HealthCheckRegistration Registration);
}
