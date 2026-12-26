namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

internal sealed record CapturedTlsConnection(string TargetPeer, string? TlsServerName);
