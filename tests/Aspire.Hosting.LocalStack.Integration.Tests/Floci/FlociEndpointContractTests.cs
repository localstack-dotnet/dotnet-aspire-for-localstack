using System.Net.Sockets;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.S3.Model;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Floci;

[NotInParallel("IntegrationTests")]
public class FlociEndpointContractTests
{
    private const string ConsumerImage = "curlimages/curl";
    private const string ConsumerTag = "8.23.0";
    private const string ConsumerDigest = "3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93";
    private const string RoundTripOk = "floci-queue-roundtrip-ok";
    private const string ContainerLimitOk = "floci-container-limit-ok";

    /// <summary>
    /// Host caller: verifies AWS_ENDPOINT_URL and /_floci/info agree with the allocated host endpoint, then sends
    /// and receives a unique message directly against the returned QueueUrl.
    /// </summary>
    private const string HostProbe = """
        set -u
        [ "$AWS_ENDPOINT_URL" = "$1" ] || exit 120
        info=$(curl --disable --silent --fail --noproxy '*' --max-time 30 "$AWS_ENDPOINT_URL/_floci/info") || exit 121
        case "$info" in
          *"\"endpoint\":\"$1\""*) ;;
          *) exit 122 ;;
        esac
        sqs() {
          curl --disable --silent --fail --noproxy '*' --max-time 30 \
            --aws-sigv4 'aws:amz:us-east-1:sqs' --user 'test:test' \
            --data 'Version=2012-11-05' "$@"
        }
        queue_name="floci-host-$2"
        created=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=CreateQueue' --data-urlencode "QueueName=$queue_name") || exit 123
        queue_url=$(printf '%s' "$created" | sed -n 's|.*<QueueUrl>\([^<]*\)</QueueUrl>.*|\1|p')
        case "$queue_url" in
          "$1"/*) ;;
          *) exit 124 ;;
        esac
        sqs "$queue_url" --data 'Action=SendMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data-urlencode "MessageBody=host-msg-$2" >/dev/null || exit 125
        received=$(sqs "$queue_url" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=5') || exit 126
        case "$received" in
          *"<Body>host-msg-$2</Body>"*) printf '%s\n' 'floci-queue-roundtrip-ok' ;;
          *) exit 127 ;;
        esac
        """;

    /// <summary>
    /// Container caller: pins Floci's single-base-URL limit. The container receives the container-network endpoint
    /// in AWS_ENDPOINT_URL, observes the host view in the returned QueueUrl (unreachable from inside the container),
    /// and completes a unique SQS round trip through its configured AWS_ENDPOINT_URL.
    /// </summary>
    private const string ContainerProbe = """
        set -u
        [ "$AWS_ENDPOINT_URL" = "$1" ] || exit 130
        sqs() {
          curl --disable --silent --fail --noproxy '*' --max-time 30 \
            --aws-sigv4 'aws:amz:us-east-1:sqs' --user 'test:test' \
            --data 'Version=2012-11-05' "$@"
        }
        queue_name="floci-container-$3"
        created=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=CreateQueue' --data-urlencode "QueueName=$queue_name") || exit 131
        queue_url=$(printf '%s' "$created" | sed -n 's|.*<QueueUrl>\([^<]*\)</QueueUrl>.*|\1|p')
        case "$queue_url" in
          "$2"/*) ;;
          *) exit 132 ;;
        esac
        # Following the host-view QueueUrl directly from inside the container must fail to reach Floci.
        if curl --disable --silent --fail --noproxy '*' --max-time 5 "$queue_url" >/dev/null 2>&1; then
          exit 133
        fi
        sqs "$AWS_ENDPOINT_URL" --data 'Action=SendMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data-urlencode "MessageBody=container-msg-$3" >/dev/null || exit 134
        received=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=5') || exit 135
        case "$received" in
          *"<Body>container-msg-$3</Body>"*) printf '%s\n' 'floci-container-limit-ok' ;;
          *) exit 136 ;;
        esac
        """;

    [Test]
    [Timeout(240_000)]
    public async Task Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("floci-endpoint-");
        try
        {
            await using var builder = await CreateFlociAppHostAsync(cancellationToken);
            var floci = builder.AddFlociForAws("floci", options => options.WithRegion("us-east-1").WithCredentials("test", "test"));
            var template = Path.Combine(directory.FullName, "ready.json");
            await File.WriteAllTextAsync(template, """
                {"Resources":{"Ready":{"Type":"AWS::SQS::Queue"}},"Outputs":{"Signal":{"Value":"ready"}}}
                """, cancellationToken);
            var seed = builder.AddAWSCloudFormationTemplate("floci-seed", template);

            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
                : "/bin/sh";
            var hostMarker = Guid.NewGuid().ToString("N");
            var containerMarker = Guid.NewGuid().ToString("N");
            var hostEndpointExpr = floci.GetEndpoint("http");
            var hostNetworkEndpointExpr = new EndpointReference(floci.Resource, "http", KnownNetworkIdentifiers.LocalhostNetwork);
            var hostProbe = builder.AddExecutable("floci-host-probe", shell, directory.FullName, "-c", HostProbe, "--", hostEndpointExpr, hostMarker)
                .WaitFor(seed);

            var targetPort = floci.Resource.Annotations.OfType<EndpointAnnotation>().Single().TargetPort
                ?? throw new InvalidOperationException("The Floci endpoint has no container port.");
            var containerEndpoint = $"http://{floci.Resource.Name}.dev.internal:{targetPort}";
            var containerProbe = builder.AddContainer("floci-container-probe", ConsumerImage, ConsumerTag)
                .WithImageSHA256(ConsumerDigest)
                .WithEntrypoint("/bin/sh")
                .WithArgs("-c", ContainerProbe, "--", containerEndpoint, hostNetworkEndpointExpr, containerMarker)
                .WithReference(floci)
                .WaitFor(seed);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

            var hostEndpoint = app.GetEndpoint(floci.Resource.Name, "http");
            await Assert.That(hostEndpoint.Port).IsNotEqualTo(4566);
            await AssertProbeSucceededAsync(app, hostProbe.Resource, RoundTripOk, cancellationToken);
            await AssertProbeSucceededAsync(app, containerProbe.Resource, ContainerLimitOk, cancellationToken);

            using var egress = EmulatorEgressGuard.Allow(hostEndpoint);
            using var sqs = CreateSqsClient(hostEndpoint);
            var hostQueueName = $"floci-host-{hostMarker}";
            var hostQueue = await sqs.GetQueueUrlAsync(hostQueueName, cancellationToken);
            await Assert.That(hostQueue.QueueUrl).StartsWith(hostEndpoint.GetLeftPart(UriPartial.Authority) + "/");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Timeout(240_000)]
    public async Task Restart_With_A_Different_Allocated_Port_Updates_Floci_Base_Url_And_Queue_Url(CancellationToken cancellationToken)
    {
        var first = await RunSingleQueueCheckAsync(reservedPort: null, cancellationToken);
        await Assert.That(first.Endpoint.Port).IsNotEqualTo(4566);

        // Hold the first port open briefly so the second dynamic allocation is guaranteed to pick a different port.
        using var portBlocker = new TcpListener(IPAddress.Loopback, first.Endpoint.Port);
        portBlocker.Start();
        var second = await RunSingleQueueCheckAsync(first.Endpoint.Port, cancellationToken);

        await Assert.That(second.Endpoint.Port).IsNotEqualTo(4566);
        await Assert.That(second.Endpoint.Port).IsNotEqualTo(first.Endpoint.Port);
        await Assert.That(first.InfoEndpoint).IsEqualTo(first.Endpoint.GetLeftPart(UriPartial.Authority));
        await Assert.That(second.InfoEndpoint).IsEqualTo(second.Endpoint.GetLeftPart(UriPartial.Authority));
        await Assert.That(first.QueueUrl).StartsWith(first.Endpoint.GetLeftPart(UriPartial.Authority) + "/");
        await Assert.That(second.QueueUrl).StartsWith(second.Endpoint.GetLeftPart(UriPartial.Authority) + "/");
    }

    [Test]
    [Timeout(300_000)]
    public async Task Data_Volume_Survives_Container_Replacement(CancellationToken cancellationToken)
    {
        var volume = "floci-data-" + Guid.NewGuid().ToString("N");
        var emptyVolume = "floci-empty-" + Guid.NewGuid().ToString("N");
        var marker = new PersistenceMarker(
            "persist-" + Guid.NewGuid().ToString("N")[..12],
            "marker.txt",
            "floci-persistent-marker-bytes",
            "persist-q-" + Guid.NewGuid().ToString("N")[..12],
            "persist-t-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var firstContainerId = await SeedPersistenceStateAsync("floci-persist-1", volume, marker, cancellationToken);
            var secondContainerId = await VerifyPersistenceStateAsync("floci-persist-2", volume, marker, cancellationToken);
            await Assert.That(secondContainerId).IsNotEqualTo(firstContainerId);
            await VerifyEmptyPersistenceControlAsync("floci-persist-empty", emptyVolume, marker, cancellationToken);
        }
        finally
        {
            await RemoveVolumeAsync(volume);
            await RemoveVolumeAsync(emptyVolume);
        }
    }

    private sealed record PersistenceMarker(string Bucket, string Key, string Body, string QueueName, string TableName);

    private static async Task<string> SeedPersistenceStateAsync(
        string resourceName, string volume, PersistenceMarker marker, CancellationToken cancellationToken)
    {
        await using var builder = await CreateFlociAppHostAsync(cancellationToken);
        var floci = builder.AddFlociForAws(resourceName, options => options.WithRegion("us-east-1").WithCredentials("test", "test"))
            .WithDataVolume(volume);
        var mount = floci.Resource.Annotations.OfType<ContainerMountAnnotation>().Single();
        await Assert.That(mount.Source).IsEqualTo(volume);
        await Assert.That(mount.Target).IsEqualTo("/app/data");

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);
        var containerId = healthy.Snapshot.Properties.Single(p => p.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException("First Floci container did not report a container ID.");
        await Assert.That(healthy.Snapshot.EnvironmentVariables.Single(e => e.Name == "FLOCI_STORAGE_MODE").Value)
            .IsEqualTo("persistent");

        var endpoint = app.GetEndpoint(floci.Resource.Name, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var s3 = CreateS3Client(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        using var ddb = CreateDynamoDbClient(endpoint);

        await s3.PutBucketAsync(new PutBucketRequest { BucketName = marker.Bucket }, cancellationToken);
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = marker.Bucket,
            Key = marker.Key,
            ContentBody = marker.Body,
        }, cancellationToken);
        await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = marker.QueueName }, cancellationToken);
        await ddb.CreateTableAsync(new CreateTableRequest
        {
            TableName = marker.TableName,
            KeySchema = [new KeySchemaElement("id", KeyType.HASH)],
            AttributeDefinitions = [new AttributeDefinition("id", ScalarAttributeType.S)],
            BillingMode = BillingMode.PAY_PER_REQUEST,
        }, cancellationToken);
        return containerId;
    }

    private static async Task<string> VerifyPersistenceStateAsync(
        string resourceName, string volume, PersistenceMarker marker, CancellationToken cancellationToken)
    {
        await using var builder = await CreateFlociAppHostAsync(cancellationToken);
        var floci = builder.AddFlociForAws(resourceName, options => options.WithRegion("us-east-1").WithCredentials("test", "test"))
            .WithDataVolume(volume);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);
        var containerId = healthy.Snapshot.Properties.Single(p => p.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException("Replacement Floci container did not report a container ID.");

        var endpoint = app.GetEndpoint(floci.Resource.Name, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var s3 = CreateS3Client(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        using var ddb = CreateDynamoDbClient(endpoint);

        using var obj = await s3.GetObjectAsync(marker.Bucket, marker.Key, cancellationToken);
        using var reader = new StreamReader(obj.ResponseStream);
        await Assert.That(await reader.ReadToEndAsync(cancellationToken)).IsEqualTo(marker.Body);
        var queues = await sqs.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = marker.QueueName }, cancellationToken);
        await Assert.That(queues.QueueUrls.Any(url => url.EndsWith("/" + marker.QueueName, StringComparison.Ordinal))).IsTrue();
        var tables = await ddb.ListTablesAsync(cancellationToken);
        await Assert.That(tables.TableNames).Contains(marker.TableName);
        return containerId;
    }

    private static async Task VerifyEmptyPersistenceControlAsync(
        string resourceName, string emptyVolume, PersistenceMarker marker, CancellationToken cancellationToken)
    {
        await using var builder = await CreateFlociAppHostAsync(cancellationToken);
        var floci = builder.AddFlociForAws(resourceName, options => options.WithRegion("us-east-1").WithCredentials("test", "test"))
            .WithDataVolume(emptyVolume);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

        var endpoint = app.GetEndpoint(floci.Resource.Name, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var s3 = CreateS3Client(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        using var ddb = CreateDynamoDbClient(endpoint);

        var s3Error = await Assert.That(() => s3.GetObjectAsync(marker.Bucket, marker.Key, cancellationToken)).ThrowsExactly<AmazonS3Exception>();
        await Assert.That(s3Error!.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var queues = await sqs.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = marker.QueueName }, cancellationToken);
        await Assert.That(queues.QueueUrls).IsEmpty();
        var tables = await ddb.ListTablesAsync(cancellationToken);
        await Assert.That(tables.TableNames).DoesNotContain(marker.TableName);
    }

    private static async Task<(Uri Endpoint, string InfoEndpoint, string QueueUrl)> RunSingleQueueCheckAsync(
        int? reservedPort, CancellationToken cancellationToken)
    {
        await using var builder = await CreateFlociAppHostAsync(cancellationToken);
        var floci = builder.AddFlociForAws("floci-restart", options => options.WithRegion("us-east-1").WithCredentials("test", "test"));
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

        var endpoint = app.GetEndpoint(floci.Resource.Name, "http");
        if (reservedPort is int blocked)
        {
            await Assert.That(endpoint.Port).IsNotEqualTo(blocked);
        }

        using var http = new HttpClient();
        var info = await http.GetFromJsonAsync<JsonNode>(new Uri(endpoint, "/_floci/info"), cancellationToken);
        var infoEndpoint = info?["endpoint"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Floci /_floci/info did not report an endpoint.");

        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        var created = await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = "restart-q-" + Guid.NewGuid().ToString("N")[..12] }, cancellationToken);
        return (endpoint, infoEndpoint, created.QueueUrl);
    }

    private static async Task<IDistributedApplicationTestingBuilder> CreateFlociAppHostAsync(CancellationToken cancellationToken)
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["Aspire:Hosting:LocalStack:Enabled=false", "Aspire:Hosting:Floci:Aws:Enabled=true"],
            cancellationToken);
        builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
        return builder;
    }

    private static async Task AssertProbeSucceededAsync(
        DistributedApplication app, IResource probe, string sentinel, CancellationToken cancellationToken)
    {
        var result = await app.ResourceNotifications.WaitForResourceAsync(
            probe.Name,
            update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
            cancellationToken);
        var exitCode = result.Snapshot.ExitCode ?? -1;
        await Assert.That(exitCode).IsEqualTo(0);

        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        await foreach (var batch in logs.GetAllAsync(probe).WithCancellation(cancellationToken))
        {
            if (batch.Any(line => line.Content.Contains(sentinel, StringComparison.Ordinal)))
            {
                return;
            }
        }

        throw new InvalidOperationException($"Probe '{probe.Name}' exited 0 without reporting '{sentinel}'.");
    }

    private static AmazonS3Client CreateS3Client(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonS3Config
        {
            ServiceURL = endpoint.AbsoluteUri,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });

    private static AmazonSQSClient CreateSqsClient(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonSQSConfig
        {
            ServiceURL = endpoint.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });

    private static AmazonDynamoDBClient CreateDynamoDbClient(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonDynamoDBConfig
        {
            ServiceURL = endpoint.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });

    private static async Task RemoveVolumeAsync(string volumeName)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker", ["volume", "rm", "-f", volumeName])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        if (process is not null)
        {
            await process.WaitForExitAsync();
        }
    }
}
