using Microsoft.Extensions.Logging.Abstractions;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public sealed class ActivationGuardStartupTests
{
    private const string ResourceName = "localstack-guard";

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(120_000)]
    public async Task Blank_Activation_Fails_Before_A_Container_Is_Created(bool blankRawValue, CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "";
        var localStack = builder.AddLocalStack(ResourceName, options => options.WithEnabled(true));
        if (blankRawValue)
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", " ");
        }

        // The testing builder forwards each resource's log lines to an ILogger category named after the resource.
        using var capture = new GuardLogCapture(ResourceName);
        builder.Services.AddLogging(logging => logging.AddProvider(capture));
        await using var app = await builder.BuildAsync(cancellationToken);
        var snapshots = new List<CustomResourceSnapshot>();

        // Aspire reports a resource-creation failure through the resource state; StartAsync itself returns.
        var failed = CollectSnapshotsUntilFailedAsync(app.ResourceNotifications, snapshots, cancellationToken);
        await app.StartAsync(cancellationToken);
        await failed;

        // Completes only when the guard's error was forwarded; the timeout fails the test otherwise.
        var guardLog = await capture.Found.Task.WaitAsync(cancellationToken);
        await Assert.That(guardLog).Contains("LOCALSTACK_AUTH_TOKEN").And.Contains("WithAuthToken(")
            .And.Contains("A blank LOCALSTACK_AUTH_TOKEN set with WithEnvironment does not count")
            .And.Contains("a WithEnvironment value set after the package adds this check does not count");
        await Assert.That(snapshots[^1].State?.Text).IsEqualTo(KnownResourceStates.FailedToStart);
        foreach (var property in snapshots.SelectMany(snapshot => snapshot.Properties).Where(property => property.Name == DcpContainerSnapshotProperties.Id))
        {
            await Assert.That(property.Value?.ToString() ?? string.Empty).IsEqualTo(string.Empty);
        }
    }

    [Test]
    [Timeout(120_000)]
    public async Task Persistent_Explicit_Start_Fails_At_Creation_Before_A_Start_Command(CancellationToken cancellationToken)
    {
        var name = "explicit-guard-" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "";
            builder.AddLocalStack(name, options => options.WithEnabled(true))
                .WithContainerName(name).WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
            using var capture = new GuardLogCapture(name);
            builder.Services.AddLogging(logging => logging.AddProvider(capture));
            await using var app = await builder.BuildAsync(cancellationToken);

            // Aspire creates a persistent explicit-start container during StartAsync, before any start command, and
            // evaluates its environment then.
            await app.StartAsync(cancellationToken);
            using var created = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            created.CancelAfter(TimeSpan.FromSeconds(30));
            var snapshot = await WaitForStateAsync(app.ResourceNotifications, name, KnownResourceStates.FailedToStart, created.Token);

            await Assert.That(snapshot.State?.Text).IsEqualTo(KnownResourceStates.FailedToStart);
            await Assert.That(snapshot.Properties.Where(property => property.Name == DcpContainerSnapshotProperties.Id)
                .Select(property => property.Value?.ToString() ?? string.Empty)).All(static id => id.Length == 0);
            var guardLog = await capture.Found.Task.WaitAsync(cancellationToken);
            await Assert.That(guardLog).Contains("LOCALSTACK_AUTH_TOKEN").And.Contains("WithAuthToken(")
                .And.Contains("a WithEnvironment value set after the package adds this check does not count");
        }
        finally
        {
            await DockerCli.RemoveContainerAsync(name);
        }
    }

    /// <summary>Returns the first snapshot in the expected state, or the latest one if the token ends the wait first.</summary>
    private static async Task<CustomResourceSnapshot> WaitForStateAsync(
        ResourceNotificationService notifications, string name, string state, CancellationToken cancellationToken)
    {
        CustomResourceSnapshot? latest = null;
        try
        {
            await foreach (var update in notifications.WatchAsync(cancellationToken))
            {
                if (update.Resource.Name == name)
                {
                    latest = update.Snapshot;

                    if (latest.State?.Text == state)
                    {
                        return latest;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && latest is not null)
        {
            // Report the state the resource stayed in.
            return latest;
        }

        throw new InvalidOperationException($"No snapshot of '{name}' was published.");
    }

    private static async Task CollectSnapshotsUntilFailedAsync(
        ResourceNotificationService notifications, List<CustomResourceSnapshot> snapshots, CancellationToken cancellationToken)
    {
        // Ends at FailedToStart; the timeout fails the test otherwise.
        await foreach (var update in notifications.WatchAsync(cancellationToken))
        {
            if (update.Resource.Name != ResourceName)
            {
                continue;
            }

            snapshots.Add(update.Snapshot);

            if (update.Snapshot.State?.Text == KnownResourceStates.FailedToStart)
            {
                return;
            }
        }
    }

    private sealed class GuardLogCapture(string resourceName) : ILoggerProvider, ILogger
    {
        private readonly string _guardError = $"LocalStack resource '{resourceName}' needs an activation token";

        public TaskCompletionSource<string> Found { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(".Resources." + resourceName, StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception) + exception;

            if (text.Contains(_guardError, StringComparison.Ordinal))
            {
                Found.TrySetResult(text);
            }
        }

        public void Dispose()
        {
        }
    }
}
