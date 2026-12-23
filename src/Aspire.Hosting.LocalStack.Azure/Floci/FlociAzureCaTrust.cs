using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Manages caller-scoped TLS trust for Floci Azure's per-run self-signed certificate authority
/// without modifying system trust stores or bypassing certificate validation.
/// </summary>
internal static class FlociAzureCaTrust
{
    private static readonly string[] LinuxSystemCaBundleCandidates =
    [
        "/etc/ssl/certs/ca-certificates.crt",
        "/etc/pki/tls/certs/ca-bundle.crt",
        "/etc/ssl/ca-bundle.pem",
    ];

    internal static async Task<string> FetchCaCertificatePemAsync(int allocatedHostPort, CancellationToken cancellationToken)
    {
        if (allocatedHostPort is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(allocatedHostPort), allocatedHostPort, "A valid local port is required.");
        }

        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var uri = new Uri($"http://127.0.0.1:{allocatedHostPort}{FlociAzureConfigurationKeys.TlsCertificatePath}");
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
        ArgumentException.ThrowIfNullOrWhiteSpace(caCertificatePem);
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

    /// <summary>
    /// Writes the system CA bundle (when available) plus Floci Azure's per-run CA certificate to a new file next to
    /// the final bundle. The caller renames it, so a workload never reads a partly written bundle.
    /// </summary>
    internal static async Task<string> StageScopedCaBundleAsync(
        string directoryPath,
        string caCertificatePem,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(caCertificatePem);

        Directory.CreateDirectory(directoryPath);
        var stagedPath = Path.Combine(directoryPath, Path.GetRandomFileName());

        var systemBundle = LinuxSystemCaBundleCandidates.FirstOrDefault(File.Exists);
        var existingContent = systemBundle is not null
            ? await File.ReadAllTextAsync(systemBundle, cancellationToken).ConfigureAwait(false)
            : string.Empty;

        var combined = string.IsNullOrEmpty(existingContent)
            ? caCertificatePem
            : $"{existingContent.TrimEnd()}{Environment.NewLine}{caCertificatePem.TrimStart()}";

        await File.WriteAllTextAsync(stagedPath, combined, cancellationToken).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
        {
            // Mode 0644 so non-root workload containers can read the public CA bundle.
            File.SetUnixFileMode(
                stagedPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        return stagedPath;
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
