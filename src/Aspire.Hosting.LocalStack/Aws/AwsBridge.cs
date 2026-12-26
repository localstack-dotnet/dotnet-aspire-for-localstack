using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.Lifecycle;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Aspire.Hosting.LocalStack.Aws.Cdk;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsBridge
{
    internal static void EnsureRegistered(IDistributedApplicationBuilder builder, IAwsEmulatorBackend backend)
    {
        var registration = CloudEmulators.Register(builder, backend, (startEvent, registered) => BeforeStart(builder, startEvent, registered));
        builder.Services.TryAddSingleton(AwsProfileEnvironment.Process);
        if (builder.ExecutionContext.IsRunMode && backend.IsEnabled && !registration.ServicesRegistered)
        {
            AddWorkloadSubscriber(builder.Services);
            builder.Services.TryAddSingleton<AwsIdentitySentinel>();
            builder.Services.TryAddSingleton<AwsProfileCheck>();
            PreOrchestratorHostedService.Add<AwsIdentitySentinel>(builder.Services);
            registration.ServicesRegistered = true;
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

    private static void BeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent, CloudEmulatorRegistration<IAwsEmulatorBackend> registration)
    {
        var emulator = AwsCompositionGuard.SingleEnabledEmulatorOrThrow(startEvent.Model);
        CloudEmulators.SwitchOffDisabled(startEvent, registration, emulator, "AWS");
        if (emulator is null)
        {
            return;
        }

        startEvent.Services.GetRequiredService<AwsProfileCheck>().AnswerLocally();
        CloudEmulators.RequireSequentialHostedStartup(startEvent.Services, emulator, "AWS");
        emulator.ValidateBeforeStart(builder, startEvent);
        CdkBootstrapTemplate.AddIfNeeded(builder, startEvent);
        if (emulator.ShowResources)
        {
            EmulatorInventoryRows.AddTo(builder, startEvent.Model, emulator, AwsCommands.AddTo);
        }

        var autoWireContext = new AwsAutoWireContext(builder, emulator,
            startEvent.Services.GetRequiredService<AwsProfileEnvironment>(),
            startEvent.Services.GetRequiredService<ResourceLoggerService>());
        AwsAutoWireSweep.RunProvisioning(autoWireContext, startEvent.Model);
        startEvent.Services.GetRequiredService<AwsIdentitySentinel>().WireAndInspectModel(startEvent.Model, autoWireContext);
    }
}
