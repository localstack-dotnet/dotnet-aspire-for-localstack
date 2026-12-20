using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Wires Azure-path workloads (those referencing an adopted Azure resource or the enabled Azure emulator)
/// with local identity, caller-scoped CA trust on Floci Azure, inherited host key masking, and read-only
/// sentinel inspection. Leaves Azurite-only and unrelated workloads untouched.
/// </summary>
internal static partial class AzureWorkloadAutoWire
{
    private const string AspireDashboardName = "aspire-dashboard";

    internal static void WireAndInspectModel(
        IDistributedApplicationBuilder builder,
        DistributedApplicationModel model,
        IAzureEmulatorBackend emulator,
        ILogger? startupLogger = null,
        Func<bool>? isWindows = null,
        Func<bool>? isMacOs = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(emulator);

        if (!builder.ExecutionContext.IsRunMode)
        {
            return;
        }

        if (emulator is FlociAzureResource floci)
        {
            EnsureFlociCaReadySubscription(builder, floci);
        }

        var checkWindows = isWindows ?? OperatingSystem.IsWindows;
        var checkMacOs = isMacOs ?? OperatingSystem.IsMacOS;

        foreach (var resource in model.Resources)
        {
            if (ShouldSkipResource(resource, emulator)
                || resource is not IResourceWithEnvironment
                || !ReferencesAdoptedAzureResource(resource, emulator)
                || resource.Annotations.OfType<AzureWorkloadAutoWiredAnnotation>()
                    .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                continue;
            }

            WireSingleWorkload(builder, resource, emulator, startupLogger, checkWindows(), checkMacOs());
        }
    }

    private static void EnsureFlociCaReadySubscription(IDistributedApplicationBuilder builder, FlociAzureResource floci)
    {
        if (floci.CaReadySubscribed)
        {
            return;
        }

        floci.CaReadySubscribed = true;
        builder.Eventing.Subscribe<ResourceReadyEvent>(floci, async (_, ct) =>
        {
            if (floci.PrimaryEndpoint.IsAllocated)
            {
                await floci.EnsureCaBundleWrittenAsync(ct).ConfigureAwait(false);
            }
        });
    }

    private static void WireSingleWorkload(
        IDistributedApplicationBuilder builder,
        IResource resource,
        IAzureEmulatorBackend emulator,
        ILogger? startupLogger,
        bool isWindows,
        bool isMacOs)
    {
        var isContainer = resource.IsContainer();
        var identityWired = false;
        if (emulator is FlociAzureResource flociEmulator)
        {
            WireFlociWorkload(builder, resource, flociEmulator, isContainer, startupLogger, isWindows, isMacOs);
            identityWired = true;
        }
        else if (!isContainer)
        {
            // Mask inherited host ambient Azure identity keys on Azure-path host workloads
            // while leaving explicit non-empty model values visible to the sentinel below.
            resource.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
            {
                if (!context.ExecutionContext.IsPublishMode)
                {
                    WorkloadIdentity.MaskInheritedAmbientAzureKeys(context.EnvironmentVariables);
                }

                return Task.CompletedTask;
            }));
        }

        // Attach the read-only sentinel AFTER workload identity/mask callbacks on Azure-path workloads.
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

    internal static bool IsHostCertificateTrustUnsupported(IResource workload, bool isWindows, bool isMacOs)
    {
        if (workload.TryGetLastAnnotation<CertificateAuthorityCollectionAnnotation>(out var caAnnotation)
            && caAnnotation.Scope == CertificateTrustScope.None)
        {
            return true;
        }

        if (isWindows && IsDotnetHostResource(workload))
        {
            return true;
        }

        return isMacOs && IsDotnetHostResource(workload);
    }

    private static bool IsDotnetHostResource(IResource resource) =>
        resource is ProjectResource
        || (resource is ExecutableResource executable
            && string.Equals(Path.GetFileNameWithoutExtension(executable.Command), "dotnet", StringComparison.OrdinalIgnoreCase));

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
        FlociAzureResource floci,
        bool isContainer,
        ILogger? startupLogger,
        bool isWindows,
        bool isMacOs)
    {
        if (workload is IResourceWithWaitSupport
            && !workload.Annotations.OfType<WaitAnnotation>().Any(wait => ReferenceEquals(wait.Resource, floci)))
        {
            workload.Annotations.Add(new WaitAnnotation(floci, WaitType.WaitUntilHealthy));
        }

        if (isContainer)
        {
            if (!workload.Annotations.OfType<ContainerMountAnnotation>()
                .Any(static mount => string.Equals(mount.Target, FlociAzureResource.ContainerScopedCaMountPath, StringComparison.Ordinal)))
            {
                workload.Annotations.Add(new ContainerMountAnnotation(
                    floci.ScopedCaBundleDirectory,
                    FlociAzureResource.ContainerScopedCaMountPath,
                    ContainerMountType.BindMount,
                    isReadOnly: true));
            }
        }
        else
        {
            if (IsHostCertificateTrustUnsupported(workload, isWindows, isMacOs))
            {
                if (startupLogger is not null && startupLogger.IsEnabled(LogLevel.Warning))
                {
                    LogHostCertificateTrustUnsupported(
                        startupLogger,
                        workload.Name,
                        floci.Name,
                        FormatUnsupportedHostTrustReason(isWindows, isMacOs));
                }
            }
            else
            {
                AttachCertificateAuthorityCollection(builder, workload, floci.CertificateAuthorityCollection);
            }
        }

        // BeforeStart subscriptions run before ApplicationOrchestrator subscribes WaitFor, so this handler
        // explicitly waits for Floci to become healthy with StopOnResourceUnavailable before fetching the CA.
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(workload, async (started, ct) =>
        {
            var notifications = started.Services.GetRequiredService<ResourceNotificationService>();
            await notifications.WaitForResourceHealthyAsync(
                floci.Name,
                WaitBehavior.StopOnResourceUnavailable,
                ct).ConfigureAwait(false);
            await floci.EnsureCaBundleWrittenAsync(ct).ConfigureAwait(false);
        });

        workload.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
        {
            WorkloadIdentity.ApplyFlociManagedIdentity(context, floci, isContainer, context.Logger);
            return Task.CompletedTask;
        }));
    }

    private static void AttachCertificateAuthorityCollection(
        IDistributedApplicationBuilder builder,
        IResource workload,
        CertificateAuthorityCollection collection)
    {
        if (workload is ExecutableResource executable)
        {
            var collectionBuilder = builder.CreateResourceBuilder(collection);
            builder.CreateResourceBuilder(executable).WithCertificateAuthorityCollection(collectionBuilder);
        }
    }

    private static string FormatUnsupportedHostTrustReason(bool isWindows, bool isMacOs)
    {
        if (isWindows)
        {
            return "Aspire disables custom certificate trust (CertificateTrustScope.None) for .NET host projects on Windows (Schannel)";
        }

        if (isMacOs)
        {
            return ".NET host processes on macOS use the Keychain rather than OpenSSL SSL_CERT_DIR/SSL_CERT_FILE";
        }

        return "the resource configured CertificateTrustScope.None";
    }

    private static bool ShouldSkipResource(IResource resource, IAzureEmulatorBackend emulator) =>
        ReferenceEquals(resource, emulator)
        || resource is IAzureEmulatorBackend
        || resource is IAzureResource
        || resource is AzureEnvironmentResource
        || string.Equals(resource.Name, AspireDashboardName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Warning, SkipEnabledCheck = true,
        Message = "Host workload '{ResourceName}' targeting Floci Azure '{EmulatorName}' cannot receive caller-scoped TLS trust automatically because {Reason}. Machine and user certificate stores are not modified.")]
    private static partial void LogHostCertificateTrustUnsupported(ILogger logger, string resourceName, string emulatorName, string reason);
}
