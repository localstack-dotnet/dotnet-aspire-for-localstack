namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The identity and region that the emulator of a shared scenario gives to every workload.</summary>
internal sealed record ScenarioEmulator(string AccessKeyId, string Region);
