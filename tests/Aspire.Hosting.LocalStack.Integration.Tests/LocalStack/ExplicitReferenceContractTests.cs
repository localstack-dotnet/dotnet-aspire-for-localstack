using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using TUnit.Assertions.Enums;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public sealed class ExplicitReferenceContractTests
{
    [Test]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task Imported_Stack_Is_Read_Only_And_Auto_Wired_By_Presence(string emulatorName, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("explicit-reference-");
        try
        {
            await VerifyExplicitContractsAsync(emulatorName, directory.FullName, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task VerifyExplicitContractsAsync(string emulatorName, string directory, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(timeout.Token);
        await using var builder = await runtime.CreateTestAppHostAsync(timeout.Token);
        var localStack = runtime.AddEmulator(builder, emulatorName, emulatorName, "eu-central-1", "test");
        await Assert.That(localStack).IsNotNull();
        var template = Path.Combine(directory, "seed.json");
        await File.WriteAllTextAsync(template, """
            {"Resources":{"Marker":{"Type":"AWS::S3::Bucket"}},"Outputs":{"Witness":{"Value":"local-import-witness"}}}
            """, timeout.Token);
        // Neither stack references the emulator: declaring it auto-wires both.
        var seed = builder.AddAWSCloudFormationTemplate("seed-" + Guid.NewGuid().ToString("N"), template);
        var imported = builder.AddAWSCloudFormationStack("imported", seed.Resource.StackName).WaitFor(seed);
        var worker = builder.AddExecutable("bare-worker", "dotnet", directory, "--info")
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        worker = localStack is IResourceBuilder<FlociAwsResource> floci
            ? worker.WithReference(floci)
            : worker.WithReference((IResourceBuilder<LocalStackResource>)localStack);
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
        await ProbeScenario.StartAndRecordImageAsync(app, "explicit-reference", timeout.Token);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        await notifications.WaitForResourceAsync("imported", KnownResourceStates.Running, timeout.Token);

        await Assert.That(imported.Resource.Outputs!.Single(output => output.OutputKey == "Witness").OutputValue)
            .IsEqualTo("local-import-witness");
        await Assert.That(recorder).IsNotNull();
        await Assert.That(recorder!.Operations.ToArray()).IsEquivalentTo(["DescribeStacksAsync"]);
        var connection = app.GetEndpoint(emulatorName, "http").ToString();
        await VerifyWorkerAsync(builder, worker.Resource, connection, timeout.Token);
        await VerifyImportFailureControlsAsync(connection, timeout.Token);
    }

    private static async Task VerifyImportFailureControlsAsync(string connection, CancellationToken cancellationToken)
    {
        using var registration = EmulatorEgressGuard.Allow(new Uri(connection));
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
            .IsEquivalentTo(["DescribeStacksAsync", "DescribeStacksAsync", "CreateStackAsync"], CollectionOrdering.Matching);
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
            ["LocalStack__Config__EdgePort"] = endpoint.Port.ToString(CultureInfo.InvariantCulture),
        };
        await Assert.That(values).IsEquivalentTo(expected);
        await Assert.That(values).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        var session = LocalStackTestHelpers.CreateConsumerSession(values, endpoint);
        using var client = session.CreateClientByImplementation<AmazonS3Client>();
        var response = await client.ListBucketsAsync(cancellationToken);
        await Assert.That(response.HttpStatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Buckets).IsNotEmpty();
    }
}
