namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>An AppHost that is not built yet, with the backend that the scenario runs on.</summary>
internal sealed record BackendScenario(IDistributedApplicationTestingBuilder Builder, ScenarioEmulator Emulator);
