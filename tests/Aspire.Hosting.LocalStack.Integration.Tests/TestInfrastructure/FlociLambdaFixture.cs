namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Lambda sample on Floci. One setting of the sample selects the emulator.</summary>
public sealed class FlociLambdaFixture() : LambdaPlaygroundFixture(ProbeScenario.FlociName);
