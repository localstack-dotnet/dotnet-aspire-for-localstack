using Amazon.Runtime;
using Amazon.Runtime.Endpoints;

namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>
/// Decides, before a request is sent, whether a service client provably reaches the emulator endpoint that the scenario
/// named. A client that cannot be shown to reach it may reach the real cloud, so the probe sends nothing then.
/// </summary>
internal static class EmulatorEndpointGuard
{
    /// <summary>
    /// Parses the emulator endpoint that a scenario names. Returns null when none is given or it is not an absolute HTTP
    /// or HTTPS URL, because then there is nothing to compare a client with.
    /// </summary>
    internal static Uri? ExpectedEmulator(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var emulator) && (emulator.Scheme == Uri.UriSchemeHttp || emulator.Scheme == Uri.UriSchemeHttps)
            ? emulator
            : null;

    /// <summary>
    /// Returns why a request from this client cannot be shown to reach the emulator, or null when it provably does.
    /// </summary>
    /// <remarks>
    /// The endpoint comes from the scenario, which reads it from the AppHost, so the settings under test never vouch for
    /// themselves. The first hop must be the emulator: the destination itself, or the proxy that carries it.
    /// In LocalStack.Client's proxy mode, the SDK uses the regional AWS host unless a standard endpoint sets the
    /// destination. The proxy must carry the request to the emulator in either case. A configured <c>ServiceURL</c>
    /// must also name the emulator because the destination and proxy can differ. LocalStack.Client's service-URL
    /// mode sets both explicitly. Read the configuration only from a client that already
    /// exists: reading <c>ServiceURL</c> from a fresh configuration drops the endpoint the client constructor would have
    /// kept.
    /// </remarks>
    internal static string? FindProblem(IClientConfig config, ServiceOperationEndpointParameters operation, Uri? emulator)
    {
        if (emulator is null)
        {
            return "No emulator endpoint was named, so there is nothing to compare the client with.";
        }

        if (config.HttpClientFactory is not null)
        {
            return "A custom HttpClientFactory decides where requests go, so where they go cannot be shown.";
        }

        var destination = new Uri(config.DetermineServiceOperationEndpoint(operation).URL);
        var proxy = config.GetWebProxy();
        Uri firstHop;

        if (proxy is null)
        {
            firstHop = destination;
        }
        else if (proxy.IsBypassed(destination))
        {
            return $"The proxy is bypassed for {destination.Host}, so the request would not pass through it.";
        }
        else
        {
            firstHop = proxy.GetProxy(destination) ?? destination;
        }

        if (!SameHostAndPort(firstHop, emulator))
        {
            return $"The request would first go to {firstHop.Host}:{firstHop.Port}, not to the emulator at {emulator.Host}:{emulator.Port}.";
        }

        var serviceUrl = config.ServiceURL;

        if (!string.IsNullOrEmpty(serviceUrl) && !SameHostAndPort(new Uri(serviceUrl), emulator))
        {
            var configured = new Uri(serviceUrl);
            return $"The client's ServiceURL names {configured.Host}:{configured.Port}, not the emulator at {emulator.Host}:{emulator.Port}.";
        }

        return null;
    }

    private static bool SameHostAndPort(Uri left, Uri right) =>
        string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port;
}
