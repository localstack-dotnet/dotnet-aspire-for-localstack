namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Starts a sample AppHost that deploys the CDK stack <c>custom</c>, once for all tests that use the same emulator.
/// </summary>
public abstract class CdkPlaygroundFixture(Type appHost, string emulatorName, RegionEndpoint region, string scenarioGroup)
    : IAsyncInitializer, IAsyncDisposable
{
    private DistributedApplication? _app;
    private IDisposable? _emulatorRegistration;
    private IDistributedApplicationTestingBuilder? _builder;
    private CloudFormationStackOutputs? _stackOutputs;

    public DistributedApplication App => _app ?? throw new InvalidOperationException("App not initialized");

    public string EmulatorEndpoint => ProbeScenario.GetEmulatorEndpoint(App).ToString();

    /// <summary>
    /// AWS region used by the AppHost and by the assertion clients.
    /// </summary>
    public string RegionName { get; } = region.SystemName;

    public CloudFormationStackOutputs StackOutputs => _stackOutputs ?? throw new InvalidOperationException("Stack outputs not initialized");

    public async Task InitializeAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cts.Token);
        _builder = await DistributedApplicationTestingBuilder.CreateAsync(appHost, [.. runtime.CreateSampleArguments(emulatorName), .. SampleArguments], cts.Token);
        OnAppHostCreated(_builder);

        // Configure logging to capture Aspire app logs
        _builder.Services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Information)
                .AddFilter("Aspire.Hosting.Dcp", LogLevel.Warning);
        });

        _app = await _builder.BuildAsync(cts.Token);
        await ProbeScenario.StartAndRecordImageAsync(_app, scenarioGroup, cts.Token);

        await _app.ResourceNotifications.WaitForResourceHealthyAsync(emulatorName, cts.Token);
        await _app.ResourceNotifications.WaitForResourceAsync("custom", KnownResourceStates.Running, cts.Token);
        await _app.ResourceNotifications.WaitForResourceAsync("CDKBootstrap", KnownResourceStates.Running, cts.Token);

        // The emulator is an endpoint resource; tests reach it through its host endpoint.
        _emulatorRegistration = EmulatorEgressGuard.Allow(ProbeScenario.GetEmulatorEndpoint(_app));
        _stackOutputs = await LocalStackTestHelpers.WaitForStackOutputsAsync(_app.ResourceNotifications, "custom", cts.Token);
    }

    public virtual async ValueTask DisposeAsync()
    {
        _emulatorRegistration?.Dispose();

        if (_builder is not null)
        {
            await _builder.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>The settings of the sample besides its emulator.</summary>
    protected virtual string[] SampleArguments => [];

    /// <summary>Runs before the AppHost is built.</summary>
    protected virtual void OnAppHostCreated(IDistributedApplicationTestingBuilder builder)
    {
    }
}
