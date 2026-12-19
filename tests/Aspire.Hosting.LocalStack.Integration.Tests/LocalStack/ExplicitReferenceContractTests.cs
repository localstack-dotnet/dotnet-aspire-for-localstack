using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class ExplicitReferenceContractTests
{
    [Test]
    public async Task Imported_Stack_Is_Read_Only_And_Auto_Wired_By_Presence(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("explicit-reference-");
        try
        {
            await VerifyExplicitContractsAsync(directory.FullName, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task VerifyExplicitContractsAsync(string directory, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(timeout.Token);
        await using var builder = await runtime.CreateTestAppHostAsync(timeout.Token);
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
            options => options.WithEnabled(true).WithRegion("eu-central-1").WithCredentials("test", "test", "test")));
        await Assert.That(localStack).IsNotNull();
        await runtime.WriteImageReceiptAsync(localStack.Resource, "explicit-reference", runtime.OutputDirectory, timeout.Token);
        var template = Path.Combine(directory, "seed.json");
        await File.WriteAllTextAsync(template, """
            {"Resources":{"Marker":{"Type":"AWS::S3::Bucket"}},"Outputs":{"Witness":{"Value":"local-import-witness"}}}
            """, timeout.Token);
        // Neither stack references the emulator: declaring it auto-wires both.
        var seed = builder.AddAWSCloudFormationTemplate("seed-" + Guid.NewGuid().ToString("N"), template);
        var imported = builder.AddAWSCloudFormationStack("imported", seed.Resource.StackName).WaitFor(seed);
        var worker = builder.AddExecutable("bare-worker", "dotnet", directory, "--info").WithReference(localStack);
        ReadOnlyCloudFormationRecorder? recorder = null;
        // The package selects the client when the emulator's endpoints are allocated, before the emulator starts.
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(localStack.Resource, (_, _) =>
        {
            var client = imported.Resource.CloudFormationClient
                ?? throw new InvalidOperationException("The imported stack has no auto-wired emulator client.");
            var wrapped = ReadOnlyCloudFormationRecorder.Wrap(client);
            recorder = wrapped.Recorder;
            recorder.Operations.Clear();
            imported.Resource.CloudFormationClient = wrapped.Client;
            return Task.CompletedTask;
        });
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        await notifications.WaitForResourceAsync("imported", KnownResourceStates.Running, timeout.Token);

        await Assert.That(imported.Resource.Outputs!.Single(output => output.OutputKey == "Witness").OutputValue)
            .IsEqualTo("local-import-witness");
        await Assert.That(recorder).IsNotNull();
        await Assert.That(recorder!.Operations.ToArray()).IsEquivalentTo(["DescribeStacksAsync"]);
        var connection = app.GetEndpoint("localstack", "http").ToString();
        await VerifyWorkerAsync(builder, worker.Resource, connection, timeout.Token);
        await VerifyImportFailureControlsAsync(connection, timeout.Token);
    }

    private static async Task VerifyImportFailureControlsAsync(string connection, CancellationToken cancellationToken)
    {
        var session = LocalStackTestHelpers.CreateLocalStackSession(connection, "eu-central-1");
        using var inner = session.CreateClientByImplementation<AmazonCloudFormationClient>();
        var wrapped = ReadOnlyCloudFormationRecorder.Wrap(inner);
        var request = new DescribeStacksRequest { StackName = "missing-" + Guid.NewGuid().ToString("N") };

        await Assert.That(async () => await wrapped.Client.DescribeStacksAsync(request, cancellationToken))
            .Throws<AmazonCloudFormationException>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.That(async () => await wrapped.Client.DescribeStacksAsync(request, cancelled.Token))
            .Throws<OperationCanceledException>();
        await Assert.That(async () => await wrapped.Client.CreateStackAsync(new CreateStackRequest(), cancellationToken))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(wrapped.Recorder.Operations.ToArray())
            .IsEquivalentTo(["DescribeStacksAsync", "DescribeStacksAsync", "CreateStackAsync"]);
    }

    private static async Task VerifyWorkerAsync(
        IDistributedApplicationBuilder builder, ExecutableResource worker, string connection, CancellationToken cancellationToken)
    {
        var values = await LocalStackTestHelpers.GetLocalStackEnvironmentAsync(builder.ExecutionContext, worker, cancellationToken);
        var endpoint = new Uri(connection);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LocalStack__UseLocalStack"] = "True",
            ["LocalStack__Session__AwsAccessKeyId"] = "test",
            ["LocalStack__Session__AwsAccessKey"] = "test",
            ["LocalStack__Session__AwsSessionToken"] = "test",
            ["LocalStack__Session__RegionName"] = "eu-central-1",
            ["LocalStack__Config__LocalStackHost"] = endpoint.Host,
            ["LocalStack__Config__UseSsl"] = "False",
            ["LocalStack__Config__UseLegacyPorts"] = "False",
            ["LocalStack__Config__EdgePort"] = endpoint.Port.ToString(CultureInfo.InvariantCulture),
        };
        await Assert.That(values).IsEquivalentTo(expected);
        var config = new ConfigOptions(values["LocalStack__Config__LocalStackHost"],
            edgePort: int.Parse(values["LocalStack__Config__EdgePort"], CultureInfo.InvariantCulture));
        var session = SessionStandalone.Init().WithConfigurationOptions(config)
            .WithSessionOptions(new SessionOptions("test", "test", "test", "eu-central-1")).Create();
        using var client = session.CreateClientByImplementation<AmazonS3Client>();
        var response = await client.ListBucketsAsync(cancellationToken);
        await Assert.That(response.HttpStatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Buckets).IsNotEmpty();
    }
}
