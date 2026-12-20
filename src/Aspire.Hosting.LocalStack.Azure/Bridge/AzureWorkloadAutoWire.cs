using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Wires workloads that reference adopted Azure resources (or the enabled Azure emulator) with local
/// identity, caller-scoped CA trust on Floci Azure, and read-only sentinel inspection.
/// </summary>
internal static class AzureWorkloadAutoWire
{
    private const string AspireDashboardName = "aspire-dashboard";

    internal static void WireAndInspectModel(
        IDistributedApplicationBuilder builder,
        DistributedApplicationModel model,
        IAzureEmulatorBackend emulator)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(emulator);

        if (!builder.ExecutionContext.IsRunMode)
        {
            return;
        }

        if (emulator is FlociAzureResource floci && !floci.CaReadySubscribed)
        {
            floci.CaReadySubscribed = true;
            builder.Eventing.Subscribe<ResourceReadyEvent>(floci, async (_, ct) =>
            {
                if (floci.PrimaryEndpoint.IsAllocated)
                {
                    await floci.EnsureCaBundleWrittenAsync(ct).ConfigureAwait(false);
                }
            });
        }

        foreach (var resource in model.Resources)
        {
            if (ShouldSkipResource(resource, emulator))
            {
                continue;
            }

            if (resource is not IResourceWithEnvironment)
            {
                continue;
            }

            if (resource.Annotations.OfType<AzureWorkloadAutoWiredAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                continue;
            }

            var referencesAdopted = ReferencesAdoptedAzureResource(resource, emulator);
            var identityWired = false;
            if (referencesAdopted && emulator is FlociAzureResource flociEmulator)
            {
                WireFlociWorkload(builder, resource, flociEmulator);
                identityWired = true;
            }

            // Attach the read-only sentinel AFTER workload identity callbacks so it inspects the final visible environment.
            var isContainer = resource.IsContainer();
            resource.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
            {
                if (!context.ExecutionContext.IsPublishMode)
                {
                    AzureIdentitySentinel.InspectEnvironment(resource.Name, context.EnvironmentVariables, isContainer);
                }

                return Task.CompletedTask;
            }));

            resource.Annotations.Add(new AzureWorkloadAutoWiredAnnotation(emulator, identityWired));
        }
    }

    internal static bool ReferencesAdoptedAzureResource(IResource workload, IAzureEmulatorBackend emulator)
    {
        if (AzureCloudEmulatorReference.References(workload, emulator))
        {
            return true;
        }

        var referencedTargets = workload.Annotations
            .OfType<ResourceRelationshipAnnotation>()
            .Select(static relationship => relationship.Resource)
            .Concat(workload.Annotations.OfType<WaitAnnotation>().Select(static wait => wait.Resource));

        return referencedTargets.Any(target => IsOrHasAdoptedAncestor(target, emulator));
    }

    private static bool IsOrHasAdoptedAncestor(IResource target, IAzureEmulatorBackend emulator)
    {
        var current = target;
        var depth = 0;
        while (current is not null && depth < 8)
        {
            if (ReferenceEquals(current, emulator))
            {
                return true;
            }

            if (current.Annotations.OfType<AzureAdoptedResourceAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                return true;
            }

            current = current is IResourceWithParent withParent ? withParent.Parent : null;
            depth++;
        }

        return false;
    }

    private static void WireFlociWorkload(
        IDistributedApplicationBuilder builder,
        IResource workload,
        FlociAzureResource floci)
    {
        var isContainer = workload.IsContainer();

        if (workload is IResourceWithWaitSupport
            && !workload.Annotations.OfType<WaitAnnotation>().Any(wait => ReferenceEquals(wait.Resource, floci)))
        {
            workload.Annotations.Add(new WaitAnnotation(floci, WaitType.WaitUntilHealthy));
        }

        if (isContainer
            && !workload.Annotations.OfType<ContainerMountAnnotation>()
                .Any(static mount => string.Equals(mount.Target, FlociAzureResource.ContainerScopedCaMountPath, StringComparison.Ordinal)))
        {
            workload.Annotations.Add(new ContainerMountAnnotation(
                floci.ScopedCaBundleDirectory,
                FlociAzureResource.ContainerScopedCaMountPath,
                ContainerMountType.BindMount,
                isReadOnly: true));
        }

        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(workload, async (_, ct) =>
        {
            if (floci.PrimaryEndpoint.IsAllocated)
            {
                await floci.EnsureCaBundleWrittenAsync(ct).ConfigureAwait(false);
            }
        });

        workload.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
        {
            WorkloadIdentity.ApplyFlociManagedIdentity(context, floci, isContainer);
            return Task.CompletedTask;
        }));
    }

    private static bool ShouldSkipResource(IResource resource, IAzureEmulatorBackend emulator) =>
        ReferenceEquals(resource, emulator)
        || resource is IAzureEmulatorBackend
        || resource is IAzureResource
        || resource is AzureEnvironmentResource
        || string.Equals(resource.Name, AspireDashboardName, StringComparison.Ordinal);
}
