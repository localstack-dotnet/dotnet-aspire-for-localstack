using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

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
            builder.Services.TryAddSingleton(sp =>
                new AzurePreOrchestratorGuard(
                    builder,
                    sp.GetRequiredService<DistributedApplicationModel>(),
                    sp.GetRequiredService<ILogger<DistributedApplication>>()));
            AzurePreOrchestratorHostedService.Add<AzurePreOrchestratorGuard>(builder.Services);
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
