using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static partial class AzureBridge
{
    internal static void EnsureRegistered(IDistributedApplicationBuilder builder, IAzureEmulatorBackend backend)
    {
        var marker = builder.Services.SingleOrDefault(service => service.ServiceType == typeof(AzureBridgeRegistration));
        if (marker?.ImplementationInstance is not AzureBridgeRegistration registration)
        {
            registration = new AzureBridgeRegistration();
            builder.Services.TryAddSingleton(registration);
            if (builder.ExecutionContext.IsRunMode)
            {
                builder.Eventing.Subscribe<BeforeStartEvent>((startEvent, _) =>
                {
                    BeforeStart(builder, startEvent, registration);
                    return Task.CompletedTask;
                });
            }
        }

        if (!registration.Backends.Contains(backend, ReferenceEqualityComparer.Instance))
        {
            registration.Backends.Add(backend);
        }

        if (builder.ExecutionContext.IsRunMode && backend.IsEnabled && !registration.PreOrchestratorRegistered)
        {
            RegisterEnabledRunModeServices(builder, backend, registration);
            registration.PreOrchestratorRegistered = true;
        }
    }

    internal static void AdoptEligibleResources(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        foreach (var annotations in AzureModelClassifier.GetEligibleResources(model).Select(static resource => resource.Annotations))
        {
            if (annotations.OfType<AzureAdoptedResourceAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                continue;
            }

            annotations.Add(new AzureAdoptedResourceAnnotation(emulator));
        }
    }

    internal static void AdoptGeneratedChildrenOfAdoptedResources(DistributedApplicationModel model, IAzureEmulatorBackend emulator)
    {
        // Aspire's AzureResourcePreparer synthesizes role-assignment child Bicep resources (e.g. '<storage>-roles')
        // during BeforeStartEvent after builder-phase classification. Adopt eligible children whose ancestor is already
        // adopted while still rejecting any standalone unadopted Bicep resource, which would deploy to real Azure.
        foreach (var resource in AzureModelClassifier.GetEligibleResources(model))
        {
            if (resource.Annotations.OfType<AzureAdoptedResourceAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                continue;
            }

            if (HasAdoptedAncestor(resource, emulator))
            {
                resource.Annotations.Add(new AzureAdoptedResourceAnnotation(emulator));
            }
        }
    }

    private static bool HasAdoptedAncestor(IResource resource, IAzureEmulatorBackend emulator)
    {
        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        var current = GetParentOrRoleTarget(resource);
        while (current is not null && visited.Add(current))
        {
            if (current.Annotations.OfType<AzureAdoptedResourceAnnotation>()
                .Any(annotation => ReferenceEquals(annotation.Emulator, emulator)))
            {
                return true;
            }

            current = GetParentOrRoleTarget(current);
        }

        return false;
    }

    private static IResource? GetParentOrRoleTarget(IResource resource) =>
        resource switch
        {
            AzureRoleAssignmentResource roleAssignment => roleAssignment.TargetAzureResource,
            IResourceWithParent withParent => withParent.Parent,
            _ => null,
        };

    private static void RegisterEnabledRunModeServices(
        IDistributedApplicationBuilder builder,
        IAzureEmulatorBackend backend,
        AzureBridgeRegistration registration)
    {
        builder.Services.TryAddSingleton(sp =>
            new AzurePreOrchestratorGuard(
                builder,
                sp.GetRequiredService<DistributedApplicationModel>(),
                sp.GetRequiredService<ILogger<DistributedApplication>>()));
        AzurePreOrchestratorHostedService.Add<AzurePreOrchestratorGuard>(builder.Services);

        // An emulator run neither reads nor changes the developer's saved Azure deployments, so that state stays in memory; parameters keep their store.
        LocalDeploymentState.Register(builder.Services);

        // Replace any previously registered ITokenCredentialProvider so declaration order does not matter.
        builder.Services.RemoveAll<ITokenCredentialProvider>();
        builder.Services.AddSingleton<ITokenCredentialProvider>(
            new AzureSyntheticCredentialProvider(() => ResolveSingleEnabledBackend(registration)?.ArmAudience ?? "https://127.0.0.1"));

        // Supply local subscription/tenant/location defaults via public configuration so no developer Azure login or config is needed.
        builder.Configuration["Azure:SubscriptionId"] = backend.DefaultSubscriptionId;
        builder.Configuration["Azure:TenantId"] = backend.DefaultTenantId;
        builder.Configuration["Azure:AllowResourceGroupCreation"] = "true";
        if (string.IsNullOrWhiteSpace(builder.Configuration["Azure:Location"]))
        {
            builder.Configuration["Azure:Location"] = backend.DefaultLocation;
        }

        if (backend.ShowResources)
        {
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, EmulatorInventoryRows>());
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AzurePortalLinks>());

        // Aspire's Storage child health checks would sign in with DefaultAzureCredential, a real login; replace them for adopted resources only.
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<HealthCheckServiceOptions>, AzureAdoptedHealthCheckPostConfigure>());

        // Aspire's own provisioner deploys; the observer checks the Bicep compiler, the emulator's health and the ARM target before it, and its result after.
        builder.Services.TryAddSingleton(_ => new AzureProvisioningObserver(() => ResolveSingleEnabledBackend(registration)));
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>((startedEvent, cancellationToken) =>
            startedEvent.Services.GetRequiredService<AzureProvisioningObserver>()
                .OnBeforeResourceStartedAsync(startedEvent, cancellationToken));
    }

    private static IAzureEmulatorBackend? ResolveSingleEnabledBackend(AzureBridgeRegistration registration)
    {
        IAzureEmulatorBackend? selected = null;
        foreach (var candidate in registration.Backends)
        {
            if (!candidate.IsEnabled)
            {
                continue;
            }

            if (selected is not null)
            {
                return null;
            }

            selected = candidate;
        }

        return selected;
    }

    private static void BeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent, AzureBridgeRegistration registration)
    {
        var emulator = AzureCompositionGuard.SingleEnabledEmulatorOrThrow(startEvent.Model);
        var droppedWaits = DropDisabledWaits(startEvent.Model);

        ReportDisabledBackends(startEvent, registration, emulator, droppedWaits);
        if (emulator is null)
        {
            return;
        }

        AzureCompositionGuard.RequireSequentialHostedStartup(startEvent.Services, emulator);
        emulator.ValidateBeforeStart(builder, startEvent);
        if (emulator.ShowResources)
        {
            EmulatorInventoryRows.AddTo(builder, startEvent.Model, emulator);
        }

        AdoptEligibleResources(startEvent.Model, emulator);
        AzureCompositionGuard.EnsureAllEligibleResourcesAdoptedOrThrow(startEvent.Model, emulator);
        var logger = startEvent.Services.GetRequiredService<ILogger<DistributedApplication>>();
        AzureWorkloadAutoWire.WireAndInspectModel(builder, startEvent.Model, emulator, logger);
    }

    private static void ReportDisabledBackends(
        BeforeStartEvent startEvent,
        AzureBridgeRegistration registration,
        IAzureEmulatorBackend? enabled,
        List<string> droppedWaits)
    {
        var disabled = registration.Backends.Where(backend => !backend.IsEnabled).ToArray();
        if (disabled.Length == 0)
        {
            return;
        }

        var logger = startEvent.Services.GetRequiredService<ILogger<DistributedApplication>>();
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var status = string.Join("; ", disabled.Select(backend =>
            $"Azure cloud emulator '{backend.Name}' is disabled ({backend.EnabledConfigurationKey}=false)"));
        var outcome = enabled is null
            ? "Azure resources use the configured Azure account"
            : $"Azure cloud emulator '{enabled.Name}' remains enabled";
        LogDisabledEmulators(logger, status, outcome, droppedWaits.Count == 0 ? "none" : string.Join(", ", droppedWaits));
    }

    private static List<string> DropDisabledWaits(DistributedApplicationModel model)
    {
        List<string> droppedWaits = [];
        foreach (var resource in model.Resources)
        {
            var annotations = resource.Annotations;
            var waits = annotations.OfType<WaitAnnotation>().Where(wait => wait.Resource is IAzureEmulatorBackend { IsEnabled: false }).ToArray();
            foreach (var wait in waits)
            {
                annotations.Remove(wait);
                droppedWaits.Add($"{resource.Name} -> {wait.Resource.Name}");
            }
        }

        return droppedWaits;
    }

    [LoggerMessage(Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "{EmulatorStatus}; {Outcome}. Dropped waits: {DroppedWaits}.")]
    private static partial void LogDisabledEmulators(ILogger logger, string emulatorStatus, string outcome, string droppedWaits);

    private sealed class AzureBridgeRegistration
    {
        internal List<IAzureEmulatorBackend> Backends { get; } = [];
        internal bool PreOrchestratorRegistered { get; set; }
    }
}
