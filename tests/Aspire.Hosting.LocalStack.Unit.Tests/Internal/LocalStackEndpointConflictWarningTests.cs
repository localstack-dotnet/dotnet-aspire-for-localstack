using Aspire.Hosting.Eventing;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Internal;

public class LocalStackEndpointConflictWarningTests
{
    private const string EndpointValue = "http://native-endpoint:4566";

    [Test]
    [Arguments("AWS_ENDPOINT_URL")]
    [Arguments("AWS_ENDPOINT_URL_SQS")]
    [Arguments("aws_endpoint_url_sqs")]
    public async Task Warns_Once_When_LocalStack_Client_Proxy_And_Native_Endpoint_Are_Configured(string endpointKey)
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            worker.WithEnvironment("LocalStack__UseLocalStack", "true");
            worker.WithEnvironment(endpointKey, EndpointValue);
            worker.WithEnvironment("AWS_SECRET_ACCESS_KEY", "native-secret");
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        var result = await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(1);
        await Assert.That(logLines.Single(IsWarningLog)).Contains("worker");
        await Assert.That(logLines.Single(IsWarningLog)).Contains("Choose either LocalStack.Client proxy routing or native AWS SDK endpoint routing");
        await Assert.That(logLines.Single(IsWarningLog)).DoesNotContain(EndpointValue);
        await Assert.That(logLines.Single(IsWarningLog)).DoesNotContain("native-secret");
        await Assert.That(result.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)).ContainsKey(endpointKey);
    }

    [Test]
    public async Task Warns_When_The_Package_Emits_The_Client_Settings_For_A_Workload_With_A_Native_Endpoint()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithEnabled(true)).WithLegacyRuntime();
        AllocateLocalhostEndpoint(localStack.Resource);
        builder.AddResource(new ExecutableResource("worker", "run-worker", "."))
            .WithReference(localStack)
            .WithEnvironment("AWS_ENDPOINT_URL", EndpointValue);
        await using var app = builder.Build();
        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        var result = await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(result.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(1);
    }

    [Test]
    [Arguments("false")]
    [Arguments("")]
    public async Task Does_Not_Warn_When_LocalStack_Client_Proxy_Is_False_Or_Missing(string useLocalStackValue)
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            if (useLocalStackValue.Length > 0)
            {
                worker.WithEnvironment("LocalStack__UseLocalStack", useLocalStackValue);
            }

            worker.WithEnvironment("AWS_ENDPOINT_URL", EndpointValue);
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(0);
    }

    [Test]
    public async Task Does_Not_Warn_For_A_Workload_That_Does_Not_Reference_The_Emulator()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack", options => options.WithEnabled(true)).WithLegacyRuntime();
        builder.AddResource(new ExecutableResource("worker", "run-worker", "."))
            .WithEnvironment("LocalStack__UseLocalStack", "true")
            .WithEnvironment("AWS_ENDPOINT_URL", EndpointValue);
        await using var app = builder.Build();

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(0);
    }

    [Test]
    public async Task Warning_Callback_Does_Not_Change_Environment()
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            worker.WithEnvironment("LocalStack__UseLocalStack", "true");
            worker.WithEnvironment("AWS_ENDPOINT_URL_SQS", EndpointValue);
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        var afterStartEnvironment = await BuildEnvironment(worker);

        await Assert.That(afterStartEnvironment.EnvironmentVariables.ToArray()).IsEquivalentTo(
        [
            new KeyValuePair<string, string>("LocalStack__UseLocalStack", "true"),
            new KeyValuePair<string, string>("AWS_ENDPOINT_URL_SQS", EndpointValue),
        ]);
    }

    [Test]
    public async Task Duplicate_Registration_Adds_One_Marker_Annotation_And_One_Warning()
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            worker.WithEnvironment("LocalStack__UseLocalStack", "true");
            worker.WithEnvironment("AWS_ENDPOINT_URL", EndpointValue);
            RegisterWarningAtBeforeStart(builder, worker);
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(worker.Annotations.OfType<LocalStackEndpointConflictWarningAnnotation>()).HasSingleItem();
        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(1);
    }

    [Test]
    public async Task Endpoint_Callback_Appended_After_Warning_Registration_Is_Not_Observed()
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            worker.WithEnvironment("LocalStack__UseLocalStack", "true");

            builder.OnBeforeStart((_, _) =>
            {
                worker.WithEnvironment("AWS_ENDPOINT_URL", EndpointValue);
                return Task.CompletedTask;
            });
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        var result = await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(result.EnvironmentVariables.ToDictionary(StringComparer.Ordinal)).ContainsKey("AWS_ENDPOINT_URL");
        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(0);
    }

    [Test]
    public async Task Does_Not_Warn_For_Endpoint_Key_That_Only_Shares_The_Prefix_Text()
    {
        await using var app = CreateAppWithWorker(builder =>
        {
            var worker = AddWatchedWorker(builder);

            worker.WithEnvironment("LocalStack__UseLocalStack", "true");
            worker.WithEnvironment("AWS_ENDPOINT_URLISH", EndpointValue);
        });

        var worker = app.GetResource<ExecutableResource>("worker");

        await PublishBeforeStart(app);
        await BuildEnvironment(worker);
        var logLines = await GetLogs(app, worker);

        await Assert.That(logLines.Count(IsWarningLog)).IsEqualTo(0);
    }

    private static DistributedApplication CreateAppWithWorker(Action<IDistributedApplicationBuilder> configure)
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        configure(builder);
        return builder.Build();
    }

    /// <summary>Adds a worker whose warning is registered at BeforeStart, without the package's own settings.</summary>
    private static IResourceBuilder<ExecutableResource> AddWatchedWorker(IDistributedApplicationBuilder builder)
    {
        var worker = builder.AddResource(new ExecutableResource("worker", "run-worker", "."));
        RegisterWarningAtBeforeStart(builder, worker);
        return worker;
    }

    private static void RegisterWarningAtBeforeStart(IDistributedApplicationBuilder builder, IResourceBuilder<ExecutableResource> worker)
        => builder.OnBeforeStart((startEvent, _) =>
        {
            LocalStackEndpointConflictWarning.Register(worker.Resource, startEvent.Services.GetRequiredService<ResourceLoggerService>());
            return Task.CompletedTask;
        });

    private static void AllocateLocalhostEndpoint(LocalStackResource resource)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 4566, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
    }

    private static async Task PublishBeforeStart(DistributedApplication app)
    {
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();

        await eventing.PublishAsync(new BeforeStartEvent(app.Services, model), CancellationToken.None);
    }

    private static Task<IExecutionConfigurationResult> BuildEnvironment(IResource resource)
        => ExecutionConfigurationBuilder.Create(resource)
            .WithEnvironmentVariablesConfig()
            .BuildAsync(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), NullLogger.Instance, CancellationToken.None);

    /// <summary>
    /// Reads the lines logged so far for the resource. In run mode Aspire keys the log by the resource's instance name,
    /// so the public watch, which resolves it, is the reliable reader in both modes.
    /// </summary>
    private static async Task<List<string>> GetLogs(DistributedApplication app, ExecutableResource resource)
    {
        var loggerService = app.Services.GetRequiredService<ResourceLoggerService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            // The first batch is the backlog of everything logged before the watch started.
            await using var lines = loggerService.WatchAsync(resource).WithCancellation(timeout.Token).GetAsyncEnumerator();
            if (await lines.MoveNextAsync())
            {
                return [.. lines.Current.Select(static line => line.Content)];
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // WatchAsync yields no first batch while the backlog is empty.
            return [];
        }

        return [];
    }

    private static bool IsWarningLog(string logLine)
        => logLine.Contains("LocalStack.Client proxy routing", StringComparison.Ordinal);
}
