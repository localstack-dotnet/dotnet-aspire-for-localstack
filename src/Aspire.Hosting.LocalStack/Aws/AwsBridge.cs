using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.LocalStack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
            builder.Eventing.Subscribe<BeforeStartEvent>((startEvent, _) =>
            {
                if (builder.ExecutionContext.IsRunMode)
                {
                    BeforeStart(builder, startEvent, registration);
                }

                return Task.CompletedTask;
            });
        }

        if (!registration.Backends.Contains(backend, ReferenceEqualityComparer.Instance))
        {
            registration.Backends.Add(backend);
        }
    }

    private static void BeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent, AwsBridgeRegistration registration)
    {
        if (AwsCompositionGuard.SingleEnabledEmulatorOrThrow(startEvent.Model) is { } emulator)
        {
            emulator.ValidateBeforeStart(builder, startEvent);
            return;
        }

        var disabledBackends = registration.Backends.Where(backend => !backend.IsEnabled).ToArray();
        if (disabledBackends.Length == 0)
        {
            return;
        }

        var droppedWaits = DropDisabledWaits(startEvent.Model);
        var logger = startEvent.Services.GetRequiredService<ILogger<DistributedApplication>>();
        if (logger.IsEnabled(LogLevel.Information))
        {
            var names = string.Join(", ", disabledBackends.Select(backend => $"'{backend.Name}'"));
            var status = disabledBackends.Length == 1 ? $"emulator {names} is disabled" : $"emulators {names} are disabled";
            LogDisabledEmulator(logger, status, LocalStackConfigurationKeys.Enabled,
                droppedWaits.Count == 0 ? "none" : string.Join(", ", droppedWaits));
        }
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
        Message = "AWS cloud {EmulatorStatus} ({EnabledKey}=false); AWS resources use the configured AWS account. Dropped waits: {DroppedWaits}.")]
    private static partial void LogDisabledEmulator(ILogger logger, string emulatorStatus, string enabledKey, string droppedWaits);

    private sealed class AwsBridgeRegistration
    {
        internal List<IAwsEmulatorBackend> Backends { get; } = [];
    }
}
