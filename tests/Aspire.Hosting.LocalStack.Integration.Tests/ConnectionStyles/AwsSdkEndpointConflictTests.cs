using static Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure.ProbeScenario;

namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

[NotInParallel(TestLocks.Emulators)]
public sealed class AwsSdkEndpointConflictTests
{
    [Test]
    [Timeout(180_000)]
    public async Task Conflicting_Global_Endpoint_Fails_Only_The_Workloads_That_Set_It(CancellationToken cancellationToken)
    {
        const string customEndpoint = "http://127.0.0.1:1";
        var (builder, _) = await CreateAppHostAsync(cancellationToken);
        await using var ownedBuilder = builder;
        var executable = builder.AddProbeExecutable("conflicting-executable").WithEnvironment("AWS_ENDPOINT_URL", customEndpoint);
        var container = builder.AddContainer("conflicting-container", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest)
            .WithEntrypoint("/bin/true")
            .WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk)
            .WithEnvironment("AWS_ENDPOINT_URL", customEndpoint);
        var sibling = builder.AddProbeExecutable("sibling");
        await using var app = await builder.BuildAsync(cancellationToken);

        // The AppHost starts normally; neither conflicting workload may reach its process or container.
        await StartAndRecordImageAsync(app, "aws-sdk-global-endpoint-conflict", cancellationToken);
        await AssertRejectedAsync(app, executable.Resource, "executable.pid", cancellationToken);
        await AssertRejectedAsync(app, container.Resource, "container.id", cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync(sibling.Resource.Name, cancellationToken);
    }

    private static async Task AssertRejectedAsync(DistributedApplication app, IResource resource, string runtimeId,
        CancellationToken cancellationToken)
    {
        var update = await app.ResourceNotifications.WaitForResourceAsync(resource.Name,
            e => e.Snapshot.State?.Text is string state && (state == KnownResourceStates.Running
                || KnownResourceStates.TerminalStates.Contains(state, StringComparer.Ordinal)), cancellationToken);
        await Assert.That(update.Snapshot.State?.Text).IsEqualTo(KnownResourceStates.FailedToStart).Because(resource.Name);
        await Assert.That(update.Snapshot.Properties).DoesNotContain(property => property.Name == runtimeId && property.Value != null);

        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        List<string> lines = [];
        await foreach (var batch in logs.GetAllAsync(resource).WithCancellation(cancellationToken))
        {
            lines.AddRange(batch.Select(line => line.Content));
        }

        await Assert.That(lines).Contains(line => line.Contains($"Resource '{resource.Name}' sets 'AWS_ENDPOINT_URL'", StringComparison.Ordinal)
                && line.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)", StringComparison.Ordinal))
            .Because("the connection-style guard, not an unrelated startup error, rejected the workload");
    }
}
