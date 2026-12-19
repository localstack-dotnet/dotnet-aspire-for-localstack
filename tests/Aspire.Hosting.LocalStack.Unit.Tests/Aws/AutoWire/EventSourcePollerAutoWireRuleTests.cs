using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.AutoWire;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

public class EventSourcePollerAutoWireRuleTests
{
    private static readonly string HostUrl = $"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}";

    [Test]
    [Arguments(null, "")]
    [Arguments("synthetic-session", "synthetic-session")]
    public async Task Sqs_Poller_Gets_The_Emulator_Endpoint_And_Credentials(string? sessionToken, string expectedToken)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", sessionToken)).WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, poller, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AWS_ENDPOINT_URL"] = HostUrl,
            ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
            ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
            ["AWS_SESSION_TOKEN"] = expectedToken,
            ["AWS_DEFAULT_REGION"] = "eu-central-1",
        });
        await Assert.That(poller.Annotations.OfType<AwsAutoWiredAnnotation>()).HasSingleItem();
        await poller.ShouldWaitFor(localStack.Resource);
    }

    [Test]
    public async Task DynamoDb_Streams_Poller_Gets_Global_And_Service_Endpoints()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-central-1")).WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "ddb-poller");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, poller, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB_STREAMS"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_DEFAULT_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(variables.Keys.Any(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Poller_Without_A_Session_Token_Overrides_An_Inherited_Token()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithCredentials("synthetic-id", "synthetic-key")).WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");
        builder.CreateResourceBuilder(poller).WithEnvironment("AWS_SESSION_TOKEN", "inherited-token");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, poller, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEmpty();
    }

    [Test]
    public async Task An_Ordinary_Executable_Is_Not_A_Poller()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        // The executable is auto-wired as a host process, never with the poller's settings.
        await Assert.That(new EventSourcePollerAutoWireRule().Applies(worker.Resource)).IsFalse();
        await Assert.That(variables).DoesNotContainKey("AWS_DEFAULT_REGION");
        await Assert.That(variables).DoesNotContainKey("AWS_ENDPOINT_URL_DYNAMODB");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    private static ExecutableResource AddPoller(IDistributedApplicationBuilder builder, string typeName, string name)
        => builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(typeName, name)).Resource;
}
