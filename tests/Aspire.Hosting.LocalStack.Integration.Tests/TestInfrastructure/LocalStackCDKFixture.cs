namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The CDK provisioning sample on LocalStack.</summary>
public sealed class LocalStackCdkFixture()
    : CdkPlaygroundFixture(typeof(Projects.LocalStack_Provisioning_CDK_AppHost), ProbeScenario.LocalStackName, RegionEndpoint.USWest2, "cdk")
{
    public string LocalStackEndpoint => EmulatorEndpoint;
}
