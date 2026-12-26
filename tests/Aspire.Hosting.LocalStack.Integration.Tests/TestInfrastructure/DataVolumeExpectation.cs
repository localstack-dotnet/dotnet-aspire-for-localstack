namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal sealed record DataVolumeExpectation(string MountTarget, string EnvironmentKey, string EnvironmentValue);
