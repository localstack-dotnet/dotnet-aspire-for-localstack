namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public class ActivationGuardStartupTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Blank_Activation_Fails_Before_A_Container_Is_Created(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "";
        var localStack = builder.AddLocalStack("localstack-guard", options => options.WithEnabled(true));
        var starts = 0;
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(localStack.Resource, (_, _) =>
        {
            Interlocked.Increment(ref starts);
            return Task.CompletedTask;
        });
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
            throw new InvalidOperationException("The activation check did not reject startup."));
        await using var app = await builder.BuildAsync(cancellationToken);
        var notifications = app.ResourceNotifications;

        var error = await Assert.That(() => app.StartAsync(cancellationToken)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("'localstack-guard'").And.Contains("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(starts).IsEqualTo(0);
        if (notifications.TryGetCurrentState(localStack.Resource.Name, out var update))
        {
            await Assert.That(update.Snapshot.State?.Text).IsNotEqualTo(KnownResourceStates.Starting);
            await Assert.That(update.Snapshot.Properties
                .Where(property => property.Name == "container.id")
                .Select(property => property.Value).OfType<string>()).IsEmpty();
        }
    }
}
