namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>What the default AWS SDK chain resolves, without any secret.</summary>
internal sealed record IdentityReport(string AccessKeyId, bool HasSessionToken, string? Region, string? ServiceUrl);
