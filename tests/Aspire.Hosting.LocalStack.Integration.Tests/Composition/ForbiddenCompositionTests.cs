using System.Collections.Concurrent;
using Amazon.CloudFormation;
using Amazon.Runtime;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Composition;

public sealed class ForbiddenCompositionTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Two_Emulators_Fail_Before_Any_Container_Starts(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        IsolateConfiguration(builder);
        builder.AddLocalStack("first-emulator", ConfigureEmulator);
        builder.AddLocalStack("second-emulator", ConfigureEmulator);

        var message = await AssertRejectedBeforeStartupAsync(builder, cancellationToken);

        await Assert.That(message).Contains("'first-emulator'").And.Contains("'second-emulator'");
    }

    [Test]
    [Timeout(120_000)]
    public async Task DynamoDb_Local_Fails_Before_Any_Container_Starts(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        IsolateConfiguration(builder);
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack", ConfigureEmulator));
        builder.AddAWSDynamoDBLocal("ddb-local");
        await runtime.WriteModelImageReceiptAsync(localStack.Resource, "fail-fast", runtime.OutputDirectory, cancellationToken);

        var message = await AssertRejectedBeforeStartupAsync(builder, cancellationToken);

        await Assert.That(message).Contains("'localstack'").And.Contains("'ddb-local'")
            .And.Contains("LocalStack.Client connection style cannot send one service to a different endpoint")
            .And.Contains("Tables declared in CloudFormation or CDK exist only in the cloud emulator");
    }

    private static void IsolateConfiguration(IDistributedApplicationBuilder builder)
    {
        var sources = builder.Configuration.Sources;
        for (var index = sources.Count - 1; index >= 0; index--)
        {
            if (sources[index] is EnvironmentVariablesConfigurationSource)
            {
                sources.RemoveAt(index);
            }
        }

        builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "";
    }

    private static void ConfigureEmulator(LocalStackHostingOptions options) =>
        options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test");

    private static async Task<string> AssertRejectedBeforeStartupAsync(
        IDistributedApplicationTestingBuilder builder, CancellationToken cancellationToken)
    {
        using var inner = new AmazonCloudFormationClient(new BasicAWSCredentials("test", "test"), new AmazonCloudFormationConfig
        {
            ServiceURL = "http://127.0.0.1:1",
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0
        });
        var (client, recorder) = ReadOnlyCloudFormationRecorder.Wrap(inner);
        builder.AddAWSCloudFormationStack("read-only-stack").Resource.CloudFormationClient = client;

        var starting = new ConcurrentQueue<string>();
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>((evt, _) =>
        {
            starting.Enqueue(evt.Resource.Name);
            return Task.CompletedTask;
        });
        // Fail closed if the subject misses the rejection: this builder-phase checkpoint runs before
        // the AWS subscriber and before Aspire starts the host, so even a broken guard cannot start anything.
        builder.Eventing.Subscribe<BeforeStartEvent>(static (_, _) =>
            throw new InvalidOperationException("The composition guard did not reject the AppHost."));

        await using var app = await builder.BuildAsync(cancellationToken);
        var error = await Assert.That(() => app.StartAsync(cancellationToken)).ThrowsExactly<DistributedApplicationException>();

        // The AppHost entry point has exited by the time StartAsync reports the rejection. The testing factory
        // owns the host, so the rejected application stays inspectable until this test disposes it.
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var notifications = app.ResourceNotifications;
        await Assert.That(recorder.Operations).IsEmpty();
        await Assert.That(starting).IsEmpty();
        var startingStates = model.Resources
            .Where(resource => notifications.TryGetCurrentState(resource.Name, out var evt)
                               && evt.Snapshot.State?.Text == KnownResourceStates.Starting)
            .Select(resource => resource.Name);
        await Assert.That(startingStates).IsEmpty();
        return error!.Message;
    }
}
