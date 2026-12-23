namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Lambda sample on LocalStack.</summary>
public sealed class LocalStackLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.LocalStackName)
{
    public string LocalStackEndpoint => EmulatorEndpoint;
}

/// <summary>The Lambda sample on Floci. One setting of the sample selects the emulator.</summary>
public sealed class FlociLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.FlociName);

/// <summary>
/// Starts the Lambda sample once for all tests that use the same emulator. .NET 10 runs it the way most users do: in us-east-1
/// with the Lambda test tool that Aspire.Hosting.AWS installs. .NET 11 runs it in another region, which needs a newer tool.
/// The CI runs each framework on a machine of its own, because the tool is installed once per machine.
/// </summary>
public abstract class LambdaPlaygroundFixture(string emulatorName)
    : CdkPlaygroundFixture(typeof(Projects.LocalStack_Lambda_AppHost), emulatorName, SampleRegion, "lambda")
{
#if NET11_0_OR_GREATER
    private static readonly RegionEndpoint SampleRegion = RegionEndpoint.USWest2;
#else
    private static readonly RegionEndpoint SampleRegion = RegionEndpoint.USEast1;
#endif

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

    protected override string[] SampleArguments => [$"Playground:Region={RegionName}"];

    protected override void OnAppHostCreated(IDistributedApplicationTestingBuilder builder)
    {
        _wrappers = new LambdaWrappers(builder.Resources, Path.GetTempPath());

        // The functions send their traces at the end of each call and wait for that. Without a dashboard Aspire gives them an
        // address where nobody listens, which costs seconds per call.
        foreach (var project in builder.Resources.OfType<ProjectResource>())
        {
            builder.CreateResourceBuilder(project).WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", string.Empty);
        }
    }
}
