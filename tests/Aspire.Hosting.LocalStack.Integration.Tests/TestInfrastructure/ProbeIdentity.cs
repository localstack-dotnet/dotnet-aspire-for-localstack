namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>What the probe's default AWS SDK chain resolved.</summary>
internal sealed record ProbeIdentity(string AccessKeyId, bool HasSessionToken, string? Region, string? ServiceUrl);
