namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Lambda sample on LocalStack.</summary>
public sealed class LocalStackLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.LocalStackName)
{
    public string LocalStackEndpoint => EmulatorEndpoint;
}

/// <summary>The Lambda sample on Floci. One setting of the sample selects the emulator.</summary>
public sealed class FlociLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.FlociName);

/// <summary>Starts the Lambda sample once for all tests that use the same emulator.</summary>
public abstract class LambdaPlaygroundFixture(string emulatorName)
    : CdkPlaygroundFixture(typeof(Projects.LocalStack_Lambda_AppHost), emulatorName, RegionEndpoint.USWest2, "lambda")
{
    private LambdaWrappers? _wrappers;

    /// <summary>
    /// Creates an HTTP client for the API Gateway emulator.
    /// </summary>
    public HttpClient CreateApiGatewayClient() => App.CreateHttpClient("APIGatewayEmulator", "http");

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        // The Lambda executables use the generated projects until resource cleanup.
        _wrappers?.Delete();
        GC.SuppressFinalize(this);
    }

    protected override void OnAppHostCreated(IDistributedApplicationTestingBuilder builder) =>
        _wrappers = new LambdaWrappers(builder.Resources, Path.GetTempPath());
}
