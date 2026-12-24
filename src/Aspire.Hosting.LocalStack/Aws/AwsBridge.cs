using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.Lifecycle;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Aspire.Hosting.LocalStack.Aws.Cdk;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Hosting;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws;

internal static partial class AwsBridge
{
    internal static void EnsureRegistered(IDistributedApplicationBuilder builder, IAwsEmulatorBackend backend)
    {
        var marker = builder.Services.SingleOrDefault(service => service.ServiceType == typeof(AwsBridgeRegistration));
        if (marker?.ImplementationInstance is not AwsBridgeRegistration registration)
        {
            registration = new AwsBridgeRegistration();
            builder.Services.TryAddSingleton(registration);
            builder.Services.TryAddSingleton(AwsProfileEnvironment.Process);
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

        if (builder.ExecutionContext.IsRunMode && backend.IsEnabled && !registration.WorkloadServicesRegistered)
        {
            AddWorkloadSubscriber(builder.Services);
            builder.Services.TryAddSingleton<AwsIdentitySentinel>();
            PreOrchestratorHostedService.Add<AwsIdentitySentinel>(builder.Services);
            registration.WorkloadServicesRegistered = true;
        }

        if (builder.ExecutionContext.IsRunMode && backend is { IsEnabled: true, ShowResources: true })
        {
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, EmulatorInventoryRows>());
        }
    }

    private static void AddWorkloadSubscriber(IServiceCollection services)
    {
        // The subscriber rejects a stack added after the sweep. It must run before Aspire.Hosting.AWS starts to provision
        // the model, and Aspire calls subscribers in registration order.
        var provisioning = services.FirstOrDefault(service =>
            service.ServiceType == typeof(IDistributedApplicationEventingSubscriber)
            && service.ImplementationType?.Assembly == typeof(IAWSResource).Assembly);
        services.Insert(provisioning is null ? services.Count : services.IndexOf(provisioning),
            ServiceDescriptor.Singleton<IDistributedApplicationEventingSubscriber, AwsWorkloadAutoWireSubscriber>());
    }

    private static void BeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent, AwsBridgeRegistration registration)
    {
        var emulator = AwsCompositionGuard.SingleEnabledEmulatorOrThrow(startEvent.Model);
        var droppedWaits = DropDisabledWaits(startEvent.Model);

        ReportDisabledBackends(startEvent, registration, emulator, droppedWaits);
        if (emulator is null)
        {
            return;
        }

        AwsCompositionGuard.RequireSequentialHostedStartup(startEvent.Services, emulator);
        emulator.ValidateBeforeStart(builder, startEvent);
        CdkBootstrapTemplate.AddIfNeeded(builder, startEvent);
        if (emulator.ShowResources)
        {
            EmulatorInventoryRows.AddTo(builder, startEvent.Model, emulator, EmulatorCommands.AddTo);
        }

        var autoWireContext = new AwsAutoWireContext(builder, emulator,
            startEvent.Services.GetRequiredService<AwsProfileEnvironment>(),
            startEvent.Services.GetRequiredService<ResourceLoggerService>());
        AwsAutoWireSweep.RunProvisioning(autoWireContext, startEvent.Model);
        startEvent.Services.GetRequiredService<AwsIdentitySentinel>().WireAndInspectModel(startEvent.Model, autoWireContext);
    }

    private static void ReportDisabledBackends(BeforeStartEvent startEvent, AwsBridgeRegistration registration,
        IAwsEmulatorBackend? enabled, List<string> droppedWaits)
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
            $"AWS cloud emulator '{backend.Name}' is disabled ({backend.EnabledConfigurationKey}=false)"));
        var outcome = enabled is null
            ? "AWS resources use the configured AWS account"
            : $"AWS cloud emulator '{enabled.Name}' remains enabled";
        LogDisabledEmulators(logger, status, outcome, droppedWaits.Count == 0 ? "none" : string.Join(", ", droppedWaits));
    }

    private static List<string> DropDisabledWaits(DistributedApplicationModel model)
    {
        List<string> droppedWaits = [];
        foreach (var resource in model.Resources)
        {
            var annotations = resource.Annotations;
            var waits = annotations.OfType<WaitAnnotation>().Where(wait => wait.Resource is IAwsEmulatorBackend { IsEnabled: false }).ToArray();
            foreach (var wait in waits)
            {
                // Aspire gates startup on this annotation, not on its separate display relationship.
                annotations.Remove(wait);
                droppedWaits.Add($"{resource.Name} -> {wait.Resource.Name}");
            }
        }

        return droppedWaits;
    }

    [LoggerMessage(Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "{EmulatorStatus}; {Outcome}. Dropped waits: {DroppedWaits}.")]
    private static partial void LogDisabledEmulators(ILogger logger, string emulatorStatus, string outcome, string droppedWaits);

    private sealed class AwsBridgeRegistration
    {
        internal List<IAwsEmulatorBackend> Backends { get; } = [];
        internal bool WorkloadServicesRegistered { get; set; }
    }
}
