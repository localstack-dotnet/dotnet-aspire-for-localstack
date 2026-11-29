using Aspire.Hosting.Eventing;
using Aspire.Hosting.LocalStack.Aws;
using Microsoft.Extensions.Logging;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsBridgeTests
{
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
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task Call_Order_Does_Not_Matter(bool dynamoDbFirst, bool callUseLocalStack)
    {
        var builder = CreateRunBuilder();
        if (dynamoDbFirst)
        {
            builder.AddAWSDynamoDBLocal("ddb-local");
        }

        var emulator = builder.AddLocalStack("emulator");
        if (callUseLocalStack)
        {
            builder.UseLocalStack(emulator);
        }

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
            .IsEquivalentTo(["disabled"]);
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
            .IsEquivalentTo(["disabled"]);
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

    internal static IDistributedApplicationBuilder CreateRunBuilder() =>
        TestApplicationBuilder.CreateBuilder(["--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);

    internal static Task PublishBeforeStartAsync(DistributedApplication app)
    {
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        return app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeStartEvent(app.Services, model));
    }

    private sealed class DisabledBackend(string name, string enabledConfigurationKey) : ContainerResource(name), IAwsEmulatorBackend
    {
        public bool IsEnabled => false;

        public EndpointReference Edge => throw new InvalidOperationException("A disabled backend has no endpoint.");

        public AwsEmulatorIdentity Identity => throw new InvalidOperationException("A disabled backend has no identity.");

        public string BackendDisplayName => "Alternate backend";

        public string EnabledConfigurationKey => enabledConfigurationKey;

        public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
            throw new InvalidOperationException("A disabled backend must not be validated.");
    }
}
