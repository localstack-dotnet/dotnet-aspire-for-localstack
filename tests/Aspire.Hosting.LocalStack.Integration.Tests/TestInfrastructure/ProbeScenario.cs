using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>Starts a scenario AppHost with an emulator and drives the connection-style probe that runs in it.</summary>
internal static class ProbeScenario
{
    internal const string EmulatorAccessKeyId = "emulator-synthetic-id";
    internal const string EmulatorSecretAccessKey = "emulator-synthetic-secret";
    internal const string Region = "eu-central-1";

    /// <summary>The resource names of the backends that a shared scenario runs on.</summary>
    internal const string LocalStackName = "localstack";
    internal const string FlociName = "floci";

    internal static async Task<(IDistributedApplicationTestingBuilder Builder, IResourceBuilder<LocalStackResource> LocalStack)> CreateAppHostAsync(
        CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
            options => options.WithEnabled(true).WithRegion(Region).WithCredentials(EmulatorAccessKeyId, EmulatorSecretAccessKey)));
        return (builder, localStack);
    }

    /// <summary>
    /// An AppHost with one emulator, for a scenario that every AWS backend has to pass. Floci is declared the way a user
    /// starts with it: one call without an option.
    /// </summary>
    internal static async Task<(IDistributedApplicationTestingBuilder Builder, ScenarioEmulator Emulator)> CreateAppHostAsync(
        string emulatorName, CancellationToken cancellationToken)
    {
        if (string.Equals(emulatorName, LocalStackName, StringComparison.Ordinal))
        {
            var (localStackBuilder, _) = await CreateAppHostAsync(cancellationToken);
            return (localStackBuilder, new ScenarioEmulator(EmulatorAccessKeyId, Region));
        }

        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        builder.AddFlociForAws();
        return (builder, new ScenarioEmulator(new FlociAwsHostingOptions().AccessKeyId, RegionEndpoint.USEast1.SystemName));
    }

    /// <summary>The address that the AppHost allocated for its emulator on this machine.</summary>
    internal static Uri GetEmulatorEndpoint(DistributedApplication app) => app.GetEndpoint(GetEmulator(app).Name, "http");

    /// <summary>Starts the AppHost and records the image of the LocalStack runtime under test. Floci has one runtime and needs no record.</summary>
    internal static async Task StartAndRecordImageAsync(DistributedApplication app, string scenarioGroup, CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        if (GetEmulator(app) is LocalStackResource localStack)
        {
            await runtime.WriteStartedImageReceiptAsync(app, localStack.Name, scenarioGroup, cancellationToken);
        }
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
        await app.ResourceNotifications.WaitForResourceHealthyAsync(GetEmulator(app).Name, cancellationToken);

        // The probe sends nothing unless its client provably reaches the endpoint the AppHost allocated for it, which is
        // the address this host process is meant to see. The scenario names it; the probe does not take it from its own settings.
        using var client = app.CreateHttpClient(probe.Name, "http");
        return await client.GetFromJsonAsync<ProbeRoundTrip>(ProbeWorkload.RoundTripRequest(path, GetEmulatorEndpoint(app)),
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
        var endpoint = GetEmulatorEndpoint(app);
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var client = LocalStackTestHelpers.CreateS3Client(endpoint.ToString(), Region);
        var buckets = await client.ListBucketsAsync(cancellationToken);
        await Assert.That(buckets.Buckets.Select(entry => entry.BucketName)).Contains(bucket);
    }

    private static IAwsEmulatorBackend GetEmulator(DistributedApplication app) =>
        app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<IAwsEmulatorBackend>().Single();
}

/// <summary>The identity and region that the emulator of a shared scenario gives to every workload.</summary>
internal sealed record ScenarioEmulator(string AccessKeyId, string Region);
