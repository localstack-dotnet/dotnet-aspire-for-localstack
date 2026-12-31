using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>Gives a workload what it needs to reach Floci Azure: the certificate of the emulator, a local identity, and in a container the address there.</summary>
/// <param name="builder">The builder of the AppHost.</param>
/// <param name="floci">The emulator.</param>
/// <param name="dotnetAsksOnlyTheSystem">Whether a .NET program trusts only what the system trusts, as on Windows and macOS.</param>
/// <param name="systemTrustsFloci">Whether the system trusts the certificate that Floci serves.</param>
internal sealed partial class FlociWorkloadWiring(IDistributedApplicationBuilder builder, FlociAzureResource floci, bool dotnetAsksOnlyTheSystem, Func<bool> systemTrustsFloci)
{
    /// <summary>Reads the certificate again each time Floci starts, because its container then creates a new one.</summary>
    internal void FollowCertificate()
    {
        if (floci.CaReadySubscribed)
        {
            return;
        }

        floci.CaReadySubscribed = true;
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(floci, (_, _) =>
        {
            floci.ForgetCaCertificate();
            return Task.CompletedTask;
        });
        builder.Eventing.Subscribe<ResourceReadyEvent>(floci, async (_, ct) =>
        {
            if (floci.PrimaryEndpoint.IsAllocated)
            {
                await floci.EnsureCaCertificateAsync(ct).ConfigureAwait(false);
            }
        });
    }

    internal void Attach(IResource workload)
    {
        if (workload is IResourceWithWaitSupport
            && !workload.Annotations.OfType<WaitAnnotation>().Any(wait => ReferenceEquals(wait.Resource, floci)))
        {
            workload.Annotations.Add(new WaitAnnotation(floci, WaitType.WaitUntilHealthy));
        }

        var wayOut = AttachTrust(workload);
        LoadCertificateBeforeStart(workload, wayOut);
        AttachIdentityAndAddresses(workload);
    }

    /// <summary>Gives the workload the certificate, or the way out for the user when it cannot trust it.</summary>
    private string? AttachTrust(IResource workload)
    {
        if (dotnetAsksOnlyTheSystem && IsDotnetProgram(workload))
        {
            return systemTrustsFloci()
                ? null
                : "On Windows and macOS, .NET trusts only what the system trusts. Run 'aspire certs trust' and restart the AppHost. Floci then serves that certificate, unless the AppHost or a setting of Aspire turns this off";
        }

        if (workload.TryGetLastAnnotation<CertificateAuthorityCollectionAnnotation>(out var trust) && trust.Scope == CertificateTrustScope.None)
        {
            return "The AppHost sets CertificateTrustScope.None on it. Remove that setting, or let the program trust the certificate itself";
        }

        return TryAttachCertificateAuthorityCollection(builder, workload, floci.CertificateAuthorityCollection)
            ? null
            : $"Aspire cannot give a certificate to a resource of the type '{workload.GetType().Name}'";
    }

    /// <summary>
    /// BeforeStart subscriptions run before ApplicationOrchestrator subscribes WaitFor, so this handler
    /// explicitly waits for Floci to become healthy with StopOnResourceUnavailable before fetching the CA.
    /// </summary>
    private void LoadCertificateBeforeStart(IResource workload, string? wayOut) =>
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(workload, async (started, ct) =>
        {
            if (wayOut is not null)
            {
                // `aspire run` does not show the log of the AppHost, and the program fails with an error about its login.
                var workloadLog = started.Services.GetRequiredService<ResourceLoggerService>().GetLogger(workload);
                var appHostLog = started.Services.GetRequiredService<ILogger<DistributedApplication>>();
                LogUntrustedCertificate(workloadLog, workload.Name, floci.Name, wayOut);
                LogUntrustedCertificate(appHostLog, workload.Name, floci.Name, wayOut);
            }

            var notifications = started.Services.GetRequiredService<ResourceNotificationService>();
            await notifications.WaitForResourceHealthyAsync(floci.Name, WaitBehavior.StopOnResourceUnavailable, ct).ConfigureAwait(false);
            await floci.EnsureCaCertificateAsync(ct).ConfigureAwait(false);
        });

    private void AttachIdentityAndAddresses(IResource workload)
    {
        var isContainer = workload.IsContainer();
        workload.Annotations.Add(new EnvironmentCallbackAnnotation(context =>
        {
            if (isContainer && !context.ExecutionContext.IsPublishMode)
            {
                UseContainerAddresses(context.EnvironmentVariables);
            }

            WorkloadIdentity.ApplyFlociManagedIdentity(context, floci, isContainer);
        }));
    }

    /// <summary>The deployment gives out the address of the emulator on the machine, which a container cannot reach.</summary>
    private void UseContainerAddresses(Dictionary<string, object> variables)
    {
        foreach (var (key, value) in variables.ToArray())
        {
            if (value is IValueProvider provider and not FlociContainerEndpointValueProvider && AzureModelClassifier.ReferencesAdoptedResource(value))
            {
                variables[key] = new FlociContainerEndpointValueProvider(provider, floci);
            }
        }
    }

    private static bool IsDotnetProgram(IResource resource) =>
        resource is ProjectResource
        || (resource is ExecutableResource executable
            && string.Equals(Path.GetFileNameWithoutExtension(executable.Command), "dotnet", StringComparison.OrdinalIgnoreCase));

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
            case ContainerResource container:
                AttachCertificateAuthorityCollection(builder, container, collection);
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

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "'{ResourceName}' does not trust the certificate of '{EmulatorName}', so its requests to the emulator fail. {WayOut}.")]
    private static partial void LogUntrustedCertificate(ILogger logger, string resourceName, string emulatorName, string wayOut);
}
