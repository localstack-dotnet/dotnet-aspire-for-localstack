namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>Starts a scenario AppHost with an emulator and drives the connection-style probe that runs in it.</summary>
internal static class ProbeScenario
{
    internal const string EmulatorAccessKeyId = "emulator-synthetic-id";
    internal const string EmulatorSecretAccessKey = "emulator-synthetic-secret";
    internal const string Region = "eu-central-1";

    internal static async Task<(IDistributedApplicationTestingBuilder Builder, IResourceBuilder<LocalStackResource> LocalStack)> CreateAppHostAsync(
        CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
            options => options.WithEnabled(true).WithRegion(Region).WithCredentials(EmulatorAccessKeyId, EmulatorSecretAccessKey)));
        return (builder, localStack);
    }

    internal static async Task StartAndRecordImageAsync(DistributedApplication app, string scenarioGroup, CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await runtime.WriteStartedImageReceiptAsync(app, "localstack", scenarioGroup, cancellationToken);
    }

    internal static async Task<ProbeIdentity> GetIdentityAsync(DistributedApplication app, IResource probe, CancellationToken cancellationToken)
    {
        await app.ResourceNotifications.WaitForResourceHealthyAsync(probe.Name, cancellationToken);
        using var client = app.CreateHttpClient(probe.Name, "http");
        return await client.GetFromJsonAsync<ProbeIdentity>(new Uri(ProbeWorkload.IdentityPath, UriKind.Relative), JsonSerializerOptions.Web,
            cancellationToken) ?? throw new InvalidOperationException("The probe returned no identity.");
    }

    internal static async Task<ProbeRoundTrip> GetRoundTripAsync(DistributedApplication app, IResource probe, string path,
        CancellationToken cancellationToken)
    {
        // A host process does not wait for the emulator; the scenario does, before it asks for a request.
        await app.ResourceNotifications.WaitForResourceHealthyAsync("localstack", cancellationToken);

        // The probe sends nothing unless its client provably reaches the endpoint the AppHost allocated for it, which is
        // the address this host process is meant to see. The scenario names it; the probe does not take it from its own settings.
        using var client = app.CreateHttpClient(probe.Name, "http");
        return await client.GetFromJsonAsync<ProbeRoundTrip>(ProbeWorkload.RoundTripRequest(path, app.GetEndpoint("localstack", "http")),
            JsonSerializerOptions.Web, cancellationToken) ?? throw new InvalidOperationException("The probe returned no round trip.");
    }

    /// <summary>The environment the AppHost gave the resource, without what the process inherited from the AppHost.</summary>
    internal static async Task<Dictionary<string, string>> GetStartedEnvironmentAsync(DistributedApplication app, IResource resource,
        CancellationToken cancellationToken)
    {
        var started = await app.ResourceNotifications.WaitForResourceAsync(resource.Name,
            update => string.Equals(update.Snapshot.State?.Text, KnownResourceStates.Running, StringComparison.Ordinal), cancellationToken);
        return started.Snapshot.EnvironmentVariables.Where(entry => entry.IsFromSpec)
            .ToDictionary(entry => entry.Name, entry => entry.Value ?? string.Empty, StringComparer.Ordinal);
    }

    internal static async Task AssertBucketIsInTheEmulatorAsync(DistributedApplication app, string bucket, CancellationToken cancellationToken)
    {
        var endpoint = app.GetEndpoint("localstack", "http");
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var client = LocalStackTestHelpers.CreateS3Client(endpoint.ToString(), Region);
        var buckets = await client.ListBucketsAsync(cancellationToken);
        await Assert.That(buckets.Buckets.Select(entry => entry.BucketName)).Contains(bucket);
    }
}
