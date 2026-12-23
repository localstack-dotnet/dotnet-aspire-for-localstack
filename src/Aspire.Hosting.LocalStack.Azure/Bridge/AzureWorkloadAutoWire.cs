using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Aspire.Hosting.LocalStack.Azure.LocalStack;
using Microsoft.Extensions.DependencyInjection;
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
        ILogger? startupLogger = null,
        Func<bool>? isWindows = null,
        Func<bool>? isMacOs = null,
        Func<bool>? systemTrustsFloci = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(emulator);

        if (!builder.ExecutionContext.IsRunMode)
        {
            return;
        }

        var checkSystemTrust = systemTrustsFloci;
        if (emulator is FlociAzureResource floci)
        {
            EnsureFlociCaReadySubscription(builder, floci);
            checkSystemTrust ??= () => FlociAzureDeveloperCertificate.IsUsed(floci, builder.ExecutionContext.Services);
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

            WireSingleWorkload(builder, resource, emulator, startupLogger, checkWindows(), checkMacOs(), checkSystemTrust);
        }
    }

    /// <summary>
    /// A program on this machine that has no reference would sign in with the developer's real Azure login, without a word. Azure has no
    /// setting that moves it to the emulator, so it gets none. Call this once, after the last reference is known.
    /// </summary>
    internal static void TakeLoginFromProgramsWithoutReference(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        foreach (var program in model.Resources.Where(resource => InheritsAppHostEnvironment(resource) && !ShouldSkipResource(resource, emulator)
            && !resource.HasAnnotationOfType<AzureWorkloadAutoWiredAnnotation>()))
        {
            program.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
            {
                if (WorkloadIdentity.TakeLogin(context.EnvironmentVariables))
                {
                    LogLoginTaken(context.Logger, program.Name, emulator.Name);
                }

                return Task.CompletedTask;
            }));
        }
    }

    private static void EnsureFlociCaReadySubscription(IDistributedApplicationBuilder builder, FlociAzureResource floci)
    {
        if (floci.CaReadySubscribed)
        {
            return;
        }

        floci.CaReadySubscribed = true;
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(floci, (_, _) =>
        {
            // Floci creates a new CA each time its container starts.
            floci.ForgetCaBundle();
            return Task.CompletedTask;
        });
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
        bool isMacOs,
        Func<bool>? systemTrustsFloci)
    {
        var isContainer = resource.IsContainer();
        var inheritsAppHostEnvironment = InheritsAppHostEnvironment(resource);
        if (emulator is FlociAzureResource flociEmulator)
        {
            WireFlociWorkload(builder, resource, flociEmulator, isContainer, startupLogger, isWindows, isMacOs, systemTrustsFloci!);
        }
        else if (inheritsAppHostEnvironment || isContainer)
        {
            // A host process inherits ambient Azure identity keys, and the image of a container can carry them.
            // Explicit non-empty model values stay visible to the sentinel below.
            resource.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
            {
                if (!context.ExecutionContext.IsPublishMode)
                {
                    WorkloadIdentity.MaskInheritedAmbientAzureKeys(context.EnvironmentVariables, isContainer);
                }

                return Task.CompletedTask;
            }));
        }

        if (isContainer && emulator is LocalStackAzureResource localStackEmulator)
        {
            resource.Annotations.Add(new ContainerRuntimeArgsCallbackAnnotation(
                context => LocalStackAzureIdentityForwarder.AddHostEntriesAsync(context, resource, localStackEmulator)));
        }

        // Attach the sentinel AFTER workload identity/mask callbacks on Azure-path workloads.
        resource.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
        {
            if (!context.ExecutionContext.IsPublishMode)
            {
                AzureIdentitySentinel.InspectEnvironment(
                    resource.Name,
                    context.EnvironmentVariables,
                    isContainer,
                    inheritsAppHostEnvironment);

                // Only after the inspection: the sentinel must still reject EnvironmentCredential when the user selects it.
                // Floci Azure workloads already have their local managed identity selected.
                if (emulator is LocalStackAzureResource localStack && (inheritsAppHostEnvironment || isContainer))
                {
                    WorkloadIdentity.SelectLocalStackManagedIdentity(context.EnvironmentVariables, localStack, isContainer);
                }
                else if (emulator is not FlociAzureResource)
                {
                    WorkloadIdentity.SelectUnconfiguredCredential(context.EnvironmentVariables);
                }
            }

            return Task.CompletedTask;
        }));

        resource.Annotations.Add(new AzureWorkloadAutoWiredAnnotation(emulator));
    }

    internal static bool ReferencesAdoptedAzureResource(IResource workload, IAzureEmulatorBackend emulator)
    {
        if (AzureCloudEmulatorReference.References(workload, emulator))
        {
            return true;
        }

        return workload.Annotations
            .OfType<ResourceRelationshipAnnotation>()
            .Any(relationship =>
                string.Equals(relationship.Type, ReferenceRelationshipType, StringComparison.Ordinal)
                && IsOrHasAdoptedAncestor(relationship.Resource, emulator));
    }

    internal static IEnumerable<AzureBicepResource> FindReferencedDeployments(IResource workload, IAzureEmulatorBackend emulator) =>
        workload.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Where(static relationship => string.Equals(relationship.Type, ReferenceRelationshipType, StringComparison.Ordinal))
            .Select(relationship => FindDeployment(relationship.Resource, emulator)).OfType<AzureBicepResource>().Distinct();

    /// <summary>Gives the deployment on the emulator that a resource is, or belongs to.</summary>
    internal static AzureBicepResource? FindDeployment(IResource resource, IAzureEmulatorBackend emulator) =>
        SelfAndParents(resource).OfType<AzureBicepResource>().FirstOrDefault(deployment => IsAdopted(deployment, emulator));

    private static bool IsAdopted(IResource resource, IAzureEmulatorBackend emulator) =>
        resource.Annotations.OfType<AzureAdoptedResourceAnnotation>().Any(annotation => ReferenceEquals(annotation.Emulator, emulator));

    private static IEnumerable<IResource> SelfAndParents(IResource resource)
    {
        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        for (var current = resource; current is not null && visited.Add(current); current = (current as IResourceWithParent)?.Parent)
        {
            yield return current;
        }
    }

    private static bool InheritsAppHostEnvironment(IResource resource) =>
        resource is ExecutableResource or ProjectResource;

    private static bool TryGetUnsupportedHostTrustReason(
        IResource workload,
        bool isWindows,
        bool isMacOs,
        out string reason)
    {
        if (isWindows && IsDotnetHostResource(workload))
        {
            reason = workload is ProjectResource
                ? "Aspire disables custom certificate trust (CertificateTrustScope.None) for .NET projects on Windows (Schannel)"
                : "this package skips OpenSSL certificate trust injection for .NET host executables on Windows because .NET uses Schannel rather than SSL_CERT_DIR/SSL_CERT_FILE";
            return true;
        }

        if (workload.TryGetLastAnnotation<CertificateAuthorityCollectionAnnotation>(out var caAnnotation)
            && caAnnotation.Scope == CertificateTrustScope.None)
        {
            reason = "the resource configured CertificateTrustScope.None, so Floci's per-run CA will not be trusted by this workload";
            return true;
        }

        if (isMacOs && IsDotnetHostResource(workload))
        {
            reason = ".NET host processes on macOS use Apple Keychain/SecTrust rather than OpenSSL SSL_CERT_DIR/SSL_CERT_FILE";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static bool IsDotnetHostResource(IResource resource) =>
        resource is ProjectResource
        || (resource is ExecutableResource executable
            && string.Equals(Path.GetFileNameWithoutExtension(executable.Command), "dotnet", StringComparison.OrdinalIgnoreCase));

    private static bool IsOrHasAdoptedAncestor(IResource target, IAzureEmulatorBackend emulator) =>
        SelfAndParents(target).Any(resource => ReferenceEquals(resource, emulator) || IsAdopted(resource, emulator));

    private static void WireFlociWorkload(
        IDistributedApplicationBuilder builder,
        IResource workload,
        FlociAzureResource floci,
        bool isContainer,
        ILogger? startupLogger,
        bool isWindows,
        bool isMacOs,
        Func<bool> systemTrustsFloci)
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
        else if ((isWindows || isMacOs) && IsDotnetHostResource(workload) && systemTrustsFloci())
        {
            // The system trusts Floci then, and .NET asks only the system here.
        }
        else if (TryGetUnsupportedHostTrustReason(workload, isWindows, isMacOs, out var unsupportedReason))
        {
            LogHostTrustWarning(startupLogger, workload.Name, floci.Name, unsupportedReason);
        }
        else if (!TryAttachCertificateAuthorityCollection(builder, workload, floci.CertificateAuthorityCollection))
        {
            LogHostTrustWarning(
                startupLogger,
                workload.Name,
                floci.Name,
                $"host resource type '{workload.GetType().Name}' does not support Aspire CertificateAuthorityCollection attachment");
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
            if (isContainer && !context.ExecutionContext.IsPublishMode)
            {
                WrapContainerAzureEndpointsForFloci(context.EnvironmentVariables, floci);
            }

            WorkloadIdentity.ApplyFlociManagedIdentity(context, floci, isContainer, context.Logger);
            return Task.CompletedTask;
        }));
    }

    private static void WrapContainerAzureEndpointsForFloci(
        Dictionary<string, object> environmentVariables,
        FlociAzureResource floci)
    {
        var keysToWrap = new List<string>();
        foreach (var (key, value) in environmentVariables)
        {
            if (value is IValueProvider and not FlociContainerEndpointValueProvider
                && ReferencesAdoptedAzureBicep(value, floci))
            {
                keysToWrap.Add(key);
            }
        }

        foreach (var key in keysToWrap)
        {
            environmentVariables[key] = new FlociContainerEndpointValueProvider((IValueProvider)environmentVariables[key], floci);
        }
    }

    private static bool ReferencesAdoptedAzureBicep(object root, FlociAzureResource floci)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is AzureBicepResource bicep
                && bicep.Annotations.OfType<AzureAdoptedResourceAnnotation>()
                    .Any(annotation => ReferenceEquals(annotation.Emulator, floci)))
            {
                return true;
            }

            if (current is IResourceWithParent { Parent: { } parent })
            {
                queue.Enqueue(parent);
            }

            if (current is IValueWithReferences withReferences)
            {
                foreach (var reference in withReferences.References.Where(static r => r is not null))
                {
                    queue.Enqueue(reference);
                }
            }
        }

        return false;
    }

    private static bool TryAttachCertificateAuthorityCollection(
        IDistributedApplicationBuilder builder,
        IResource workload,
        CertificateAuthorityCollection collection)
    {
        switch (workload)
        {
            case ProjectResource project:
                AttachCertificateAuthorityCollection(builder, project, collection);
                return true;
            case ExecutableResource executable:
                AttachCertificateAuthorityCollection(builder, executable, collection);
                return true;
            default:
                return false;
        }
    }

    private static void AttachCertificateAuthorityCollection<TResource>(
        IDistributedApplicationBuilder builder,
        TResource workload,
        CertificateAuthorityCollection collection)
        where TResource : IResourceWithEnvironment, IResourceWithArgs
    {
        var collectionBuilder = builder.CreateResourceBuilder(collection);
        builder.CreateResourceBuilder(workload).WithCertificateAuthorityCollection(collectionBuilder);
    }

    private static void LogHostTrustWarning(ILogger? startupLogger, string resourceName, string emulatorName, string reason)
    {
        if (startupLogger is not null && startupLogger.IsEnabled(LogLevel.Warning))
        {
            LogHostCertificateTrustUnsupported(startupLogger, resourceName, emulatorName, reason);
        }
    }

    private static bool ShouldSkipResource(IResource resource, IAzureEmulatorBackend emulator) =>
        ReferenceEquals(resource, emulator)
        || resource is IAzureEmulatorBackend
        || resource is IAzureResource
        || resource is AzureEnvironmentResource
        || string.Equals(resource.Name, AspireDashboardName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "'{ResourceName}' has no reference to an Azure resource, so its real Azure login is off while the emulator '{EmulatorName}' is on. If it needs real Azure, set AZURE_TOKEN_CREDENTIALS on it in the AppHost, for example to AzureCliCredential.")]
    private static partial void LogLoginTaken(ILogger logger, string resourceName, string emulatorName);

    [LoggerMessage(Level = LogLevel.Warning, SkipEnabledCheck = true,
        Message = "Host workload '{ResourceName}' targeting Floci Azure '{EmulatorName}' cannot receive caller-scoped TLS trust automatically because {Reason}. Machine and user certificate stores are not modified.")]
    private static partial void LogHostCertificateTrustUnsupported(ILogger logger, string resourceName, string emulatorName, string reason);
}
