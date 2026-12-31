using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal sealed partial class LocalStackLegacyConfigurationWarning : IDistributedApplicationEventingSubscriber
{
    public Task SubscribeAsync(IDistributedApplicationEventing eventing, DistributedApplicationExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        eventing.Subscribe<BeforeStartEvent>(static (start, _) =>
        {
            LogLegacySection(start.Services.GetRequiredService<ILogger<DistributedApplication>>(),
                LocalStackConfigurationKeys.LegacySection, LocalStackConfigurationKeys.Enabled);
            return Task.CompletedTask;
        });
        // `aspire run` does not show the log of the AppHost.
        eventing.Subscribe<BeforeResourceStartedEvent>(static (started, _) =>
        {
            if (started.Resource is LocalStackResource)
            {
                LogLegacySection(started.Services.GetRequiredService<ResourceLoggerService>().GetLogger(started.Resource),
                    LocalStackConfigurationKeys.LegacySection, LocalStackConfigurationKeys.Enabled);
            }

            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The '{LegacySection}' AppHost configuration section is ignored. Use '{EnabledKey}' to control enablement. See docs/UPGRADING.md.")]
    private static partial void LogLegacySection(ILogger logger, string legacySection, string enabledKey);
}
