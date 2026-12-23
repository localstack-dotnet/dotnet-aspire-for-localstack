namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Lambda sample on LocalStack.</summary>
public sealed class LocalStackLambdaFixture()
    : CdkPlaygroundFixture(typeof(Projects.LocalStack_Lambda_AppHost), ProbeScenario.LocalStackName, RegionEndpoint.USEast1, "lambda")
{
    private LambdaWrappers? _wrappers;

    public string LocalStackEndpoint => ProbeScenario.GetEmulatorEndpoint(App).ToString();

    /// <summary>
    /// Creates an HTTP client for the API Gateway emulator.
    /// </summary>
    public HttpClient CreateApiGatewayClient() => App.CreateHttpClient("APIGatewayEmulator", "http");

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        // The Lambda executables use the generated projects until resource cleanup.
        _wrappers?.Delete();
    }

    protected override void OnAppHostCreated(IDistributedApplicationTestingBuilder builder) =>
        _wrappers = new LambdaWrappers(builder.Resources, Path.GetTempPath());
}
