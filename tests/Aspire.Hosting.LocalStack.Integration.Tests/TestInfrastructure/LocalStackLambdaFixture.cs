namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Lambda sample on LocalStack.</summary>
public sealed class LocalStackLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.LocalStackName)
{
    public string LocalStackEndpoint => EmulatorEndpoint;
}
