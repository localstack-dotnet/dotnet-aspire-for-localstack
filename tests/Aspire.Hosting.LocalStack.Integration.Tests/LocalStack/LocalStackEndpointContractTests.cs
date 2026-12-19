using System.Net.Sockets;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class LocalStackEndpointContractTests
{
    private const string ConsumerImage = "curlimages/curl";
    private const string ConsumerTag = "8.23.0";
    private const string ConsumerDigest = "3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93";
    private const int ConnectFailedExitCode = 7;
    private const string QueueRoundTrip = "queue-url-roundtrip-ok";

    /// <summary>
    /// Creates a queue through the auto-wired endpoint, then sends to and receives from the returned QueueUrl.
    /// Each phase exits with its own code, above curl's own exit codes, so a failure names the phase.
    /// </summary>
    private const string QueueProbe = """
        set -u
        # Do not send a request unless the auto-wired endpoint is the expected local address.
        [ "$AWS_ENDPOINT_URL" = "$1" ] || exit 120
        sqs() {
          curl --disable --silent --fail --noproxy '*' --max-time 30 \
            --aws-sigv4 'aws:amz:us-east-1:sqs' --user 'test:test' \
            --data 'Version=2012-11-05' "$@"
        }
        queue_name="queue-url-probe-$2"
        result=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=CreateQueue' --data-urlencode "QueueName=$queue_name") || exit 121
        queue_url=$(printf '%s' "$result" | sed -n 's|.*<QueueUrl>\([^<]*\)</QueueUrl>.*|\1|p')
        case "$queue_url" in
          "$1"/*) ;;
          *) exit 122 ;;
        esac
        sqs "$queue_url" --data 'Action=SendMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data-urlencode 'MessageBody=queue-url-sentinel' >/dev/null || exit 123
        result=$(sqs "$queue_url" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=5') || exit 124
        case "$result" in
          *'<Body>queue-url-sentinel</Body>'*) printf '%s\n' 'queue-url-roundtrip-ok' ;;
          *) exit 125 ;;
        esac
        """;

    private static readonly Dictionary<int, string> QueueProbePhases = new()
    {
        [0] = "round trip",
        [120] = "endpoint precondition",
        [121] = "CreateQueue request",
        [122] = "QueueUrl authority",
        [123] = "SendMessage to the returned QueueUrl",
        [124] = "ReceiveMessage from the returned QueueUrl",
        [125] = "received message body",
    };

    /// <summary>
    /// Sends the request the way a LocalStack.Client S3 client does: LocalStack is the HTTP proxy
    /// for the regional AWS endpoint. Refuse unexpected identities rather than printing or signing with them.
    /// </summary>
    private const string ConsumerScript = """
        set -eu
        [ "$LocalStack__Session__RegionName" = 'eu-central-1' ] &&
        [ "$LocalStack__Session__AwsAccessKeyId" = 'test' ] &&
        [ "$LocalStack__Session__AwsAccessKey" = 'test' ] &&
        [ "$LocalStack__Session__AwsSessionToken" = 'test' ] || exit 23
        response=$(curl --disable --silent --fail --max-time 30 --noproxy '' \
          --aws-sigv4 'aws:amz:eu-central-1:s3' --user 'test:test' \
          -H 'x-amz-security-token: test' \
          --proxy "http://${LocalStack__Config__LocalStackHost}:${LocalStack__Config__EdgePort}" \
          'http://s3.eu-central-1.amazonaws.com/')
        printf '%s\n' "$response" | grep -F -q "<Name>${EXPECTED_BUCKET}</Name>" || exit 24
        """;

    [Test]
    public async Task Consumer_Session_Should_Reject_Another_Host_With_The_Allocated_Port()
    {
        var emulator = new Uri("http://localhost:4566/");
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "True",
            ["LocalStack__Config__LocalStackHost"] = "wrong-emulator.localhost",
            ["LocalStack__Config__EdgePort"] = "4566",
            ["LocalStack__Config__UseSsl"] = "False",
            ["LocalStack__Session__AwsAccessKeyId"] = "test",
            ["LocalStack__Session__AwsAccessKey"] = "test",
            ["LocalStack__Session__RegionName"] = "eu-central-1",
        };

        var failure = await Assert.That(() => LocalStackTestHelpers.CreateConsumerSession(settings, emulator))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(failure?.Message).Contains("LocalStack__Config__LocalStackHost");
    }

    [Test]
    public async Task Host_And_Managed_Container_Client_Requests_Use_Their_Own_Network(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("endpoint-contract-");
        try
        {
            await VerifyConsumersAsync(directory.FullName, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Timeout(180_000)]
    public async Task Host_Executable_Sends_To_The_Returned_QueueUrl_With_A_Pinned_Host_Port(CancellationToken cancellationToken)
    {
        using var portReservation = new TcpListener(IPAddress.Loopback, 0);
        portReservation.Start();
        var port = ((IPEndPoint)portReservation.LocalEndpoint).Port;
        portReservation.Stop();
        await Assert.That(port).IsNotEqualTo(4566);

        await VerifyQueueUrlAsync(port, "queue-url-host", cancellationToken);
    }

    [Test]
    [Timeout(180_000)]
    public async Task Container_Sends_To_The_Returned_QueueUrl_From_The_Container_Network(CancellationToken cancellationToken) =>
        await VerifyQueueUrlAsync(null, "queue-url-container", cancellationToken);

    private static async Task VerifyQueueUrlAsync(int? hostPort, string scenario, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("queue-url-");
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
            var localStack = runtime.ConfigureContainer(builder.AddLocalStack("queue-emulator",
                options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")));
            await runtime.WriteImageReceiptAsync(localStack.Resource, scenario, runtime.OutputDirectory, cancellationToken);
            localStack.WithEndpoint("http", endpoint => endpoint.Port = hostPort);
            var template = Path.Combine(directory.FullName, "ready.json");
            await File.WriteAllTextAsync(template, """
                {"Resources":{"Ready":{"Type":"AWS::SQS::Queue"}},"Outputs":{"Signal":{"Value":"ready"}}}
                """, cancellationToken);
            var seed = builder.AddAWSCloudFormationTemplate("signal", template);
            var probe = AddQueueProbe(builder, localStack, seed, directory.FullName, hostPort);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await AssertQueueProbeAsync(app, probe, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IResource AddQueueProbe(IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack,
        IResourceBuilder<ICloudFormationTemplateResource> seed, string directory, int? hostPort)
    {
        // Neither probe sets an endpoint: the host executable is auto-wired as a host process and the container by its
        // wait on the CloudFormation template, both with the AWS SDK connection style.
        var marker = Guid.NewGuid().ToString("N");
        if (hostPort is int port)
        {
            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
                : "/bin/sh";
            var endpoint = new UriBuilder(Uri.UriSchemeHttp, "localhost", port).Uri.GetLeftPart(UriPartial.Authority);
            return builder.AddExecutable("host-queue-probe", shell, directory, "-c", QueueProbe, "--", endpoint, marker)
                .WaitFor(seed).Resource;
        }

        // On the container network Aspire addresses the emulator as <resource name>.dev.internal on its container port.
        var targetPort = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single().TargetPort
            ?? throw new InvalidOperationException("The emulator endpoint has no container port.");
        var containerEndpoint = new UriBuilder(Uri.UriSchemeHttp, $"{localStack.Resource.Name}.dev.internal", targetPort).Uri
            .GetLeftPart(UriPartial.Authority);
        return builder.AddContainer("container-queue-probe", ConsumerImage, ConsumerTag).WithImageSHA256(ConsumerDigest)
            .WithEntrypoint("/bin/sh").WithArgs("-c", QueueProbe, "--", containerEndpoint, marker)
            .WaitFor(seed).Resource;
    }

    private static async Task AssertQueueProbeAsync(DistributedApplication app, IResource probe, CancellationToken cancellationToken)
    {
        var result = await app.ResourceNotifications.WaitForResourceAsync(probe.Name,
            update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
            cancellationToken);
        var exitCode = result.Snapshot.ExitCode ?? -1;
        var phase = QueueProbePhases.GetValueOrDefault(exitCode, $"probe process (exit code {exitCode})");
        await Assert.That(phase).IsEqualTo(QueueProbePhases[0]);
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        await foreach (var batch in logs.GetAllAsync(probe).WithCancellation(cancellationToken))
        {
            if (batch.Any(line => line.Content.Contains(QueueRoundTrip, StringComparison.Ordinal)))
            {
                return;
            }
        }

        throw new InvalidOperationException("The queue probe did not report a round trip through the returned URL.");
    }

    private static async Task VerifyConsumersAsync(string directory, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(timeout.Token);
        await using var builder = await runtime.CreateTestAppHostAsync(timeout.Token);
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
            options => options.WithEnabled(true).WithRegion("eu-central-1").WithCredentials("test", "test", "test")));
        await Assert.That(localStack).IsNotNull();
        await runtime.WriteImageReceiptAsync(localStack.Resource, "endpoint-contract", runtime.OutputDirectory, timeout.Token);
        var template = Path.Combine(directory, "seed.json");
        await File.WriteAllTextAsync(template, """
            {"Resources":{"Marker":{"Type":"AWS::S3::Bucket"}},"Outputs":{"BucketName":{"Value":{"Ref":"Marker"}}}}
            """, timeout.Token);
        var seed = builder.AddAWSCloudFormationTemplate("seed-" + Guid.NewGuid().ToString("N"), template);
        var host = builder.AddExecutable("host-consumer", "dotnet", directory, "--info").WithReference(localStack)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        var container = AddContainerConsumer(builder, "container-consumer", localStack, seed);
        var wrongHost = AddContainerConsumer(builder, "wrong-host", localStack, seed);
        var wrongPort = AddContainerConsumer(builder, "wrong-port", localStack, seed);
        // Late ordinary Core bindings deliberately override only the controlled negative consumers. A BeforeStart
        // handler subscribed after AddLocalStack runs after the package writes the consumers' settings.
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            wrongHost.WithEnvironment("LocalStack__Config__LocalStackHost", "localhost");
            wrongPort.WithEnvironment("LocalStack__Config__EdgePort", "1");
            return Task.CompletedTask;
        });
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        Dictionary<string, Dictionary<string, string>> settingsByName = new(StringComparer.Ordinal)
        {
            [host.Resource.Name] = [with(StringComparer.Ordinal)],
            [container.Resource.Name] = [with(StringComparer.Ordinal)],
        };
        foreach (var (name, exitCode) in new[] { (host.Resource.Name, 0), ("container-consumer", 0), ("wrong-host", ConnectFailedExitCode), ("wrong-port", ConnectFailedExitCode) })
        {
            var result = await notifications.WaitForResourceAsync(name,
                update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal), timeout.Token);
            await Assert.That(result.Snapshot.ExitCode).IsEqualTo(exitCode);
            if (settingsByName.TryGetValue(name, out var settings))
            {
                // The orchestrator reports the environment it actually started the process with.
                foreach (var variable in result.Snapshot.EnvironmentVariables.Where(entry => entry.Name.StartsWith("LocalStack__", StringComparison.Ordinal)))
                {
                    settings[variable.Name] = variable.Value ?? string.Empty;
                }
            }
        }

        var hostSettings = settingsByName[host.Resource.Name];
        var containerSettings = settingsByName[container.Resource.Name];
        if (hostSettings.Count == 0 || containerSettings.Count == 0)
        {
            throw new InvalidOperationException("A consumer was started without LocalStack settings.");
        }

        await AssertAllocatedEdgePortsAsync(app, localStack.Resource, hostSettings, containerSettings);
        var bucket = seed.Resource.Outputs!.Single(output => output.OutputKey == "BucketName").OutputValue;
        await VerifyHostSessionAsync(app.GetEndpoint(localStack.Resource.Name, "http"), hostSettings, bucket, timeout.Token);

        await Assert.That(containerSettings["LocalStack__Config__LocalStackHost"])
            .IsNotEqualTo(hostSettings["LocalStack__Config__LocalStackHost"]);
        var containerEndpoint = app.GetEndpointForNetwork(localStack.Resource.Name, KnownNetworkIdentifiers.DefaultAspireContainerNetwork, "http");
        using (var client = LocalStackTestHelpers.CreateConsumerSession(containerSettings, containerEndpoint).CreateClientByImplementation<AmazonS3Client>())
        {
            await Assert.That(client.Config.ProxyHost).IsEqualTo(containerSettings["LocalStack__Config__LocalStackHost"]);
            await Assert.That(client.Config.ProxyPort.ToString(CultureInfo.InvariantCulture))
                .IsEqualTo(containerSettings["LocalStack__Config__EdgePort"]);
            await Assert.That(client.Config.UseHttp).IsTrue();
            await Assert.That(client.Config.ServiceURL).IsNull();
            await Assert.That(client.Config.RegionEndpoint?.SystemName).IsEqualTo(containerSettings["LocalStack__Session__RegionName"]);
        }
    }

    private static async Task VerifyHostSessionAsync(Uri endpoint, Dictionary<string, string> settings, string bucket, CancellationToken cancellationToken)
    {
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var client = LocalStackTestHelpers.CreateConsumerSession(settings, endpoint).CreateClientByImplementation<AmazonS3Client>();
        ((AmazonS3Config)client.Config).MaxErrorRetry = 0;
        var response = await client.ListBucketsAsync(cancellationToken);
        await Assert.That(response.HttpStatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Buckets.Select(entry => entry.BucketName)).Contains(bucket);
    }

    /// <summary>Each consumer gets the allocated edge port of its own network and LocalStack.Client's default port mode.</summary>
    private static async Task AssertAllocatedEdgePortsAsync(DistributedApplication app, LocalStackResource localStack,
        Dictionary<string, string> hostSettings, Dictionary<string, string> containerSettings)
    {
        var targetPort = localStack.Annotations.OfType<EndpointAnnotation>().Single().TargetPort;
        await Assert.That(hostSettings["LocalStack__Config__EdgePort"])
            .IsEqualTo(app.GetEndpoint(localStack.Name, "http").Port.ToString(CultureInfo.InvariantCulture));
        await Assert.That(containerSettings["LocalStack__Config__EdgePort"]).IsEqualTo(targetPort?.ToString(CultureInfo.InvariantCulture));
        await Assert.That(hostSettings).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
        await Assert.That(containerSettings).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
    }

    private static IResourceBuilder<ContainerResource> AddContainerConsumer(
        IDistributedApplicationBuilder builder, string name,
        IResourceBuilder<LocalStackResource> localStack, IResourceBuilder<ICloudFormationTemplateResource> seed)
        => builder.AddContainer(name, ConsumerImage, ConsumerTag).WithImageSHA256(ConsumerDigest)
            .WithEntrypoint("/bin/sh").WithArgs("-c", ConsumerScript).WithReference(localStack).WaitFor(seed)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient)
            .WithEnvironment("EXPECTED_BUCKET", seed.GetOutput("BucketName"));

}
