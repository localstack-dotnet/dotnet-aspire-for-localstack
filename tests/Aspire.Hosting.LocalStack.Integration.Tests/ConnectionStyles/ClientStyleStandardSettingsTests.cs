using System.Net.Sockets;
using static Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure.ProbeScenario;

namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

/// <summary>
/// A .NET project on the LocalStack.Client style carries the standard AWS endpoint and region next to its own
/// settings, so code that uses LocalStack.Client and code that uses the plain AWS SDK reach the same emulator.
/// </summary>
[NotInParallel([TestLocks.Emulators, TestLocks.AmbientIdentity])]
public sealed class ClientStyleStandardSettingsTests
{
    private const int ClosedPort = 1;
    private const int OtherClosedPort = 2;

    private static readonly Uri ClosedEndpoint = new($"http://{IPAddress.Loopback}:{ClosedPort}");
    private static readonly Uri OtherClosedEndpoint = new($"http://{IPAddress.Loopback}:{OtherClosedPort}");

    [Test]
    [Timeout(300_000)]
    [Arguments(LocalStackName)]
    [Arguments(FlociName)]
    public async Task Client_And_Plain_Sdk_Code_In_One_Project_Reach_The_Emulator(string emulatorName, CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var (builder, expected) = await CreateAppHostAsync(emulatorName, cancellationToken);
        var probe = builder.AddProbeProject("probe");
        await using var app = await builder.BuildAsync(cancellationToken);
        await StartAndRecordImageAsync(app, "client-style-standard-settings", cancellationToken);

        // Settings and identity come first. Nothing is requested until both setting families name the emulator, its
        // account and its region, so a regression cannot send a request to the real cloud.
        var emulator = GetEmulatorEndpoint(app).ToString().TrimEnd('/');
        var environment = await GetStartedEnvironmentAsync(app, probe.Resource, cancellationToken);
        var identity = await GetIdentityAsync(app, probe.Resource, cancellationToken);

        await Assert.That(environment["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(environment["AWS_ENDPOINT_URL"]).IsNotEmpty();
        await Assert.That(environment["AWS_ENDPOINT_URL"]).IsEqualTo(emulator);
        await Assert.That(environment["AWS_ENDPOINT_URL"])
            .IsEqualTo($"http://{environment["LocalStack__Config__LocalStackHost"]}:{environment["LocalStack__Config__EdgePort"]}");
        await Assert.That(environment["AWS_REGION"]).IsEqualTo(expected.Region);
        await Assert.That(environment["AWS_REGION"]).IsEqualTo(environment["LocalStack__Session__RegionName"]);
        await Assert.That(environment["AWS__Region"]).IsEqualTo(expected.Region);
        await Assert.That(identity.AccessKeyId).IsEqualTo(expected.AccessKeyId);
        await Assert.That(identity.HasSessionToken).IsFalse();
        await Assert.That(identity.Region).IsEqualTo(expected.Region);
        await Assert.That(identity.ServiceUrl?.TrimEnd('/')).IsEqualTo(emulator);

        var client = await GetRoundTripAsync(app, probe.Resource, ProbeWorkload.ClientRoundTripPath, cancellationToken);
        var plain = await GetRoundTripAsync(app, probe.Resource, ProbeWorkload.RoundTripPath, cancellationToken);

        await Assert.That(client.Bucket).IsNotEqualTo(plain.Bucket);
        foreach (var roundTrip in new[] { client, plain })
        {
            await Assert.That(roundTrip.Content).IsEqualTo(ProbeWorkload.RoundTripContent);
            await AssertBucketIsInTheEmulatorAsync(app, roundTrip.Bucket, cancellationToken);
            await AssertBucketIsInRegionAsync(app, roundTrip.Bucket, expected.Region, cancellationToken);
        }
    }

    /// <summary>
    /// The probe sends nothing unless its LocalStack.Client client provably reaches the endpoint the scenario names.
    /// Here the standard endpoint names a different port from the LocalStack.Client settings, which the package never
    /// writes. No emulator runs and both ports are closed loopback ports, so even a probe that ignored its guard could
    /// reach nothing else.
    /// </summary>
    [Test]
    [Timeout(180_000)]
    public async Task Client_Round_Trip_Refuses_To_Send_When_The_Two_Setting_Families_Name_Different_Endpoints(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var probe = AddOfflineProbe(builder, "diverging-probe", ClosedPort, OtherClosedEndpoint);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(probe.Resource.Name, cancellationToken);
        using var http = app.CreateHttpClient(probe.Resource.Name, "http");
        using var response = await http.GetAsync(ProbeWorkload.RoundTripRequest(ProbeWorkload.ClientRoundTripPath, ClosedEndpoint), cancellationToken);
        var reason = await response.Content.ReadAsStringAsync(cancellationToken);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict).Because(reason);
        await Assert.That(reason).Contains($"{IPAddress.Loopback}:{OtherClosedPort}").And.Contains($"{IPAddress.Loopback}:{ClosedPort}");
    }

    [Test]
    [Timeout(180_000)]
    public async Task Client_Round_Trip_Refuses_The_Standard_Endpoint_When_Its_Proxy_Differs(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        using var proxy = new LoopbackS3Listener();
        using var standard = new LoopbackS3Listener();
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var probe = AddOfflineProbe(builder, "different-proxy-probe", proxy.Endpoint.Port, standard.Endpoint);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(probe.Resource.Name, cancellationToken);
        using var http = app.CreateHttpClient(probe.Resource.Name, "http");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var listening = Task.WhenAll(proxy.AcceptAsync(stop.Token), standard.AcceptAsync(stop.Token));
        try
        {
            using var client = await http.GetAsync(ProbeWorkload.RoundTripRequest(ProbeWorkload.ClientRoundTripPath, standard.Endpoint), cancellationToken);
            await Assert.That((client.StatusCode, ProxyConnections: proxy.Connections, StandardConnections: standard.Connections))
                .IsEqualTo((HttpStatusCode.Conflict, 0, 0));

            // The refusal must come from the first-hop check, not from any other guard rule that also answers 409.
            var reason = await client.Content.ReadFromJsonAsync<string>(cancellationToken);
            await Assert.That(reason).StartsWith("The request would first go to ");
            await Assert.That(reason).EndsWith(
                $":{proxy.Endpoint.Port}, not to the emulator at {standard.Endpoint.Host}:{standard.Endpoint.Port}.");

            // The plain client uses the standard endpoint directly. The listener rejects the S3 request, so the probe returns 500.
            using var plain = await http.GetAsync(ProbeWorkload.RoundTripRequest(ProbeWorkload.RoundTripPath, standard.Endpoint), cancellationToken);
            await Assert.That((plain.StatusCode, ProxyConnections: proxy.Connections, StandardConnections: standard.Connections))
                .IsEqualTo((HttpStatusCode.InternalServerError, 0, 1));
        }
        finally
        {
            await stop.CancelAsync();
            await listening;
        }
    }

    /// <summary>
    /// A probe compares its client with the emulator endpoint that the scenario names, which is the one the AppHost
    /// allocated, never with its own settings: a client whose settings are consistent with each other still must not
    /// send to an endpoint the scenario did not name, and must not send when the scenario names none. The client targets
    /// closed loopback port 1 and the scenario names closed port 2, with no emulator, so even a probe that ignored its
    /// guard could reach nothing else.
    /// </summary>
    [Test]
    [Timeout(180_000)]
    public async Task Round_Trips_Refuse_To_Send_To_An_Endpoint_The_Scenario_Did_Not_Name(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var probe = AddOfflineProbe(builder, "agreeing-probe", ClosedPort, ClosedEndpoint);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(probe.Resource.Name, cancellationToken);
        using var http = app.CreateHttpClient(probe.Resource.Name, "http");
        foreach (var path in new[] { ProbeWorkload.ClientRoundTripPath, ProbeWorkload.RoundTripPath })
        {
            using var other = await http.GetAsync(ProbeWorkload.RoundTripRequest(path, OtherClosedEndpoint), cancellationToken);
            var reason = await other.Content.ReadAsStringAsync(cancellationToken);
            await Assert.That(other.StatusCode).IsEqualTo(HttpStatusCode.Conflict).Because($"{path} named another endpoint: {reason}");
            await Assert.That(reason).Contains($"{IPAddress.Loopback}:{ClosedPort}").And.Contains($"{IPAddress.Loopback}:{OtherClosedPort}");

            using var unnamed = await http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
            await Assert.That(unnamed.StatusCode).IsEqualTo(HttpStatusCode.Conflict).Because($"{path} was not told where the emulator is.");

            // Control: naming the endpoint the client targets lets the request through, which proves that the named endpoint
            // is what decides. Nothing listens on the closed port, so the SDK then fails instead of answering.
            using var same = await http.GetAsync(ProbeWorkload.RoundTripRequest(path, ClosedEndpoint), cancellationToken);
            await Assert.That(same.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError).Because($"{path} names a closed port that its client targets.");
        }
    }

    /// <summary>
    /// A probe in an AppHost that has no emulator. The LocalStack.Client settings name the loopback port
    /// <paramref name="localStackPort"/>, and <c>AWS_ENDPOINT_URL</c> names <paramref name="standardEndpoint"/>. The
    /// identity and region are explicit and synthetic, so nothing resolves from the machine.
    /// </summary>
    private static IResourceBuilder<ExecutableResource> AddOfflineProbe(
        IDistributedApplicationTestingBuilder builder, string name, int localStackPort, Uri standardEndpoint) =>
        builder.AddProbeExecutable(name)
            .WithEnvironment("LocalStack__UseLocalStack", bool.TrueString)
            .WithEnvironment("LocalStack__Session__AwsAccessKeyId", EmulatorAccessKeyId)
            .WithEnvironment("LocalStack__Session__AwsAccessKey", EmulatorSecretAccessKey)
            .WithEnvironment("LocalStack__Session__RegionName", Region)
            .WithEnvironment("LocalStack__Config__LocalStackHost", IPAddress.Loopback.ToString())
            .WithEnvironment("LocalStack__Config__UseSsl", bool.FalseString)
            .WithEnvironment("LocalStack__Config__EdgePort", localStackPort.ToString(CultureInfo.InvariantCulture))
            .WithEnvironment("AWS_ENDPOINT_URL", standardEndpoint.ToString())
            .WithEnvironment("AWS_REGION", Region)
            .WithEnvironment("AWS_ACCESS_KEY_ID", EmulatorAccessKeyId)
            .WithEnvironment("AWS_SECRET_ACCESS_KEY", EmulatorSecretAccessKey)
            .WithEnvironment("AWS_EC2_METADATA_DISABLED", bool.TrueString.ToLowerInvariant());

    private static async Task AssertBucketIsInRegionAsync(DistributedApplication app, string bucket, string region, CancellationToken cancellationToken)
    {
        var endpoint = GetEmulatorEndpoint(app);
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var client = LocalStackTestHelpers.CreateS3Client(endpoint.ToString(), region);
        var location = await client.GetBucketLocationAsync(bucket, cancellationToken);

        // S3 reports its first region, us-east-1, as an empty location.
        var actual = string.IsNullOrEmpty(location.Location?.Value) ? RegionEndpoint.USEast1.SystemName : location.Location.Value;
        await Assert.That(actual).IsEqualTo(region).Because($"Bucket '{bucket}' must be created in the emulator region.");
    }

    private sealed class LoopbackS3Listener : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _connections;

        public LoopbackS3Listener()
        {
            _listener.Start();
            Endpoint = new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), ((IPEndPoint)_listener.LocalEndpoint).Port).Uri;
        }

        public Uri Endpoint { get; }

        public int Connections => Volatile.Read(ref _connections);

        public void Dispose() => _listener.Dispose();

        public async Task AcceptAsync(CancellationToken cancellationToken)
        {
            ReadOnlyMemory<byte> rejection = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var connection = await _listener.AcceptTcpClientAsync(cancellationToken);
                    Interlocked.Increment(ref _connections);
                    await connection.GetStream().WriteAsync(rejection, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}
