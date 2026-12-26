using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsBridgeTests
{
    private static readonly ConditionalWeakTable<DistributedApplication, Task> BeforeStartSubscriptions = [];

    [Test]
    public async Task Disabled_Only_Run_Registers_No_Workload_Services()
    {
        var builder = CreateRunBuilder();
        builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        await using var app = builder.Build();

        await Assert.That(app.Services.GetServices<IDistributedApplicationEventingSubscriber>().OfType<AwsWorkloadAutoWireSubscriber>()).IsEmpty();
        await Assert.That(app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>()).IsEmpty();
    }

    [Test]
    public async Task An_Enabled_Declaration_After_A_Disabled_One_Registers_And_Wires_Workloads_Once()
    {
        var builder = CreateRunBuilder();
        builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        builder.AddLocalStack("enabled").WithLegacyRuntime();
        var workload = builder.AddExecutable("worker", "unused-command", ".");
        await using var app = builder.Build();

        await PublishBeforeStartAsync(app);

        await Assert.That(app.Services.GetServices<IDistributedApplicationEventingSubscriber>().OfType<AwsWorkloadAutoWireSubscriber>()).HasSingleItem();
        await Assert.That(app.Services.GetServices<IHostedService>().OfType<AwsIdentitySentinel>()).HasSingleItem();
        await Assert.That(workload.Resource.Annotations.OfType<AwsAutoWiredAnnotation>().Select(annotation => annotation.Emulator.Name))
            .IsEquivalentTo(["enabled"], CollectionOrdering.Matching);
        await Assert.That(workload.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(2);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Stack_Added_After_The_Sweep_Stops_Startup_Before_Aws_Can_Provision_It(bool awsDeclaredFirst)
    {
        var builder = CreateRunBuilder();

        if (awsDeclaredFirst)
        {
            builder.AddAWSCloudFormationTemplate("declared", "unused-template.json");
        }

        builder.AddLocalStack("emulator").WithLegacyRuntime();

        if (!awsDeclaredFirst)
        {
            builder.AddAWSCloudFormationTemplate("declared", "unused-template.json");
        }

        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.AddResource(TestResourceFactory.CreateStackResource("late-stack"));
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        // Aspire runs the subscribers in this order, and AWS starts to provision in its own.
        var subscribers = app.Services.GetServices<IDistributedApplicationEventingSubscriber>().ToList();
        await Assert.That(subscribers.FindIndex(subscriber => subscriber is AwsWorkloadAutoWireSubscriber))
            .IsLessThan(subscribers.FindIndex(subscriber => subscriber.GetType().Assembly == typeof(IAWSResource).Assembly));
        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("'late-stack'").And.Contains("'emulator'").And.Contains("before the AppHost is built");
    }

    [Test]
    public async Task EnsureRegistered_Subscribes_Once_For_Many_Calls()
    {
        var builder = CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        builder.AddLocalStack("first", options => options.WithEnabled(false));
        builder.AddLocalStack("second", options => options.WithEnabled(false));
        await using var app = builder.Build();

        await PublishBeforeStartAsync(app);

        var messages = DisabledMessages(logger);
        await Assert.That(messages).HasSingleItem();
        await Assert.That(messages[0]).Contains("first").And.Contains("second");
    }

    [Test]
    public async Task Disabled_Backends_Are_Logged_Once_With_Their_Own_Configuration_Keys()
    {
        var builder = CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        builder.AddLocalStack("localstack", options => options.WithEnabled(false));
        AwsBridge.EnsureRegistered(builder, new DisabledBackend("alternate", "Test:Hosting:Alternate:Enabled"));
        await using var app = builder.Build();

        await PublishBeforeStartAsync(app);

        var messages = DisabledMessages(logger);
        await Assert.That(messages).HasSingleItem();
        await Assert.That(messages[0])
            .Contains("'localstack' is disabled (Aspire:Hosting:LocalStack:Enabled=false)")
            .And.Contains("'alternate' is disabled (Test:Hosting:Alternate:Enabled=false)")
            .And.Contains("AWS resources use the configured AWS account");
    }

    [Test]
    public async Task Only_The_Selected_Backend_Contributes_Settings()
    {
        var builder = CreateRunBuilder();
        var selected = builder.AddLocalStack("selected", options => options
                .WithRegion("eu-central-1")
                .WithCredentials("selected-key", "selected-secret"))
            .WithLegacyRuntime();
        var endpoint = selected.Resource.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 4599, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        AwsBridge.EnsureRegistered(builder, new DisabledBackend("alternate", "Test:Hosting:Alternate:Enabled"));
        var workload = builder.AddExecutable("worker", "unused-command", ".");
        await using var app = builder.Build();

        await PublishBeforeStartAsync(app);
        await PublishBeforeStartAsync(app);

        var environment = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            workload.Resource, builder.ExecutionContext, workload.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        await Assert.That(environment["AWS_ENDPOINT_URL"]).IsEqualTo("http://localhost:4599");
        await Assert.That(environment["AWS_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(environment["AWS_ACCESS_KEY_ID"]).IsEqualTo("selected-key");
        await Assert.That(environment["AWS_SECRET_ACCESS_KEY"]).IsEqualTo("selected-secret");
        await Assert.That(workload.Resource.Annotations.OfType<AwsAutoWiredAnnotation>().Select(annotation => annotation.Emulator.Name))
            .IsEquivalentTo(["selected"], CollectionOrdering.Matching);
        await Assert.That(workload.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(2);
        var healthChecks = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthChecks.Registrations.Select(static registration => registration.Name))
            .IsEquivalentTo(["localstack_health_selected"], CollectionOrdering.Matching);
        await Assert.That(app.Services.GetServices<IDistributedApplicationEventingSubscriber>().OfType<AwsWorkloadAutoWireSubscriber>()).HasSingleItem();
    }

    [Test]
    public async Task Health_Client_Is_Registered_Once_For_Two_Backends()
    {
        var builder = CreateRunBuilder();

        EmulatorHttpClient.Add(builder.Services, Constants.LocalStackHealthClientName);
        EmulatorHttpClient.Add(builder.Services, Constants.LocalStackHealthClientName);
        await using var app = builder.Build();

        var clients = app.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();
        await Assert.That(clients.Get(Constants.LocalStackHealthClientName).HttpClientActions).HasSingleItem();
        var filters = app.Services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules;
        foreach (var handler in new[] { "ClientHandler", "LogicalHandler" })
        {
            var category = $"System.Net.Http.HttpClient.{Constants.LocalStackHealthClientName}.{handler}";
            await Assert.That(filters.Single(filter => filter.CategoryName == category).LogLevel).IsEqualTo(LogLevel.Warning);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Call_Order_Does_Not_Matter(bool dynamoDbFirst)
    {
        var builder = CreateRunBuilder();

        if (dynamoDbFirst)
        {
            builder.AddAWSDynamoDBLocal("ddb-local");
        }

        builder.AddLocalStack("emulator");

        if (!dynamoDbFirst)
        {
            builder.AddAWSDynamoDBLocal("ddb-local");
        }

        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("'emulator'").And.Contains("'ddb-local'");
    }

    [Test]
    public async Task Mixed_Composition_Drops_Only_Disabled_Emulator_Waits_And_Logs_The_Enabled_Emulator()
    {
        var builder = CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        var enabled = builder.AddLocalStack("enabled").WithLegacyRuntime();
        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var unrelated = builder.AddContainer("unrelated", "unused-test-image");
        var worker = builder.AddContainer("worker", "unused-test-image")
            .WaitFor(enabled)
            .WaitFor(disabled)
            .WaitFor(unrelated);
        var relationships = worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>().ToArray();
        await using var app = builder.Build();

        await PublishBeforeStartAsync(app);

        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo(["enabled", "unrelated"], CollectionOrdering.Matching);
        await Assert.That(relationships.Select(relationship => relationship.Resource.Name)).Contains("disabled");
        await Assert.That(worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>())
            .IsEquivalentTo(relationships, CollectionOrdering.Matching);
        var messages = DisabledMessages(logger);
        await Assert.That(messages).HasSingleItem();
        await Assert.That(messages[0]).Contains("'disabled' is disabled (Aspire:Hosting:LocalStack:Enabled=false)")
            .And.Contains("'enabled' remains enabled").And.Contains("worker -> disabled")
            .And.DoesNotContain("configured AWS account");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Forbidden_Composition_Rejects_Before_Dropping_Waits_Or_Logging(bool addSecondEmulator)
    {
        var builder = CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        builder.AddLocalStack("enabled");
        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var worker = builder.AddContainer("worker", "unused-test-image").WaitFor(disabled);
        var conflicting = addSecondEmulator
            ? builder.AddLocalStack("second").Resource.Name
            : builder.AddAWSDynamoDBLocal("ddb-local").Resource.Name;
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("'enabled'").And.Contains($"'{conflicting}'");
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo(["disabled"], CollectionOrdering.Matching);
        await Assert.That(DisabledMessages(logger)).IsEmpty();
    }

    [Test]
    public async Task Disabled_Emulator_Drops_User_Waits_And_Logs_Once()
    {
        var builder = CreateRunBuilder();
        var logger = CaptureAppHostLogs(builder);
        var disabled = builder.AddLocalStack("emulator", options => options.WithEnabled(false));
        var unrelated = builder.AddContainer("unrelated", "unused-test-image");
        var project = builder.AddDotnetProject("worker", TestDataBuilders.GetTestProjectPath())
            .WaitFor(disabled)
            .WaitFor(unrelated)
            .WaitFor(disabled);
        await using var app = builder.Build();

        var waits = project.Resource.Annotations.OfType<WaitAnnotation>().ToArray();
        await Assert.That(waits.Count(wait => ReferenceEquals(wait.Resource, disabled.Resource))).IsEqualTo(2);
        await Assert.That(waits.Select(wait => wait.Resource.Name)).Contains("unrelated");
        var retained = waits.Where(wait => !ReferenceEquals(wait.Resource, disabled.Resource));

        await PublishBeforeStartAsync(app);

        await Assert.That(project.Resource.Annotations.OfType<WaitAnnotation>()).IsEquivalentTo(retained, CollectionOrdering.Matching);
        var messages = DisabledMessages(logger);
        await Assert.That(messages).HasSingleItem();
        await Assert.That(messages[0])
            .Contains("AWS cloud emulator 'emulator' is disabled (Aspire:Hosting:LocalStack:Enabled=false); AWS resources use the configured AWS account")
            .And.Contains("worker -> emulator");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Publish_Mode_Runs_No_Guard(bool addEnabledEmulators)
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        var logger = CaptureAppHostLogs(builder);

        if (addEnabledEmulators)
        {
            builder.AddLocalStack("emulator-one");
            builder.AddLocalStack("emulator-two");
        }

        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var worker = builder.AddContainer("worker", "unused-test-image").WaitFor(disabled);
        await using var app = builder.Build();

        await Assert.That(() => PublishBeforeStartAsync(app)).ThrowsNothing();
        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo(["disabled"], CollectionOrdering.Matching);
        await Assert.That(DisabledMessages(logger)).IsEmpty();
    }

    private static ILogger<DistributedApplication> CaptureAppHostLogs(IDistributedApplicationBuilder builder)
    {
        var logger = Substitute.For<ILogger<DistributedApplication>>();
        logger.IsEnabled(LogLevel.Information).Returns(true);
        builder.Services.AddSingleton(logger);
        return logger;
    }

    private static string[] DisabledMessages(ILogger<DistributedApplication> logger) =>
    [
        .. logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Information)
            .Select(static call => call.GetArguments()[2]?.ToString())
            .OfType<string>()
            .Where(static message => message.StartsWith("AWS cloud emulator", StringComparison.Ordinal))
    ];

    internal static IDistributedApplicationBuilder CreateRunBuilder(params string[] inheritedNames)
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);

        // A profile in the developer's shell must not decide a test. A test that needs one names it here.
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => inheritedNames));
        return builder;
    }

    internal static void AddBeforeStartSubscriber(IDistributedApplicationBuilder builder, Func<BeforeStartEvent, CancellationToken, Task> callback) =>
        builder.Services.AddSingleton<IDistributedApplicationEventingSubscriber>(new ModelTestBeforeStartSubscriber(callback));

    internal static async Task PublishBeforeStartAsync(DistributedApplication app)
    {
        await BeforeStartSubscriptions.GetValue(app, SubscribeForModelTestsAsync);
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        await app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(new BeforeStartEvent(app.Services, model));
    }

    private static async Task SubscribeForModelTestsAsync(DistributedApplication app)
    {
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        var executionContext = app.Services.GetRequiredService<DistributedApplicationExecutionContext>();
        foreach (var subscriber in app.Services.GetServices<IDistributedApplicationEventingSubscriber>())
        {
            // Keep model-only tests offline; the AWS provisioner would start background work on publication.
            if (subscriber is AwsWorkloadAutoWireSubscriber or ModelTestBeforeStartSubscriber)
            {
                await subscriber.SubscribeAsync(eventing, executionContext, CancellationToken.None);
            }
        }
    }

    private sealed class ModelTestBeforeStartSubscriber(Func<BeforeStartEvent, CancellationToken, Task> callback)
        : IDistributedApplicationEventingSubscriber
    {
        public Task SubscribeAsync(IDistributedApplicationEventing eventing, DistributedApplicationExecutionContext executionContext,
            CancellationToken cancellationToken)
        {
            eventing.Subscribe(callback);
            return Task.CompletedTask;
        }
    }

    private sealed class DisabledBackend(string name, string enabledConfigurationKey) : ContainerResource(name), IAwsEmulatorBackend
    {
        public bool IsEnabled => false;

        public EndpointReference Edge => throw new InvalidOperationException("A disabled backend has no endpoint.");

        public AwsEmulatorIdentity Identity => throw new InvalidOperationException("A disabled backend has no identity.");

        public AwsConnectionStyle? ConnectionStyle => throw new InvalidOperationException("A disabled backend auto-wires nothing.");

        public bool ShowResources => throw new InvalidOperationException("A disabled backend has no rows.");

        public Task<ImmutableArray<ServiceInventory>> ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A disabled backend is not asked.");

        public ImmutableArray<QueueMessage> ReadMessages(string answer) =>
            throw new InvalidOperationException("A disabled backend is not asked.");

        public string BackendDisplayName => "Alternate backend";

        public string EnabledConfigurationKey => enabledConfigurationKey;

        public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
            throw new InvalidOperationException("A disabled backend must not be validated.");
    }
}
