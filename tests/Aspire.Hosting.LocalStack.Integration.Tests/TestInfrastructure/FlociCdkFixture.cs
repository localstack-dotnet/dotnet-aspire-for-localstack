namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The CDK provisioning sample on Floci. One setting of the sample selects the emulator.</summary>
public sealed class FlociCdkFixture()
    : CdkPlaygroundFixture(typeof(Projects.LocalStack_Provisioning_CDK_AppHost), ProbeScenario.FlociName, RegionEndpoint.USWest2, "cdk");
