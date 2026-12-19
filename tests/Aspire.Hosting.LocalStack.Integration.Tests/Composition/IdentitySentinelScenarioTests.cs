namespace Aspire.Hosting.LocalStack.Integration.Tests.Composition;

public class IdentitySentinelScenarioTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Container_With_User_Credentials_Never_Starts(CancellationToken cancellationToken)
    {
        const string key = "AWS_ACCESS_KEY_ID";
        var (builder, emulator) = await ProbeScenario.CreateAppHostAsync(cancellationToken);
        await using var testBuilder = builder;
        // This command makes no requests even if the container is accidentally started.
        var rejected = builder.AddContainer("credential-container", TestImages.AwsCliImage, TestImages.AwsCliTag)
            .WithImageSHA256(TestImages.AwsCliDigest).WithArgs("--version")
            .WithEnvironment(key, "AKIASYNTHETIC0000000");
        var sibling = builder.AddProbeExecutable("sibling");

        await AssertOnlyWorkloadFailsAsync(builder, emulator.Resource.Name, rejected.Resource, sibling.Resource.Name, key,
            "identity-sentinel-credentials", cancellationToken);
    }

    [Test]
    [Timeout(120_000)]
    public async Task Workload_With_A_Real_Aws_Endpoint_Never_Starts(CancellationToken cancellationToken)
    {
        const string key = "AWS_ENDPOINT_URL";
        var (builder, emulator) = await ProbeScenario.CreateAppHostAsync(cancellationToken);
        await using var testBuilder = builder;
        var rejected = builder.AddProbeProject("endpoint-project")
            .WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment(key, "https://s3.eu-central-1.amazonaws.com");
        var sibling = builder.AddProbeExecutable("sibling");

        await AssertOnlyWorkloadFailsAsync(builder, emulator.Resource.Name, rejected.Resource, sibling.Resource.Name, key,
            "identity-sentinel-endpoint", cancellationToken);
    }

    private static async Task AssertOnlyWorkloadFailsAsync(IDistributedApplicationTestingBuilder builder, string emulatorName,
        IResource rejected, string siblingName, string key, string scenarioGroup, CancellationToken cancellationToken)
    {
        await using var app = await builder.BuildAsync(cancellationToken);
        await ProbeScenario.StartAndRecordImageAsync(app, scenarioGroup, cancellationToken);
        var notifications = app.ResourceNotifications;
        var failure = await notifications.WaitForResourceAsync(rejected.Name,
            update => string.Equals(update.Snapshot.State?.Text, KnownResourceStates.FailedToStart, StringComparison.Ordinal),
            cancellationToken);

        // A DCP-created container or executable would have a creation timestamp, even if it never reached Running.
        await Assert.That(failure.Snapshot.CreationTimeStamp).IsNull();
        await Assert.That(failure.Snapshot.StartTimeStamp).IsNull();
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        await using var lines = logs.GetAllAsync(rejected).GetAsyncEnumerator(cancellationToken);
        var reported = await lines.MoveNextAsync()
            && lines.Current.Any(line => line.Content.Contains($"'{rejected.Name}' sets '{key}'", StringComparison.Ordinal));
        await Assert.That(reported).IsTrue();

        await notifications.WaitForResourceHealthyAsync(emulatorName, cancellationToken);
        await notifications.WaitForResourceHealthyAsync(siblingName, cancellationToken);
    }
}
