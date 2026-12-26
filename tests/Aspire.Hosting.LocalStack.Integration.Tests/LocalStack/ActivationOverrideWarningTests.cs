namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public sealed class ActivationOverrideWarningTests
{
    private const string ResourceName = "localstack-override";
    private const string Warning = "LocalStack resource 'localstack-override' replaces the LOCALSTACK_AUTH_TOKEN value set with WithEnvironment";

    [Test]
    [Timeout(180_000)]
    public async Task Override_Warning_Reaches_The_Resource_Log_On_Each_Real_Start(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "synthetic-configured-token";

        // An absent custom image that is never pulled: Aspire evaluates the environment, the container never runs,
        // and the synthetic token goes nowhere.
        var localStack = builder.AddLocalStack(ResourceName, options => options.WithEnabled(true))
            .WithImage("localstack-dotnet-tests/absent-image", "never-pulled")
            .WithImagePullPolicy(ImagePullPolicy.Never);

        // Registered after AddLocalStack, so it runs after the package's own BeforeStart work.
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = await builder.BuildAsync(cancellationToken);
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();

        var firstStart = WaitForStartEndAsync(app.ResourceNotifications, cancellationToken);
        await app.StartAsync(cancellationToken);
        await firstStart;
        var logOfFirstStart = await ReadResourceLogAsync(logs, localStack.Resource, cancellationToken);
        await Assert.That(Warnings(logOfFirstStart)).IsEqualTo(1);

        // The start command restarts the resource: Aspire clears its callback cache and evaluates the environment again.
        var secondStart = WaitForStartEndAsync(app.ResourceNotifications, cancellationToken);
        await app.ResourceCommands.ExecuteCommandAsync(localStack.Resource, KnownResourceCommands.StartCommand, cancellationToken);
        await secondStart;
        var log = await ReadResourceLogAsync(logs, localStack.Resource, cancellationToken);

        await Assert.That(Warnings(log)).IsEqualTo(2);
        foreach (var value in new[] { "synthetic-configured-token", "synthetic-raw-token" })
        {
            await Assert.That(log.Any(line => line.Contains(value, StringComparison.Ordinal))).IsFalse();
        }
    }

    private static int Warnings(IEnumerable<string> log) => log.Count(static line => line.Contains(Warning, StringComparison.Ordinal));

    /// <summary>
    /// Returns every line the resource has logged so far. The warning is written while Aspire evaluates the environment,
    /// before it creates the container, so it is in the log before the start attempt ends.
    /// </summary>
    private static async Task<string[]> ReadResourceLogAsync(ResourceLoggerService logs, IResource resource, CancellationToken cancellationToken)
    {
        await using var batches = logs.WatchAsync(resource).WithCancellation(cancellationToken).GetAsyncEnumerator();
        return await batches.MoveNextAsync() ? [.. batches.Current.Select(static line => line.Content)] : [];
    }

    /// <summary>Completes when the next start attempt ends; this image never runs, so it ends in FailedToStart.</summary>
    private static async Task WaitForStartEndAsync(ResourceNotificationService notifications, CancellationToken cancellationToken)
    {
        var started = false;
        await foreach (var update in notifications.WatchAsync(cancellationToken))
        {
            if (update.Resource.Name != ResourceName)
            {
                continue;
            }

            var state = update.Snapshot.State?.Text;
            started |= state == KnownResourceStates.Starting;

            if (started && state == KnownResourceStates.FailedToStart)
            {
                return;
            }
        }
    }
}
