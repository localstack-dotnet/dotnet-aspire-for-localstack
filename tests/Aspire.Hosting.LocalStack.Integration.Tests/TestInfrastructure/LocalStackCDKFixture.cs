namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Test fixture for LocalStack CDK provisioning integration tests.
/// Starts the AppHost once and shares it across all tests in the class.
/// </summary>
public sealed class LocalStackCdkFixture : IAsyncInitializer, IAsyncDisposable
{
    private DistributedApplication? _app;
    private IDisposable? _emulatorRegistration;
    private IDistributedApplicationTestingBuilder? _builder;
    private CloudFormationStackOutputs? _stackOutputs;

    public DistributedApplication App => _app ?? throw new InvalidOperationException("App not initialized");

    public string LocalStackEndpoint { get; private set; } = string.Empty;

    /// <summary>
    /// AWS region used by the AppHost and by the assertion clients.
    /// </summary>
    public string RegionName { get; } = RegionEndpoint.USWest2.SystemName;

    public CloudFormationStackOutputs StackOutputs => _stackOutputs ?? throw new InvalidOperationException("Stack outputs not initialized");

    public async Task InitializeAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cts.Token);

        var appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.LocalStack_Provisioning_CDK_AppHost>(runtime.CreateAppHostArguments(RegionName), cts.Token);
        _builder = appHost;
        await runtime.WriteImageReceiptAsync(appHost.Resources.Single(resource => resource.Name == "localstack"),
            "cdk", runtime.OutputDirectory, cts.Token);

        // Configure logging to capture Aspire app logs
        appHost.Services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Information)
                .AddFilter("Aspire.Hosting.Dcp", LogLevel.Warning);
        });

        _app = await appHost.BuildAsync(cts.Token);
        await _app.StartAsync(cts.Token);

        var resourceNotificationService = _app.Services.GetRequiredService<ResourceNotificationService>();

        // Wait for LocalStack to be healthy
        await resourceNotificationService.WaitForResourceHealthyAsync("localstack", cts.Token);
        await resourceNotificationService.WaitForResourceAsync("custom", KnownResourceStates.Running, cts.Token);
        await resourceNotificationService.WaitForResourceAsync("CDKBootstrap", KnownResourceStates.Running, cts.Token);

        // The emulator is an endpoint resource; tests reach it through its host endpoint.
        var endpoint = _app.GetEndpoint("localstack", "http");
        _emulatorRegistration = EmulatorEgressGuard.Allow(endpoint);
        LocalStackEndpoint = endpoint.ToString();

        // Extract CloudFormation outputs
        _stackOutputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(
            resourceNotificationService,
            "custom",
            cts.Token);
    }

    public async ValueTask DisposeAsync()
    {
        _emulatorRegistration?.Dispose();
        if (_builder is not null)
        {
            await _builder.DisposeAsync();
        }
    }
}
