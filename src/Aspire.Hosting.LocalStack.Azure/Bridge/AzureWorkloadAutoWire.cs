using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Aspire.Hosting.LocalStack.Azure.LocalStack;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Wires Azure-path workloads (those referencing an adopted Azure resource or the enabled Azure emulator)
/// with local identity, caller-scoped CA trust on Floci Azure, inherited host key masking, and read-only
/// sentinel inspection. Leaves Azurite-only, wait-only, and unrelated workloads untouched.
/// </summary>
internal static partial class AzureWorkloadAutoWire
{
    private const string AspireDashboardName = "aspire-dashboard";
    private const string ReferenceRelationshipType = "Reference";

    internal static void WireAndInspectModel(
        IDistributedApplicationBuilder builder,
        DistributedApplicationModel model,
        IAzureEmulatorBackend emulator,
        Func<bool>? isWindows = null,
        Func<bool>? isMacOs = null,
        Func<bool>? systemTrustsFloci = null)
    {
        var floci = emulator is FlociAzureResource flociEmulator
            ? new FlociWorkloadWiring(
                builder,
                flociEmulator,
                dotnetAsksOnlyTheSystem: (isWindows ?? OperatingSystem.IsWindows)() || (isMacOs ?? OperatingSystem.IsMacOS)(),
                systemTrustsFloci ?? (() => FlociAzureDeveloperCertificate.IsUsed(flociEmulator, builder.ExecutionContext.Services)))
            : null;
        floci?.FollowCertificate();

        foreach (var workload in model.Resources.Where(resource => resource is IResourceWithEnvironment
            && !ShouldSkipResource(resource)
            && !resource.HasAnnotationOfType<AzureWorkloadAutoWiredAnnotation>()
            && ReferencesAdoptedAzureResource(resource, emulator)))
        {
            WireWorkload(workload, emulator, floci);
        }
    }

    /// <summary>
    /// A program on this machine that has no reference would sign in with the developer's real Azure login, without a word. Azure has no
    /// setting that moves it to the emulator, so it gets none. Call this once, after the last reference is known.
    /// </summary>
    internal static void TakeLoginFromProgramsWithoutReference(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        foreach (var program in model.Resources.Where(resource => InheritsAppHostEnvironment(resource) && !ShouldSkipResource(resource)
            && !resource.HasAnnotationOfType<AzureWorkloadAutoWiredAnnotation>()))
        {
            OnEnvironment(program, context =>
            {
                if (WorkloadIdentity.TakeLogin(context.EnvironmentVariables))
                {
                    LogLoginTaken(context.Logger, program.Name, emulator.Name);
                }
            });
        }
    }

    /// <summary>The inspection comes after the settings of the emulator, so it sees what the workload will get.</summary>
    private static void WireWorkload(IResource workload, IAzureEmulatorBackend emulator, FlociWorkloadWiring? floci)
    {
        if (floci is not null)
        {
            floci.Attach(workload);
        }
        else
        {
            MaskAmbientIdentity(workload);
        }

        OnEnvironment(workload, context =>
        {
            Inspect(workload, context.EnvironmentVariables);

            // Only after the inspection: the sentinel must still reject EnvironmentCredential when the user selects it. And in the same
            // callback, so that nothing can come between the two. Floci has selected its managed identity already.
            if (floci is null)
            {
                SelectCredential(workload, emulator, context.EnvironmentVariables);
            }
        });

        if (emulator is LocalStackAzureResource localStack && workload.IsContainer())
        {
            workload.Annotations.Add(new ContainerRuntimeArgsCallbackAnnotation(
                context => LocalStackAzureIdentityForwarder.AddHostEntriesAsync(context, workload, localStack)));
        }

        workload.Annotations.Add(new AzureWorkloadAutoWiredAnnotation());
    }

    /// <summary>
    /// A host process inherits ambient Azure identity keys, and the image of a container can carry them. A value that the model itself sets
    /// stays, so that the inspection sees it.
    /// </summary>
    private static void MaskAmbientIdentity(IResource workload)
    {
        var isContainer = workload.IsContainer();

        if (isContainer || InheritsAppHostEnvironment(workload))
        {
            OnEnvironment(workload, context => WorkloadIdentity.MaskInheritedAmbientAzureKeys(context.EnvironmentVariables, isContainer));
        }
    }

    private static void Inspect(IResource workload, Dictionary<string, object> variables) =>
        AzureIdentitySentinel.InspectEnvironment(workload.Name, variables, workload.IsContainer(), InheritsAppHostEnvironment(workload));

    private static void SelectCredential(IResource workload, IAzureEmulatorBackend emulator, Dictionary<string, object> variables)
    {
        var isContainer = workload.IsContainer();

        if (emulator is LocalStackAzureResource localStack && (isContainer || InheritsAppHostEnvironment(workload)))
        {
            WorkloadIdentity.SelectLocalStackManagedIdentity(variables, localStack, isContainer);
        }
        else
        {
            WorkloadIdentity.SelectUnconfiguredCredential(variables);
        }
    }

    private static void OnEnvironment(IResource workload, Action<EnvironmentCallbackContext> change) =>
        workload.Annotations.Add(new EnvironmentCallbackAnnotation(change));

    internal static bool ReferencesAdoptedAzureResource(IResource workload, IAzureEmulatorBackend emulator)
    {
        if (EmulatorReference.References(workload, emulator))
        {
            return true;
        }

        return workload.Annotations
            .OfType<ResourceRelationshipAnnotation>()
            .Any(relationship =>
                string.Equals(relationship.Type, ReferenceRelationshipType, StringComparison.Ordinal)
                && IsOrHasAdoptedAncestor(relationship.Resource, emulator));
    }

    internal static IEnumerable<AzureBicepResource> FindReferencedDeployments(IResource workload) =>
        workload.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Where(static relationship => string.Equals(relationship.Type, ReferenceRelationshipType, StringComparison.Ordinal))
            .Select(static relationship => FindDeployment(relationship.Resource)).OfType<AzureBicepResource>().Distinct();

    /// <summary>Gives the deployment on the emulator that a resource is, or belongs to.</summary>
    internal static AzureBicepResource? FindDeployment(IResource resource) =>
        AzureModelClassifier.SelfAndParents(resource).OfType<AzureBicepResource>().FirstOrDefault(AzureModelClassifier.IsAdopted);

    private static bool InheritsAppHostEnvironment(IResource resource) =>
        resource is ExecutableResource or ProjectResource;

    private static bool IsOrHasAdoptedAncestor(IResource target, IAzureEmulatorBackend emulator) =>
        AzureModelClassifier.SelfAndParents(target).Any(resource => ReferenceEquals(resource, emulator) || AzureModelClassifier.IsAdopted(resource));

    private static bool ShouldSkipResource(IResource resource) =>
        resource is IAzureEmulatorBackend
        || resource is IAzureResource
        || resource is AzureEnvironmentResource
        || string.Equals(resource.Name, AspireDashboardName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "'{ResourceName}' refers to no Azure resource that runs on an emulator of this package, so its real Azure login is off while the emulator '{EmulatorName}' is on. If it needs real Azure, set AZURE_TOKEN_CREDENTIALS on it in the AppHost, for example to AzureCliCredential.")]
    private static partial void LogLoginTaken(ILogger logger, string resourceName, string emulatorName);
}
