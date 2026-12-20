namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Network perspective of a caller connecting to an Azure cloud emulator.
/// </summary>
internal enum AzureEndpointView
{
    Host = 0,
    Container = 1,
}

/// <summary>
/// Validated logical URI and verified local peer details for an adopted Azure resource endpoint.
/// </summary>
internal sealed record AzureResolvedEndpoint(
    Uri LogicalUri,
    string ExpectedHostHeader,
    string TlsServerName,
    string ActualPeerHost,
    int ActualPeerPort,
    string AccountName,
    string ServiceKind,
    bool RequiresCustomCaTrust,
    bool IsLocallyConfinedWithoutPublicDns);
