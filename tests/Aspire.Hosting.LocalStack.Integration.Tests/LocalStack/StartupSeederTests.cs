using Amazon.Runtime;
using Amazon.SimpleEmail;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Amazon.SimpleEmail.Model;
using static Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure.ProbeScenario;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class StartupSeederTests
{
    private const string ProjectEmail = "project-seeder@example.com";
    private const string ContainerEmail = "container-seeder@example.com";

    [Test]
    [Timeout(420_000)]
    public async Task Seeder_Completes_Before_Its_Consumers(CancellationToken cancellationToken)
    {
        var first = await RunSeederAppHostAsync(writeReceipt: true, cancellationToken);
        var second = await RunSeederAppHostAsync(writeReceipt: false, cancellationToken);

        await Assert.That(second.LocalStackContainerId).IsNotEqualTo(first.LocalStackContainerId);
        await Assert.That(second.ProjectSeederExitCode).IsEqualTo(0);
        await Assert.That(second.ContainerSeederExitCode).IsEqualTo(0);
        await Assert.That(second.ProjectConsumerExitCode).IsEqualTo(0);
        await Assert.That(second.ContainerConsumerExitCode).IsEqualTo(0);
    }

    private static async Task<SeederRunResult> RunSeederAppHostAsync(bool writeReceipt, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("startup-seeder-");
        try
        {
            var (builder, localStack) = await CreateAppHostAsync(cancellationToken);
            var graph = AddSeederGraph(builder, localStack, directory.FullName);

            Dictionary<string, DateTimeOffset> completedAt = [with(StringComparer.Ordinal)];
            Dictionary<string, DateTimeOffset> healthyAt = [with(StringComparer.Ordinal)];
            await using var app = await builder.BuildAsync(cancellationToken);
            using var watcherCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watcher = ObserveLifecycleAsync(app.ResourceNotifications, completedAt, healthyAt, watcherCts.Token);

            try
            {
                if (writeReceipt)
                {
                    await StartAndRecordImageAsync(app, "startup-seeder", cancellationToken);
                }
                else
                {
                    await app.StartAsync(cancellationToken);
                }

                var result = await AssertSeederOutcomesAsync(app, localStack.Resource.Name, graph, cancellationToken);
                await watcherCts.CancelAsync();
                var observedEvents = await watcher;
                await Assert.That(observedEvents).IsGreaterThan(0);

                await AssertUnrelatedFinishesBeforeHealthyAsync(graph, localStack.Resource.Name, completedAt, healthyAt);
                return result;
            }
            finally
            {
                if (!watcherCts.IsCancellationRequested)
                {
                    await watcherCts.CancelAsync();
                    _ = await watcher;
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static SeederGraph AddSeederGraph(
        IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack, string directory)
    {
        // .NET project seeder: no WithReference and no environment calls; only WaitFor so it waits until LocalStack is up.
        var projectSeeder = builder.AddProbeSeederProject("seeder-project", ProjectEmail)
            .WaitFor(localStack);
        var projectConsumer = builder.AddProbeIdentityCheckProject("consumer-project", ProjectEmail)
            .WaitForCompletion(projectSeeder);

        // Prebuilt container seeder: WithReference is the auto-wiring signal and wait, with no manual endpoint or credential settings.
        var containerSeeder = builder.AddContainer("seeder-container", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest)
            .WithEntrypoint("/bin/sh")
            .WithArgs("-c", $"sleep 2 && aws ses verify-email-identity --email-address {ContainerEmail}")
            .WithReference(localStack);
        var containerConsumer = builder.AddContainer("consumer-container", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest)
            .WithEntrypoint("/bin/sh")
            .WithArgs("-c", $"aws ses list-identities --identity-type EmailAddress --query 'Identities' --output text | tr '\\t' '\\n' | grep -Fx '{ContainerEmail}'")
            .WithReference(localStack)
            .WaitForCompletion(containerSeeder);

        var failingSeeder = builder.AddContainer("seeder-failing", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest)
            .WithEntrypoint("/bin/sh")
            .WithArgs("-c", "echo 'intentional seeder failure' >&2; exit 17")
            .WithReference(localStack);
        var blockedConsumer = builder.AddContainer("consumer-blocked", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest)
            .WithEntrypoint("/bin/sh")
            .WithArgs("-c", "echo 'must-not-run' && exit 0")
            .WaitForCompletion(failingSeeder);

        var shell = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
            : "/bin/sh";
        var unrelated = builder.AddExecutable("unrelated", shell, directory, "-c", "echo unrelated-ok");

        return new SeederGraph(
            projectSeeder.Resource,
            projectConsumer.Resource,
            containerSeeder.Resource,
            containerConsumer.Resource,
            failingSeeder.Resource,
            blockedConsumer.Resource,
            unrelated.Resource);
    }

    private static async Task<SeederRunResult> AssertSeederOutcomesAsync(
        DistributedApplication app, string localStackName, SeederGraph graph, CancellationToken cancellationToken)
    {
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        var localStackEvent = await notifications.WaitForResourceHealthyAsync(localStackName, cancellationToken);
        var containerId = localStackEvent.Snapshot.Properties
            .Single(property => property.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException("The healthy emulator had no container ID.");

        var projectSeederEvent = await WaitForTerminalAsync(notifications, graph.ProjectSeeder.Name, cancellationToken);
        var containerSeederEvent = await WaitForTerminalAsync(notifications, graph.ContainerSeeder.Name, cancellationToken);
        var projectConsumerEvent = await WaitForTerminalAsync(notifications, graph.ProjectConsumer.Name, cancellationToken);
        var containerConsumerEvent = await WaitForTerminalAsync(notifications, graph.ContainerConsumer.Name, cancellationToken);
        var failingSeederEvent = await WaitForTerminalAsync(notifications, graph.FailingSeeder.Name, cancellationToken);
        var blockedConsumerEvent = await WaitForTerminalAsync(notifications, graph.BlockedConsumer.Name, cancellationToken);
        var unrelatedEvent = await WaitForTerminalAsync(notifications, graph.Unrelated.Name, cancellationToken);

        // DCP records when each process or container actually started and stopped. A consumer that exits quickly
        // can reach its terminal state without a Running snapshot ever being published, so observed states cannot order it.
        await AssertStartedAfterStopAsync(projectConsumerEvent.Snapshot, graph.ProjectConsumer, projectSeederEvent.Snapshot, graph.ProjectSeeder);
        await AssertStartedAfterStopAsync(containerConsumerEvent.Snapshot, graph.ContainerConsumer, containerSeederEvent.Snapshot, graph.ContainerSeeder);
        await Assert.That(blockedConsumerEvent.Snapshot.StartTimeStamp).IsNull();

        await Assert.That(projectSeederEvent.Snapshot.ExitCode).IsEqualTo(0);
        await Assert.That(containerSeederEvent.Snapshot.ExitCode).IsEqualTo(0);
        await Assert.That(projectConsumerEvent.Snapshot.ExitCode).IsEqualTo(0);
        await Assert.That(containerConsumerEvent.Snapshot.ExitCode).IsEqualTo(0);
        await Assert.That(failingSeederEvent.Snapshot.ExitCode).IsEqualTo(17);
        await Assert.That(blockedConsumerEvent.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.FailedToStart);
        await Assert.That(blockedConsumerEvent.Snapshot.ExitCode).IsNull();
        await Assert.That(unrelatedEvent.Snapshot.ExitCode).IsEqualTo(0);

        var blockedLogs = await ReadAllLogsAsync(app, graph.BlockedConsumer, cancellationToken);
        await Assert.That(blockedLogs).Contains("seeder-failing");
        await Assert.That(blockedLogs).Contains("17");
        await Assert.That(blockedLogs).DoesNotContain("must-not-run");

        var unrelatedLogs = await ReadAllLogsAsync(app, graph.Unrelated, cancellationToken);
        await Assert.That(unrelatedLogs).Contains("unrelated-ok");

        await AssertAutoWiredEnvironmentAsync(app, projectSeederEvent.Snapshot, containerSeederEvent.Snapshot);
        await AssertVerifiedEmailIdentitiesAsync(app.GetEndpoint(localStackName, "http"), [ProjectEmail, ContainerEmail], cancellationToken);

        return new SeederRunResult(
            containerId,
            projectSeederEvent.Snapshot.ExitCode ?? -1,
            containerSeederEvent.Snapshot.ExitCode ?? -1,
            projectConsumerEvent.Snapshot.ExitCode ?? -1,
            containerConsumerEvent.Snapshot.ExitCode ?? -1);
    }

    private static async Task AssertUnrelatedFinishesBeforeHealthyAsync(
        SeederGraph graph,
        string localStackName,
        Dictionary<string, DateTimeOffset> completedAt,
        Dictionary<string, DateTimeOffset> healthyAt)
    {
        // The unrelated workload declares no wait, so it must finish before the emulator first reports healthy.
        // A WaitFor(localStack) or WaitForCompletion(seeder) on it would push its completion past that point.
        await Assert.That(completedAt[graph.Unrelated.Name]).IsLessThan(healthyAt[localStackName]);
    }

    private static async Task AssertStartedAfterStopAsync(
        CustomResourceSnapshot consumer, IResource consumerResource, CustomResourceSnapshot seeder, IResource seederResource)
    {
        var consumerStart = consumer.StartTimeStamp
            ?? throw new InvalidOperationException($"DCP reported no start time for '{consumerResource.Name}'.");
        var seederStop = seeder.StopTimeStamp
            ?? throw new InvalidOperationException($"DCP reported no stop time for '{seederResource.Name}'.");
        await Assert.That(consumerStart).IsGreaterThanOrEqualTo(seederStop);
    }

    private static async Task<int> ObserveLifecycleAsync(
        ResourceNotificationService notifications,
        Dictionary<string, DateTimeOffset> completedAt,
        Dictionary<string, DateTimeOffset> healthyAt,
        CancellationToken cancellationToken)
    {
        var count = 0;
        try
        {
            await foreach (var update in notifications.WatchAsync(cancellationToken))
            {
                count++;
                var name = update.Resource.Name;
                var state = update.Snapshot.State?.Text;
                var now = DateTimeOffset.UtcNow;
                if (KnownResourceStates.TerminalStates.Contains(state ?? string.Empty, StringComparer.Ordinal))
                {
                    completedAt.TryAdd(name, now);
                }

                if (update.Snapshot.HealthStatus == HealthStatus.Healthy)
                {
                    healthyAt.TryAdd(name, now);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return count;
        }

        return count;
    }

    private static Task<ResourceEvent> WaitForTerminalAsync(
        ResourceNotificationService notifications, string resourceName, CancellationToken cancellationToken) =>
        notifications.WaitForResourceAsync(resourceName,
            update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
            cancellationToken);

    private static async Task AssertAutoWiredEnvironmentAsync(
        DistributedApplication app, CustomResourceSnapshot projectSnapshot, CustomResourceSnapshot containerSnapshot)
    {
        var hostEndpoint = app.GetEndpoint("localstack", "http").ToString().TrimEnd('/');
        var projectEnv = projectSnapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
            .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
        await Assert.That(projectEnv["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(projectEnv["LocalStack__Session__AwsAccessKeyId"]).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(projectEnv["LocalStack__Session__AwsAccessKey"]).IsEqualTo(EmulatorSecretAccessKey);
        await Assert.That(projectEnv["LocalStack__Session__RegionName"]).IsEqualTo(Region);
        await Assert.That(projectEnv["AWS_ACCESS_KEY_ID"]).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(projectEnv["AWS_SECRET_ACCESS_KEY"]).IsEqualTo(EmulatorSecretAccessKey);
        await Assert.That(projectEnv["AWS_REGION"]).IsEqualTo(Region);
        await Assert.That(projectEnv["AWS_ENDPOINT_URL"].TrimEnd('/')).IsEqualTo(hostEndpoint);

        var containerEnv = containerSnapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
            .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
        await Assert.That(containerEnv["LocalStack__UseLocalStack"]).IsEqualTo("False");
        await Assert.That(containerEnv["AWS_ACCESS_KEY_ID"]).IsEqualTo(EmulatorAccessKeyId);
        await Assert.That(containerEnv["AWS_SECRET_ACCESS_KEY"]).IsEqualTo(EmulatorSecretAccessKey);
        await Assert.That(containerEnv["AWS_REGION"]).IsEqualTo(Region);
        await Assert.That(containerEnv["AWS_ENDPOINT_URL"]).IsEqualTo("http://localstack.dev.internal:4566");
    }

    private static async Task AssertVerifiedEmailIdentitiesAsync(
        Uri endpoint, string[] expectedEmails, CancellationToken cancellationToken)
    {
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var sesClient = new AmazonSimpleEmailServiceClient(
            new BasicAWSCredentials(EmulatorAccessKeyId, EmulatorSecretAccessKey),
            new AmazonSimpleEmailServiceConfig
            {
                ServiceURL = endpoint.ToString(),
                AuthenticationRegion = Region,
                MaxErrorRetry = 0,
            });
        var response = await sesClient.ListIdentitiesAsync(
            new ListIdentitiesRequest { IdentityType = IdentityType.EmailAddress },
            cancellationToken);
        foreach (var email in expectedEmails)
        {
            await Assert.That(response.Identities).Contains(email);
        }
    }

    private static async Task<string> ReadAllLogsAsync(DistributedApplication app, IResource resource, CancellationToken cancellationToken)
    {
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        List<string> lines = [];
        await foreach (var batch in logs.GetAllAsync(resource).WithCancellation(cancellationToken))
        {
            lines.AddRange(batch.Select(static line => line.Content));
        }

        return string.Join('\n', lines);
    }

    private sealed record SeederGraph(
        IResource ProjectSeeder,
        IResource ProjectConsumer,
        IResource ContainerSeeder,
        IResource ContainerConsumer,
        IResource FailingSeeder,
        IResource BlockedConsumer,
        IResource Unrelated);

    private sealed record SeederRunResult(
        string LocalStackContainerId,
        int ProjectSeederExitCode,
        int ContainerSeederExitCode,
        int ProjectConsumerExitCode,
        int ContainerConsumerExitCode);
}
