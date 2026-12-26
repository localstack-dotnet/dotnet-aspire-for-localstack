using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal static class AzureBridge
{
    internal const string HttpClientName = "AzureEmulatorClient";

    internal static void EnsureRegistered(IDistributedApplicationBuilder builder, IAzureEmulatorBackend backend)
    {
        var registration = CloudEmulators.Register(builder, backend, (startEvent, registered) => BeforeStart(builder, startEvent, registered));

        if (builder.ExecutionContext.IsRunMode && backend.IsEnabled && !registration.ServicesRegistered)
        {
            RegisterEnabledRunModeServices(builder, backend);
            registration.ServicesRegistered = true;
        }
    }

    internal static void AdoptEligibleResources(DistributedApplicationModel model)
    {
        foreach (var resource in AzureModelClassifier.GetEligibleResources(model).Where(static resource => !AzureModelClassifier.IsAdopted(resource)))
        {
            resource.Annotations.Add(new AzureAdoptedResourceAnnotation());
        }
    }

    internal static void AdoptGeneratedChildrenOfAdoptedResources(DistributedApplicationModel model)
    {
        // Aspire's AzureResourcePreparer synthesizes role-assignment child Bicep resources (e.g. '<storage>-roles')
        // during BeforeStartEvent after builder-phase classification. Adopt eligible children whose ancestor is already
        // adopted while still rejecting any standalone unadopted Bicep resource, which would deploy to real Azure.
        foreach (var resource in AzureModelClassifier.GetEligibleResources(model).Where(static resource => !AzureModelClassifier.IsAdopted(resource)))
        {
            var owner = resource is AzureRoleAssignmentResource roles ? roles.TargetAzureResource : resource;

            if (AzureModelClassifier.SelfAndParents(owner).Any(AzureModelClassifier.IsAdopted))
            {
                resource.Annotations.Add(new AzureAdoptedResourceAnnotation());
            }
        }
    }

    private static void RegisterEnabledRunModeServices(IDistributedApplicationBuilder builder, IAzureEmulatorBackend backend)
    {
        builder.Services.TryAddSingleton(provider => new AzurePreOrchestratorGuard(
            builder, provider.GetRequiredService<DistributedApplicationModel>(), provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>()));
        PreOrchestratorHostedService.Add<AzurePreOrchestratorGuard>(builder.Services);

        EmulatorHttpClient.Add(builder.Services, HttpClientName);

        // An emulator run neither reads nor changes the developer's saved Azure deployments, so that state stays in memory; parameters keep their store.
        LocalDeploymentState.Register(builder.Services);

        // Replace any previously registered ITokenCredentialProvider so declaration order does not matter.
        builder.Services.RemoveAll<ITokenCredentialProvider>();
        builder.Services.AddSingleton<ITokenCredentialProvider>(new AzureSyntheticCredentialProvider(backend.ArmAudience));

        // Supply local subscription/tenant/location defaults via public configuration so no developer Azure login or config is needed.
        builder.Configuration["Azure:SubscriptionId"] = backend.DefaultSubscriptionId;
        builder.Configuration["Azure:TenantId"] = backend.DefaultTenantId;
        builder.Configuration["Azure:AllowResourceGroupCreation"] = "true";

        if (string.IsNullOrWhiteSpace(builder.Configuration["Azure:Location"]))
        {
            builder.Configuration["Azure:Location"] = "eastus";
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
        builder.Services.TryAddSingleton(services =>
            new AzureProvisioningObserver(backend, new AzureBicepCompilerPreflight(services.GetRequiredService<TimeProvider>())));
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>((startedEvent, cancellationToken) =>
            startedEvent.Services.GetRequiredService<AzureProvisioningObserver>()
                .OnBeforeResourceStartedAsync(startedEvent, cancellationToken));
    }

    private static void BeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent, CloudEmulatorRegistration<IAzureEmulatorBackend> registration)
    {
        var emulator = AzureCompositionGuard.SingleEnabledEmulatorOrThrow(startEvent.Model);
        CloudEmulators.SwitchOffDisabled(startEvent, registration, emulator, "Azure");

        if (emulator is null)
        {
            return;
        }

        CloudEmulators.RequireSequentialHostedStartup(startEvent.Services, emulator, "Azure");
        emulator.ValidateBeforeStart(builder, startEvent);

        if (emulator.ShowResources)
        {
            EmulatorInventoryRows.AddTo(builder, startEvent.Model, emulator, AzureCommands.AddTo);
        }

        AdoptEligibleResources(startEvent.Model);
        AzureCompositionGuard.EnsureAllEligibleResourcesAdoptedOrThrow(startEvent.Model, emulator);
        AzureWorkloadAutoWire.WireAndInspectModel(builder, startEvent.Model, emulator);
    }
}
