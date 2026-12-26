using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>The rules for the emulators of one cloud in one AppHost. <c>cloud</c> is "AWS" or "Azure", for the messages.</summary>
internal static partial class CloudEmulators
{
    /// <summary>Remembers every emulator of the cloud, also a disabled one, which is not in the model.</summary>
    internal static CloudEmulatorRegistration<T> Register<T>(
        IDistributedApplicationBuilder builder, T emulator, Action<BeforeStartEvent, CloudEmulatorRegistration<T>> beforeStart) where T : class, ICloudEmulator
    {
        var marker = builder.Services.SingleOrDefault(static service => service.ServiceType == typeof(CloudEmulatorRegistration<T>));

        if (marker?.ImplementationInstance is not CloudEmulatorRegistration<T> registration)
        {
            registration = new CloudEmulatorRegistration<T>();
            builder.Services.AddSingleton(registration);

            if (builder.ExecutionContext.IsRunMode)
            {
                builder.Eventing.Subscribe<BeforeStartEvent>((startEvent, _) =>
                {
                    beforeStart(startEvent, registration);
                    return Task.CompletedTask;
                });
            }
        }

        registration.Emulators.Add(emulator);
        return registration;
    }

    /// <param name="model">The model of the AppHost.</param>
    /// <param name="cloud">The cloud that the emulator stands for.</param>
    /// <param name="toolkitType">The emulator of the CommunityToolkit for the same cloud. It cannot run beside ours.</param>
    /// <param name="wayOut">What to do about the emulator of the CommunityToolkit, for the name of ours.</param>
    internal static T? SingleEnabledOrThrow<T>(DistributedApplicationModel model, string cloud, string toolkitType, Func<string, string> wayOut) where T : class, ICloudEmulator
    {
        T[] enabled = [.. model.Resources.OfType<T>().Where(static emulator => emulator.IsEnabled)];

        if (enabled.Length > 1)
        {
            throw new DistributedApplicationException($"Only one {cloud} cloud emulator may be enabled per AppHost. Found: {Names(enabled)}.");
        }

        if (enabled is not [var emulator])
        {
            return null;
        }

        IResource[] toolkitEmulators = [.. model.Resources.Where(resource => TypeNames.IsOrDerivesFrom(resource, toolkitType))];
        return toolkitEmulators.Length == 0
            ? emulator
            : throw new DistributedApplicationException(
                $"{cloud} cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with the CommunityToolkit Floci {cloud} emulator {Names(toolkitEmulators)}. " +
                $"Use one {cloud} emulator per AppHost: {wayOut(emulator.Name)}.");
    }

    internal static string Names(IEnumerable<IResource> resources) => string.Join(", ", resources.Select(static resource => $"'{resource.Name}'"));

    internal static void RequireSequentialHostedStartup(IServiceProvider services, ICloudEmulator emulator, string cloud)
    {
        // With concurrent startup, the Generic Host still starts Aspire's orchestrator after an earlier
        // hosted StartAsync fails, so the checks before the orchestrator could not stop anything.
        if (!services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStartConcurrently)
        {
            return;
        }

        throw new DistributedApplicationException(
            $"{cloud} cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with concurrent hosted-service startup: " +
            $"the {cloud} cloud emulator needs sequential hosted-service startup. " +
            $"Set {nameof(HostOptions)}.{nameof(HostOptions.ServicesStartConcurrently)} to false, " +
            $"or disable '{emulator.Name}' ({emulator.EnabledConfigurationKey}=false).");
    }

    /// <summary>Nothing waits for a disabled emulator. The log of the AppHost says which one is disabled.</summary>
    internal static void SwitchOffDisabled<T>(BeforeStartEvent startEvent, CloudEmulatorRegistration<T> registration, T? enabled, string cloud) where T : class, ICloudEmulator
    {
        List<string> droppedWaits = [];
        foreach (var resource in startEvent.Model.Resources)
        {
            foreach (var wait in resource.Annotations.OfType<WaitAnnotation>().Where(static wait => wait.Resource is T { IsEnabled: false }).ToArray())
            {
                // Aspire gates startup on this annotation, not on its separate display relationship.
                resource.Annotations.Remove(wait);
                droppedWaits.Add($"{resource.Name} -> {wait.Resource.Name}");
            }
        }

        var logger = startEvent.Services.GetRequiredService<ILogger<DistributedApplication>>();
        T[] disabled = [.. registration.Emulators.Where(static emulator => !emulator.IsEnabled)];

        if (disabled.Length == 0 || !logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var status = string.Join("; ", disabled.Select(emulator => $"{cloud} cloud emulator '{emulator.Name}' is disabled ({emulator.EnabledConfigurationKey}=false)"));
        LogDisabledEmulators(logger,
            status,
            enabled is null ? $"{cloud} resources use the configured {cloud} account" : $"{cloud} cloud emulator '{enabled.Name}' remains enabled",
            droppedWaits.Count == 0 ? "none" : string.Join(", ", droppedWaits));
    }

    [LoggerMessage(Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "{EmulatorStatus}; {Outcome}. Dropped waits: {DroppedWaits}.")]
    private static partial void LogDisabledEmulators(ILogger logger, string emulatorStatus, string outcome, string droppedWaits);
}

internal sealed class CloudEmulatorRegistration<T> where T : class, ICloudEmulator
{
    internal List<T> Emulators { get; } = [];

    internal bool ServicesRegistered { get; set; }
}
