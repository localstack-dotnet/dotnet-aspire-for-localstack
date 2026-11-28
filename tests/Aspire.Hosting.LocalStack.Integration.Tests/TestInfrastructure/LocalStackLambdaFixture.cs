namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Test fixture for LocalStack Lambda integration tests.
/// Starts the AppHost once and shares it across all tests in the class.
/// </summary>
public sealed class LocalStackLambdaFixture : IAsyncInitializer, IAsyncDisposable
{
    private DistributedApplication? _app;
    private IDistributedApplicationTestingBuilder? _builder;
    private CloudFormationStackOutputs? _stackOutputs;
    private LambdaWrappers? _wrappers;

    public DistributedApplication App => _app ?? throw new InvalidOperationException("App not initialized");

    public string LocalStackConnectionString { get; private set; } = string.Empty;

    /// <summary>
    /// AWS region extracted from the LocalStack resource configuration.
    /// </summary>
    public string RegionName { get; private set; } = string.Empty;

    public CloudFormationStackOutputs StackOutputs =>
        _stackOutputs ?? throw new InvalidOperationException("Stack outputs not initialized");

    /// <summary>
    /// Creates an HTTP client for the API Gateway emulator.
    /// </summary>
    public HttpClient CreateApiGatewayClient() => App.CreateHttpClient("APIGatewayEmulator", "http");

    public async Task InitializeAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cts.Token);

        var appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.LocalStack_Lambda_AppHost>(runtime.CreateAppHostArguments(), cts.Token);
        _builder = appHost;
        _wrappers = new LambdaWrappers(appHost.Resources, Path.GetTempPath());
        await runtime.WriteImageReceiptAsync(appHost.Resources.Single(resource => resource.Name == "localstack"),
            "lambda", runtime.OutputDirectory, cts.Token);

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

        // Get LocalStack connection string and region
        LocalStackConnectionString = await _app.GetConnectionStringAsync("localstack", cancellationToken: cts.Token)
                                     ?? throw new InvalidOperationException("LocalStack connection string is null");
        RegionName = RegionEndpoint.USEast1.SystemName;

        // Extract CloudFormation outputs
        _stackOutputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(
            resourceNotificationService,
            "custom",
            cts.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_builder is not null)
        {
            await _builder.DisposeAsync();
        }

        // The Lambda executables use the generated projects until resource cleanup.
        _wrappers?.Delete();
    }
}
