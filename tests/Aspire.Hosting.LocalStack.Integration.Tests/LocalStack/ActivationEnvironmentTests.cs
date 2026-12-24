using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public class ActivationEnvironmentTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Legacy_Container_Keeps_An_AppHost_Setting_Gathered_Before_Start(CancellationToken cancellationToken)
    {
        const string setting = "ASPIRE_TEST_EARLY_ENVIRONMENT";
        const string sentinel = "synthetic-setting";
        var runtime = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration[LocalStackActivation.AuthToken] = "";
        var localStack = builder.AddLocalStack("early-environment", options => options.WithEnabled(true))
            .WithLegacyRuntime().WithEnvironment(setting, sentinel);
        builder.Eventing.Subscribe<BeforeStartEvent>(async (_, ct) =>
        {
            var gathered = await ExecutionConfigurationBuilder.Create(localStack.Resource)
                .WithEnvironmentVariablesConfig()
                .BuildAsync(builder.ExecutionContext, cancellationToken: ct);
            var gatheredMatches = gathered.EnvironmentVariables.Count(variable => variable.Key == setting && variable.Value == sentinel);
            await Assert.That(gatheredMatches).IsEqualTo(1).Because("the BeforeStart gather must see the AppHost setting");
        });
        await using var app = await builder.BuildAsync(cancellationToken);

        await app.StartAsync(cancellationToken);
        var started = await app.ResourceNotifications.WaitForResourceAsync(localStack.Resource.Name,
            update => update.Snapshot.HealthStatus == HealthStatus.Healthy
                || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart, cancellationToken);

        await Assert.That(started.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.Running);
        await Assert.That(started.Snapshot.Properties.Single(property => property.Name == DcpContainerSnapshotProperties.Id).Value)
            .IsNotNull();
        var settingMatches = started.Snapshot.EnvironmentVariables.Count(variable =>
            variable.IsFromSpec && variable.Name == setting && variable.Value == sentinel);
        await Assert.That(settingMatches).IsEqualTo(1).Because("the healthy DCP container must keep the AppHost setting");
    }
}
