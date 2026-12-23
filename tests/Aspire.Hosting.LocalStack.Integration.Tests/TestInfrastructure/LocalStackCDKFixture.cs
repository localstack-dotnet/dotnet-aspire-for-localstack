namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The CDK sample on LocalStack.</summary>
public sealed class LocalStackCdkFixture() : CdkPlaygroundFixture(ProbeScenario.LocalStackName)
{
    public string LocalStackEndpoint => ProbeScenario.GetEmulatorEndpoint(App).ToString();
}

/// <summary>The CDK sample on Floci. One setting of the sample selects the emulator.</summary>
public sealed class FlociCdkFixture() : CdkPlaygroundFixture(ProbeScenario.FlociName);

/// <summary>
/// Test fixture for CDK provisioning integration tests.
/// Starts the AppHost once and shares it across all tests that use the same emulator.
/// </summary>
public abstract class CdkPlaygroundFixture(string emulatorName) : IAsyncInitializer, IAsyncDisposable
{
    private DistributedApplication? _app;
    private IDisposable? _emulatorRegistration;
    private IDistributedApplicationTestingBuilder? _builder;
    private CloudFormationStackOutputs? _stackOutputs;

    public DistributedApplication App => _app ?? throw new InvalidOperationException("App not initialized");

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
            .CreateAsync<Projects.LocalStack_Provisioning_CDK_AppHost>(runtime.CreateSampleArguments(emulatorName, RegionName), cts.Token);
        _builder = appHost;

        // Configure logging to capture Aspire app logs
        appHost.Services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Information)
                .AddFilter("Aspire.Hosting.Dcp", LogLevel.Warning);
        });

        _app = await appHost.BuildAsync(cts.Token);
        await ProbeScenario.StartAndRecordImageAsync(_app, "cdk", cts.Token);

        var resourceNotificationService = _app.Services.GetRequiredService<ResourceNotificationService>();

        await resourceNotificationService.WaitForResourceHealthyAsync(emulatorName, cts.Token);
        await resourceNotificationService.WaitForResourceAsync("custom", KnownResourceStates.Running, cts.Token);
        await resourceNotificationService.WaitForResourceAsync("CDKBootstrap", KnownResourceStates.Running, cts.Token);

        // The emulator is an endpoint resource; tests reach it through its host endpoint.
        _emulatorRegistration = EmulatorEgressGuard.Allow(ProbeScenario.GetEmulatorEndpoint(_app));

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

        GC.SuppressFinalize(this);
    }
}
