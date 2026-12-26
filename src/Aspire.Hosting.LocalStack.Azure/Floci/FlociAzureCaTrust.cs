using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Manages caller-scoped TLS trust for Floci Azure's per-run self-signed certificate authority
/// without modifying system trust stores or bypassing certificate validation.
/// </summary>
internal static class FlociAzureCaTrust
{
    internal static async Task<string> FetchCaCertificatePemAsync(int allocatedHostPort, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var uri = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{allocatedHostPort}{FlociAzureConfigurationKeys.TlsCertificatePath}"));
        using var response = await client.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var pem = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var parsed = X509Certificate2.CreateFromPem(pem);

        if (string.IsNullOrWhiteSpace(parsed.Subject))
        {
            throw new InvalidOperationException("Floci Azure returned an empty CA certificate.");
        }

        return pem;
    }

    /// <summary>
    /// Creates an <see cref="HttpMessageHandler"/> whose TLS chain policy trusts only the supplied
    /// Floci Azure CA certificate using .NET's native <see cref="X509ChainTrustMode.CustomRootTrust"/>
    /// (hostname verification and certificate validation stay fully enabled).
    /// </summary>
    internal static HttpMessageHandler CreateScopedTlsHandler(string caCertificatePem)
    {
        var customRoot = X509Certificate2.CreateFromPem(caCertificatePem);
        try
        {
            return new ScopedTlsHandler(customRoot);
        }
        catch
        {
            customRoot.Dispose();
            throw;
        }
    }

    private sealed class ScopedTlsHandler : DelegatingHandler
    {
        private readonly X509Certificate2 _customRoot;
        private readonly SocketsHttpHandler _inner;

        internal ScopedTlsHandler(X509Certificate2 customRoot)
        {
            _customRoot = customRoot;
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
            };
            policy.CustomTrustStore.Add(customRoot);

            _inner = new SocketsHttpHandler
            {
                // LocalArmDelegatingHandler checks each redirect. It would not see one that is followed here.
                AllowAutoRedirect = false,
                SslOptions = new SslClientAuthenticationOptions
                {
                    CertificateChainPolicy = policy,
                },
            };
            InnerHandler = _inner;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (disposing)
            {
                _inner.Dispose();
                _customRoot.Dispose();
            }
        }
    }
}
