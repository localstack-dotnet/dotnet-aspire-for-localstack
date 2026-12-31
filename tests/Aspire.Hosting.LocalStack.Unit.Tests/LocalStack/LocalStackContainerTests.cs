using Aspire.Hosting.Eventing;
using Microsoft.Extensions.Logging;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class LocalStackContainerTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Docker_Host_Is_Set_Only_With_The_Socket(bool mountSocket)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();

        if (mountSocket)
        {
            localStack.WithDockerSocket();
        }

        var variables = await EvaluateEnvironment(localStack);
        var mounts = localStack.Resource.Annotations.OfType<ContainerMountAnnotation>();

        if (mountSocket)
        {
            var mount = mounts.Single();
            await Assert.That(mount.Type).IsEqualTo(ContainerMountType.BindMount);
            await Assert.That(mount.Source).IsEqualTo("/var/run/docker.sock");
            await Assert.That(mount.Target).IsEqualTo("/var/run/docker.sock");
            await Assert.That(variables["DOCKER_HOST"]).IsEqualTo("unix:///var/run/docker.sock");
        }
        else
        {
            await Assert.That(mounts).IsEmpty();
            await Assert.That(variables).DoesNotContainKey("DOCKER_HOST");
        }
    }

    [Test]
    public async Task No_Localstack_Host_Is_Injected_And_A_Pinned_Host_Port_Does_Not_Leak_Into_The_Container()
    {
        const int pinnedHostPort = 4567;
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithEndpoint("http", endpoint => endpoint.Port = pinnedHostPort);
        await using var app = builder.Build();

        // Aspire allocates the endpoint before it builds the container's environment; connection-string handlers run in between.
        await PublishBeforeStart(app);
        AllocateHostEndpoint(localStack, pinnedHostPort);
        await PublishConnectionStringAvailable(app, localStack.Resource);
        var variables = await EvaluateEnvironment(localStack);

        await Assert.That(variables).DoesNotContainKey("LOCALSTACK_HOST");
        await Assert.That(localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single().Port).IsEqualTo(pinnedHostPort);
    }

    [Test]
    [Arguments(null, "dynamic")]
    [Arguments("standard", "standard")]
    public async Task Sqs_Endpoint_Strategy_Is_Dynamic_Unless_The_User_Sets_One(string? userStrategy, string expected)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();

        if (userStrategy is not null)
        {
            localStack.WithEnvironment("SQS_ENDPOINT_STRATEGY", userStrategy);
        }

        var variables = await EvaluateEnvironment(localStack);

        await Assert.That(variables).ContainsKey("SQS_ENDPOINT_STRATEGY");
        await Assert.That(variables["SQS_ENDPOINT_STRATEGY"]).IsEqualTo(expected);
    }

    [Test]
    public async Task Debug_Is_Opt_In_And_Error_Is_The_Default_Log_Level()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();
        var variables = await EvaluateEnvironment(localStack);
        await Assert.That(variables).DoesNotContainKey("DEBUG");
        await Assert.That(variables["LS_LOG"]).IsEqualTo("error");

        localStack.WithLogLevel(LogLevel.Trace).WithEnvironment("DEBUG", "1");
        variables = await EvaluateEnvironment(localStack);

        await Assert.That(variables["DEBUG"]).IsEqualTo("1");
        await Assert.That(variables["LS_LOG"]).IsEqualTo("trace");
    }

    [Test]
    [Arguments(ContainerLifetime.Session, null)]
    [Arguments(ContainerLifetime.Session, 1234)]
    [Arguments(ContainerLifetime.Persistent, null)]
    [Arguments(ContainerLifetime.Persistent, 1234)]
    public async Task Persistent_Lifetime_Does_Not_Fix_A_Host_Port(ContainerLifetime lifetime, int? port)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithLifetime(lifetime);

        if (port is not null)
        {
            localStack.WithEndpoint("http", endpoint => endpoint.Port = port);
        }
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        var endpoint = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        await Assert.That(endpoint.Port).IsEqualTo(port);
        await Assert.That(endpoint.TargetPort).IsEqualTo(Constants.DefaultContainerPort);
    }

    [Test]
    [Arguments("SERVICES", "lambda", true)]
    [Arguments("SERVICES", "sqs", false)]
    [Arguments("EAGER_SERVICE_LOADING", "1", true)]
    [Arguments("EAGER_SERVICE_LOADING", "1", false)]
    public async Task User_Set_SERVICES_With_Eager_Services_Is_Rejected(string key, string value, bool environmentFirst)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime();

        if (environmentFirst)
        {
            localStack.WithEnvironment(key, value);
        }
        localStack.WithEagerServices(AwsEmulatorService.Sqs);

        if (!environmentFirst)
        {
            localStack.WithEnvironment(key, value);
        }
        await using var app = builder.Build();
        await PublishBeforeStart(app);

        var error = await Assert.That(async () => { await EvaluateEnvironment(localStack); }).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error!.Message).Contains($"Cannot set '{key}'").And.Contains("WithEagerServices");
    }

    [Test]
    public async Task Eager_Services_Set_Loading_Env_And_Health_Requirements()
    {
        var lazyBuilder = CreateRunBuilder();
        var lazy = lazyBuilder.AddLocalStack("lazy").WithLegacyRuntime().WithEagerServices();
        await using var lazyApp = lazyBuilder.Build();
        await PublishBeforeStart(lazyApp);
        var eagerBuilder = CreateRunBuilder();
        var eager = eagerBuilder.AddLocalStack("eager").WithLegacyRuntime()
            .WithEagerServices(AwsEmulatorService.Lambda)
            .WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.DynamoDb, AwsEmulatorService.S3)
            .WithEagerServices();
        await using var eagerApp = eagerBuilder.Build();
        await PublishBeforeStart(eagerApp);

        var lazyVariables = await EvaluateEnvironment(lazy);
        var eagerVariables = await EvaluateEnvironment(eager);

        await Assert.That(lazyVariables).DoesNotContainKey("SERVICES").And.DoesNotContainKey("EAGER_SERVICE_LOADING");
        await Assert.That(lazy.Resource.RequiredServices).IsEmpty();
        await Assert.That(lazy.Resource.HealthCheckRegistration!.Tags).Contains("lazy").And.DoesNotContain("eager");
        // A nonempty call replaces the earlier list; the empty call leaves it unchanged.
        await Assert.That(eagerVariables["SERVICES"]).IsEqualTo("sqs,dynamodb,s3");
        await Assert.That(eagerVariables["EAGER_SERVICE_LOADING"]).IsEqualTo("1");
        await Assert.That(eager.Resource.ResolveRequiredServiceKeys()).IsEquivalentTo(["sqs", "dynamodb", "s3"], CollectionOrdering.Matching);
        await Assert.That(eager.Resource.HealthCheckRegistration!.Tags).Contains("eager").And.DoesNotContain("lazy");
    }

    [Test]
    [Arguments((AwsEmulatorService)999)]
    [Arguments((AwsEmulatorService)(-1))]
    public async Task Eager_Services_Reject_Undefined_Enum_Values(AwsEmulatorService invalid)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();

        var exception = await Assert.That(() => localStack.WithEagerServices(AwsEmulatorService.Sqs, invalid))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(exception!.ParamName).IsEqualTo("services");
        await Assert.That(localStack.Resource.RequiredServices).IsEmpty();
    }

    [Test]
    public async Task Shared_Status_Key_Is_Required_Once()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime()
            .WithEagerServices(
                AwsEmulatorService.Sqs,
                AwsEmulatorService.Sqs,
                AwsEmulatorService.Events,
                AwsEmulatorService.EventBridge,
                AwsEmulatorService.DynamoDb,
                AwsEmulatorService.DynamoDbStreams);
        await using var app = builder.Build();
        await PublishBeforeStart(app);

        var variables = await EvaluateEnvironment(localStack);

        await Assert.That(variables["SERVICES"]).IsEqualTo("sqs,events,dynamodb,dynamodbstreams");
        await Assert.That(variables["EAGER_SERVICE_LOADING"]).IsEqualTo("1");
        await Assert.That(localStack.Resource.ResolveRequiredServiceKeys())
            .IsEquivalentTo(["sqs", "events", "dynamodb", "dynamodbstreams"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Replacing_Requirements_Updates_The_Effective_Set()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime()
            .WithEagerServices(AwsEmulatorService.Sqs)
            .WithEagerServices(AwsEmulatorService.S3)
            .WithEagerServices();
        await using var app = builder.Build();
        await PublishBeforeStart(app);

        var variables = await EvaluateEnvironment(localStack);

        await Assert.That(variables["SERVICES"]).IsEqualTo("s3");
        await Assert.That(localStack.Resource.ResolveRequiredServiceKeys()).IsEquivalentTo(["s3"], CollectionOrdering.Matching);

        var disabledBuilder = CreateRunBuilder();
        var disabled = disabledBuilder.AddLocalStack("disabled", options => options.WithEnabled(false))
            .WithEagerServices(AwsEmulatorService.Pinpoint)
            .WithEagerServices((AwsEmulatorService)999);
        await using var disabledApp = disabledBuilder.Build();
        await PublishBeforeStart(disabledApp);

        await Assert.That(disabled.Resource.RequiredServices).IsEmpty();
        await Assert.That(disabled.Resource.HealthCheckRegistration).IsNull();
    }

    [Test]
    [Arguments(false, AwsEmulatorService.Pinpoint, "Pinpoint")]
    [Arguments(true, AwsEmulatorService.ApiGatewayV2, "ApiGatewayV2")]
    public async Task Unmapped_Service_Fails_Before_Start_With_Zero_Provisioning(
        bool legacy, AwsEmulatorService unmappedService, string expectedName)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("ls-unmapped").WithEagerServices(unmappedService);

        if (legacy)
        {
            localStack.WithLegacyRuntime();
        }

        var template = builder.AddAWSCloudFormationTemplate("template", "not-read.template");
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("ls-unmapped").And.Contains("LocalStack").And.Contains(expectedName);
        await Assert.That(template.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(template.Resource.CloudFormationClient).IsNull();
    }

    [Test]
    public async Task Current_Image_Tag_Matches_The_Bound_Service_Catalog()
    {
        var currentTag = (string?)typeof(LocalStackContainerImageTags)
            .GetField(nameof(LocalStackContainerImageTags.Tag), BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetRawConstantValue();
        var boundTag = (string?)typeof(LocalStackServiceCatalog)
            .GetField(nameof(LocalStackServiceCatalog.CurrentImageTag), BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetRawConstantValue();

        await Assert.That(currentTag).IsEqualTo(boundTag);
    }

    [Test]
    public async Task Unmatched_Custom_Image_With_Eager_Services_Fails_Before_Start()
    {
        var builder = CreateRunBuilder();
        builder.AddLocalStack("ls-custom")
            .WithImageTag("custom-tag")
            .WithEagerServices(AwsEmulatorService.Sqs);
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("ls-custom").And.Contains("LocalStack").And.Contains("custom-tag");

        var mirrorBuilder = CreateRunBuilder();
        mirrorBuilder.AddLocalStack("ls-mirror")
            .WithImageRegistry("mirror.example")
            .WithEagerServices(AwsEmulatorService.Sqs);
        await using var mirrorApp = mirrorBuilder.Build();
        var mirrorError = await Assert.That(() => PublishBeforeStart(mirrorApp)).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(mirrorError!.Message).Contains("ls-mirror").And.Contains("mirror.example");

        var digestBuilder = CreateRunBuilder();
        digestBuilder.AddLocalStack("ls-digest")
            .WithImageSHA256(new string('a', 64))
            .WithEagerServices(AwsEmulatorService.Sqs);
        await using var digestApp = digestBuilder.Build();
        var digestError = await Assert.That(() => PublishBeforeStart(digestApp)).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(digestError!.Message).Contains("ls-digest").And.Contains("sha256:");
    }

    [Test]
    public async Task Default_Image_Is_The_Qualified_Current_Runtime()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var image = builder.AddLocalStack().Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Registry).IsEqualTo(LocalStackContainerImageTags.Registry);
        await Assert.That(image.Image).IsEqualTo(LocalStackContainerImageTags.Image);
        await Assert.That(image.Tag).IsEqualTo(LocalStackContainerImageTags.Tag);
        await Assert.That(image.SHA256).IsNull();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Native_Image_Overrides_Win_Over_The_Legacy_Preset_In_Either_Order(bool presetFirst)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var digest = new string('a', 64);
        var registry = WithPreset(builder.AddLocalStack("registry"), presetFirst, static b => b.WithImageRegistry("mirror.example"));
        var image = WithPreset(builder.AddLocalStack("image"), presetFirst, static b => b.WithImage("team/localstack", "custom-tag"));
        var tag = WithPreset(builder.AddLocalStack("tag"), presetFirst, static b => b.WithImageTag("custom-tag"));
        var pinned = WithPreset(builder.AddLocalStack("digest"), presetFirst, b => b.WithImageSHA256(digest));

        // The preset changes only the tag, and only while the tag is still the current default.
        await AssertImage(registry, "mirror.example", LocalStackContainerImageTags.Image, LocalStackContainerImageTags.LegacyTag);
        await AssertImage(image, LocalStackContainerImageTags.Registry, "team/localstack", "custom-tag");
        await AssertImage(tag, LocalStackContainerImageTags.Registry, LocalStackContainerImageTags.Image, "custom-tag");
        await Assert.That(pinned.Resource.Annotations.OfType<ContainerImageAnnotation>().Single().SHA256).IsEqualTo(digest);
        var capture = new LocalStackActivationImageCapture(new DistributedApplicationModel(builder.Resources));
        await capture.StartAsync(CancellationToken.None);

        foreach (var resource in new[] { registry, image, tag, pinned })
        {
            await Assert.That(LocalStackActivation.RequiresActivationToken(resource.Resource.Activation.PreparedImageReference,
                LocalStackRuntimeCatalog.Production.Current)).IsFalse();
        }
    }

    [Test]
    public async Task Fluent_Methods_Are_No_Ops_On_A_Disabled_Emulator()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));
        var calls = new Func<IResourceBuilder<LocalStackResource>, IResourceBuilder<LocalStackResource>>[]
        {
            static b => b.WithAuthToken(null!),
            static b => b.WithLegacyRuntime(),
            static b => b.WithEagerServices(null!),
            static b => b.WithEagerServices((AwsEmulatorService)999, AwsEmulatorService.Pinpoint),
            static b => b.WithEagerServices(AwsEmulatorService.Sqs),
            static b => b.WithDockerSocket(),
            static b => b.WithLogLevel(LogLevel.Debug),
            static b => b.WithLogLevel(LogLevel.Critical),
        };

        foreach (var call in calls)
        {
            await Assert.That(call(localStack)).IsSameReferenceAs(localStack);
        }

        await using var app = builder.Build();
        await PublishBeforeStart(app);
        await Assert.That(localStack.Resource.Annotations).IsEmpty();
        await Assert.That(localStack.Resource.RequiredServices).IsEmpty();
        await Assert.That(builder.Resources).DoesNotContain(localStack.Resource);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    private static IDistributedApplicationBuilder CreateRunBuilder()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        return builder;
    }

    private static Task PublishBeforeStart(DistributedApplication app) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));

    private static Task PublishConnectionStringAvailable(DistributedApplication app, LocalStackResource resource) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new ConnectionStringAvailableEvent(resource, app.Services));

    private static void AllocateHostEndpoint(IResourceBuilder<LocalStackResource> localStack, int port)
    {
        var endpoint = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", port, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
    }

    private static async Task<Dictionary<string, object>> EvaluateEnvironment(IResourceBuilder<LocalStackResource> resource)
    {
        var context = new EnvironmentCallbackContext(resource.ApplicationBuilder.ExecutionContext, resource.Resource);
        foreach (var annotation in resource.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }
        return context.EnvironmentVariables;
    }

    private static IResourceBuilder<LocalStackResource> WithPreset(IResourceBuilder<LocalStackResource> localStack, bool presetFirst,
        Func<IResourceBuilder<LocalStackResource>, IResourceBuilder<ContainerResource>> configure)
    {
        if (presetFirst)
        {
            localStack.WithLegacyRuntime();
        }

        configure(localStack);
        return presetFirst ? localStack : localStack.WithLegacyRuntime();
    }

    private static async Task AssertImage(IResourceBuilder<LocalStackResource> localStack, string registry, string image, string tag)
    {
        var annotation = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        await Assert.That(annotation.Registry).IsEqualTo(registry);
        await Assert.That(annotation.Image).IsEqualTo(image);
        await Assert.That(annotation.Tag).IsEqualTo(tag);
    }
}
