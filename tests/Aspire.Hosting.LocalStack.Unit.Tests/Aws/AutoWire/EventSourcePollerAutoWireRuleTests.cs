using Amazon;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

public class EventSourcePollerAutoWireRuleTests
{
    private static readonly string HostUrl = $"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}";

    [Test]
    public async Task Late_Sqs_Poller_Waits_For_The_Emulator()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "late-sqs-poller");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var poller = app.GetResource<ExecutableResource>("late-sqs-poller");

        await app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single().StartAsync(CancellationToken.None);

        await poller.ShouldWaitFor(localStack.Resource);
    }

    [Test]
    public async Task Late_Streams_Poller_Gets_Both_Service_Endpoints()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
        {
            AddPoller(builder, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "late-streams-poller");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var poller = app.GetResource<ExecutableResource>("late-streams-poller");

        await app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>().Single().StartAsync(CancellationToken.None);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, poller, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).ContainsKey("AWS_ENDPOINT_URL_DYNAMODB").And.ContainsKey("AWS_ENDPOINT_URL_DYNAMODB_STREAMS");
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB_STREAMS"]).IsEqualTo(HostUrl);
    }

    [Test]
    [Arguments(null, "")]
    [Arguments("synthetic-session", "synthetic-session")]
    public async Task Sqs_Poller_Gets_The_Emulator_Endpoint_And_Credentials(string? sessionToken, string expectedToken)
    {
        var builder = AwsBridgeTests.CreateRunBuilder("AWS_PROFILE");
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", sessionToken)).WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables).IsEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AWS_ENDPOINT_URL"] = HostUrl,
            ["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"] = "false",
            ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
            ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
            ["AWS_SESSION_TOKEN"] = expectedToken,
            ["AWS_REGION"] = "eu-central-1",
            ["AWS_DEFAULT_REGION"] = "eu-central-1",
            ["AWS_PROFILE"] = "default",
            ["AWS_DEFAULT_PROFILE"] = "default",
            ["AWS_CONFIG_FILE"] = "[default]\nregion = eu-central-1\n",
            ["AWS_SHARED_CREDENTIALS_FILE"] = AutoWireTestHost.HostIdentity(expectedToken)["AWS_SHARED_CREDENTIALS_FILE"],
            ["AWS__Profile"] = string.Empty,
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

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB_STREAMS"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_DEFAULT_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(variables.Keys.Any(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task CloudFormation_And_Sqs_Poller_Keep_Independent_Routing_In_One_Model()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options =>
            options.WithRegion("eu-central-1").WithCredentials("synthetic-sqs-id", "synthetic-sqs-key", "synthetic-sqs-session"))
            .WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, poller, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(template.Resource.CloudFormationClient).IsNotNull();
        await Assert.That(new Uri(template.Resource.CloudFormationClient!.Config.ServiceURL)).IsEqualTo(new Uri(HostUrl));
        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ACCESS_KEY_ID"]).IsEqualTo("synthetic-sqs-id");
        await Assert.That(variables["AWS_SECRET_ACCESS_KEY"]).IsEqualTo("synthetic-sqs-key");
        await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEqualTo("synthetic-sqs-session");
        await Assert.That(variables["AWS_DEFAULT_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(variables.Keys.Where(static key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task Streams_Poller_Receives_The_Exact_Emulator_Session_Identity()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options =>
            options.WithRegion("eu-central-1").WithCredentials("synthetic-streams-id", "synthetic-streams-key", "synthetic-streams-session"))
            .WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "streams-poller");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS_ENDPOINT_URL"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ENDPOINT_URL_DYNAMODB_STREAMS"]).IsEqualTo(HostUrl);
        await Assert.That(variables["AWS_ACCESS_KEY_ID"]).IsEqualTo("synthetic-streams-id");
        await Assert.That(variables["AWS_SECRET_ACCESS_KEY"]).IsEqualTo("synthetic-streams-key");
        await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEqualTo("synthetic-streams-session");
        await Assert.That(variables["AWS_DEFAULT_REGION"]).IsEqualTo("eu-central-1");
    }

    [Test]
    public async Task Streams_Poller_Has_One_Wait_And_Marker_For_The_Selected_Emulator()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "streams-poller");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var wait = await Assert.That(poller.Annotations.OfType<WaitAnnotation>()).HasSingleItem();
        var marker = await Assert.That(poller.Annotations.OfType<AwsAutoWiredAnnotation>()).HasSingleItem();
        await Assert.That(wait.Resource).IsSameReferenceAs(localStack.Resource);
        await Assert.That(marker.Emulator).IsSameReferenceAs(localStack.Resource);
    }

    [Test]
    public async Task Poller_Without_A_Session_Token_Overrides_An_Inherited_Token()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithCredentials("synthetic-id", "synthetic-key")).WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");
        builder.CreateResourceBuilder(poller).WithEnvironment("AWS_SESSION_TOKEN", "inherited-token");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEmpty();
    }

    [Test]
    public async Task Sqs_Poller_Replaces_An_Earlier_Token_And_Keeps_The_Emulator_Keys()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithCredentials("synthetic-sqs-id", "synthetic-sqs-key"))
            .WithLegacyRuntime();
        var poller = AddPoller(builder, AwsUpstreamTypes.SqsEventSourceResource, "sqs-poller");
        builder.CreateResourceBuilder(poller).WithEnvironment("AWS_SESSION_TOKEN", "synthetic-earlier-session");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS_SESSION_TOKEN"]).IsEmpty();
        await Assert.That(variables["AWS_ACCESS_KEY_ID"]).IsEqualTo("synthetic-sqs-id");
        await Assert.That(variables["AWS_SECRET_ACCESS_KEY"]).IsEqualTo("synthetic-sqs-key");
    }

    [Test]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource)]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource)]
    public async Task Poller_Overrides_Both_Profile_Selections(string pollerType)
    {
        var builder = AwsBridgeTests.CreateRunBuilder("AWS_PROFILE");
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var poller = AddPoller(builder, pollerType, "poller");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS_PROFILE"]).IsEqualTo("default");
        await Assert.That(variables["AWS__Profile"]).IsEmpty();
    }

    [Test]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource)]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource)]
    public async Task Poller_Overrides_Model_And_Inherited_Profile_Aliases(string pollerType)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () =>
            ["AWS__PROFILE", "aws_profile", "aws__AWSPROFILENAME", "AWS:AWSProfilesLocation", "AWS__ProfilesLocation"]));
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var poller = AddPoller(builder, pollerType, "poller");
        builder.CreateResourceBuilder(poller)
            .WithEnvironment("aws:Profile", "marker")
            .WithEnvironment("aws:AWSProfileName", "marker");

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(variables["AWS__PROFILE"]).IsEmpty();
        await Assert.That(variables["aws:Profile"]).IsEmpty();
        await Assert.That(variables).ContainsKey("aws__AWSPROFILENAME");
        await Assert.That(variables["aws__AWSPROFILENAME"]).IsEmpty();
        await Assert.That(variables["aws:AWSProfileName"]).IsEmpty();
        await Assert.That(variables).DoesNotContainKey("AWS:AWSProfilesLocation");
        await Assert.That(variables).DoesNotContainKey("AWS__ProfilesLocation");

        if (OperatingSystem.IsWindows())
        {
            await Assert.That(variables["aws_profile"]).IsEqualTo("default");
        }
        else
        {
            await Assert.That(variables).DoesNotContainKey("aws_profile");
        }
    }

    [Test]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource, "CreateSQSEventConfig", "SQS_EVENTSOURCE_CONFIG")]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "CreateDynamoDBStreamsEventConfig", "DYNAMODB_STREAMS_EVENTSOURCE_CONFIG")]
    public async Task Poller_Config_Loses_Only_The_Profile_And_Region_Of_The_Lambda_Function(string pollerType, string upstreamWriter, string configKey)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var poller = AddPoller(builder, pollerType, "poller");
        var awsConfig = builder.AddAWSSDKConfig();
        var withoutIdentity = WriteUpstreamConfig();
        awsConfig.WithProfile("synthetic-profile").WithRegion(RegionEndpoint.EUCentral1);
        var withIdentity = WriteUpstreamConfig();
        builder.CreateResourceBuilder(poller).WithEnvironment(configKey, withIdentity);

        var variables = await StartAndEvaluateAsync(builder, localStack, poller);

        await Assert.That(withIdentity).Contains("synthetic-profile").And.Contains("eu-central-1");
        await Assert.That(variables[configKey]).IsEqualTo(withoutIdentity);

        // The AWS integration's own writer, so a changed format fails here.
        string WriteUpstreamConfig() => (string)poller.GetType().GetMethod(upstreamWriter, BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, ["source", "function", "http://localhost:5050", null, awsConfig])!;
    }

    [Test]
    [Arguments("floci", AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "eu-west-1", "0.14.1", true)]
    [Arguments("floci", AwsUpstreamTypes.SqsEventSourceResource, "eu-west-1", "0.14.1", true)]
    [Arguments("localstack", AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "eu-west-1", "0.14.1", true)]
    [Arguments("localstack", AwsUpstreamTypes.SqsEventSourceResource, "eu-west-1", "0.14.1", false)]
    [Arguments("floci", AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "us-east-1", "0.14.1", false)]
    [Arguments("floci", AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "eu-west-1", "0.17.0", false)]
    [Arguments("floci", AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "eu-west-1", null, false)]
    public async Task An_Old_Test_Tool_Is_Reported_Where_The_Event_Source_Cannot_Work(
        string backend, string pollerType, string region, string? installed, bool warns)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        IAwsEmulatorBackend emulator = backend == "floci"
            ? builder.AddFlociForAws("emulator", options => options.WithRegion(region)).Resource
            : builder.AddLocalStack("emulator", options => options.WithRegion(region)).WithLegacyRuntime().Resource;
        var poller = AddPoller(builder, pollerType, "poller");
        var rule = new EventSourcePollerAutoWireRule(new LambdaTestToolWarning(_ => Task.FromResult(installed)));
        rule.AutoWire(poller, new AwsAutoWireContext(builder, emulator, new AwsProfileEnvironment(static () => [])));
        await using var app = builder.Build();

        await builder.Eventing.PublishAsync(new BeforeResourceStartedEvent(poller, app.Services));

        var lines = await AutoWireTestHost.ReadLogsAsync(app, poller);
        var log = string.Join('\n', lines);
        await Assert.That(log.Contains("OverrideMinimumInstallVersion = \"0.17.0\"", StringComparison.Ordinal)).IsEqualTo(warns);
    }

    [Test]
    public async Task An_Ordinary_Executable_Is_Not_A_Poller()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".");

        var variables = await StartAndEvaluateAsync(builder, localStack, worker.Resource);

        // The executable is auto-wired as a host process, never with the poller's settings.
        await Assert.That(new EventSourcePollerAutoWireRule(LambdaTestToolWarning.Default).Applies(worker.Resource, [])).IsFalse();
        await Assert.That(variables).DoesNotContainKey("AWS_ENDPOINT_URL_DYNAMODB");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("False");
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    private static async Task<IReadOnlyDictionary<string, string>> StartAndEvaluateAsync(
        IDistributedApplicationBuilder builder, IResourceBuilder<LocalStackResource> localStack, IResource resource)
    {
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);
        return await AutoWireTestHost.EvaluateAsync(builder, resource, KnownNetworkIdentifiers.LocalhostNetwork);
    }

    private static ExecutableResource AddPoller(IDistributedApplicationBuilder builder, string typeName, string name)
        => builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(typeName, name)).Resource;
}
