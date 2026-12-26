using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.S3.Model;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal sealed record DataVolumeMarker(string Bucket, string Key, string Body, string QueueName, string TableName)
{
    internal static DataVolumeMarker CreateUnique(string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        return new DataVolumeMarker(
            $"{prefix}-{suffix}",
            "marker.txt",
            $"{prefix}-persistent-marker-bytes",
            $"{prefix}-q-{suffix}",
            $"{prefix}-t-{suffix}");
    }
}

internal sealed record DataVolumeExpectation(string MountTarget, string EnvironmentKey, string EnvironmentValue);

internal static class DataVolumePersistenceCheck
{
    internal static async Task RunAsync(
        Func<CancellationToken, Task<IDistributedApplicationTestingBuilder>> createBuilder,
        Action<IDistributedApplicationBuilder, string, string> addEmulator,
        string prefix,
        DataVolumeExpectation expectation,
        CancellationToken cancellationToken)
    {
        var volume = $"{prefix}-data-{Guid.NewGuid():N}";
        var emptyVolume = $"{prefix}-empty-{Guid.NewGuid():N}";
        var marker = DataVolumeMarker.CreateUnique(prefix);
        try
        {
            var firstContainerId = await SeedAsync(createBuilder, addEmulator, $"{prefix}-persist-1", volume, marker, expectation, cancellationToken);
            var secondContainerId = await VerifyAsync(createBuilder, addEmulator, $"{prefix}-persist-2", volume, marker, cancellationToken);
            await Assert.That(secondContainerId).IsNotEqualTo(firstContainerId);
            await VerifyEmptyControlAsync(createBuilder, addEmulator, $"{prefix}-persist-empty", emptyVolume, marker, cancellationToken);
        }
        finally
        {
            await RemoveVolumeAsync(volume);
            await RemoveVolumeAsync(emptyVolume);
        }
    }

    internal static async Task RemoveVolumeAsync(string volumeName)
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

    private static async Task<string> SeedAsync(
        Func<CancellationToken, Task<IDistributedApplicationTestingBuilder>> createBuilder,
        Action<IDistributedApplicationBuilder, string, string> addEmulator,
        string resourceName,
        string volume,
        DataVolumeMarker marker,
        DataVolumeExpectation expectation,
        CancellationToken cancellationToken)
    {
        await using var builder = await createBuilder(cancellationToken);
        addEmulator(builder, resourceName, volume);
        var resource = builder.Resources.Single(r => r.Name == resourceName);
        var mount = resource.Annotations.OfType<ContainerMountAnnotation>().Single();
        await Assert.That(mount.Source).IsEqualTo(volume);
        await Assert.That(mount.Target).IsEqualTo(expectation.MountTarget);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(resourceName, cancellationToken);
        var containerId = healthy.Snapshot.Properties.Single(p => p.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException($"First container '{resourceName}' did not report a container ID.");
        await Assert.That(healthy.Snapshot.EnvironmentVariables.Single(e => e.Name == expectation.EnvironmentKey).Value)
            .IsEqualTo(expectation.EnvironmentValue);

        var endpoint = app.GetEndpoint(resourceName, "http");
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

    private static async Task<string> VerifyAsync(
        Func<CancellationToken, Task<IDistributedApplicationTestingBuilder>> createBuilder,
        Action<IDistributedApplicationBuilder, string, string> addEmulator,
        string resourceName,
        string volume,
        DataVolumeMarker marker,
        CancellationToken cancellationToken)
    {
        await using var builder = await createBuilder(cancellationToken);
        addEmulator(builder, resourceName, volume);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(resourceName, cancellationToken);
        var containerId = healthy.Snapshot.Properties.Single(p => p.Name == DcpContainerSnapshotProperties.Id).Value as string
            ?? throw new InvalidOperationException($"Replacement container '{resourceName}' did not report a container ID.");

        var endpoint = app.GetEndpoint(resourceName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var s3 = CreateS3Client(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        using var ddb = CreateDynamoDbClient(endpoint);

        using var obj = await s3.GetObjectAsync(marker.Bucket, marker.Key, cancellationToken);
        using var reader = new StreamReader(obj.ResponseStream);
        var content = await reader.ReadToEndAsync(cancellationToken);
        await Assert.That(content).IsEqualTo(marker.Body);
        var queues = await sqs.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = marker.QueueName }, cancellationToken);
        var queueNames = queues.QueueUrls.Select(url => new Uri(url).Segments[^1]);
        await Assert.That(queueNames).Contains(marker.QueueName);
        var tables = await ddb.ListTablesAsync(cancellationToken);
        await Assert.That(tables.TableNames).Contains(marker.TableName);
        return containerId;
    }

    private static async Task VerifyEmptyControlAsync(
        Func<CancellationToken, Task<IDistributedApplicationTestingBuilder>> createBuilder,
        Action<IDistributedApplicationBuilder, string, string> addEmulator,
        string resourceName,
        string emptyVolume,
        DataVolumeMarker marker,
        CancellationToken cancellationToken)
    {
        await using var builder = await createBuilder(cancellationToken);
        addEmulator(builder, resourceName, emptyVolume);
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync(resourceName, cancellationToken);

        var endpoint = app.GetEndpoint(resourceName, "http");
        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var s3 = CreateS3Client(endpoint);
        using var sqs = CreateSqsClient(endpoint);
        using var ddb = CreateDynamoDbClient(endpoint);

        var s3Error = await Assert.That(() => s3.GetObjectAsync(marker.Bucket, marker.Key, cancellationToken)).ThrowsExactly<AmazonS3Exception>();
        await Assert.That(s3Error!.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var queues = await sqs.ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = marker.QueueName }, cancellationToken);
        await Assert.That(queues.QueueUrls).IsEmpty();
        var tables = await ddb.ListTablesAsync(cancellationToken);
        await Assert.That(tables.TableNames).IsEmpty();
    }

    internal static AmazonS3Client CreateS3Client(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonS3Config
        {
            ServiceURL = endpoint.AbsoluteUri,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });

    internal static AmazonSQSClient CreateSqsClient(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonSQSConfig
        {
            ServiceURL = endpoint.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });

    internal static AmazonDynamoDBClient CreateDynamoDbClient(Uri endpoint) => new(
        new BasicAWSCredentials("test", "test"),
        new AmazonDynamoDBConfig
        {
            ServiceURL = endpoint.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
}
