using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.Floci;

#pragma warning disable IDE0130
namespace Aspire.Hosting.ApplicationModel;
#pragma warning restore IDE0130

/// <summary>
/// A resource that represents a Floci Azure container. It is an endpoint resource: workloads reach
/// adopted Azure resources through their typed references rather than an emulator connection string.
/// </summary>
public sealed class FlociAzureResource : ContainerResource, IAzureEmulatorBackend
{
    internal const string PrimaryEndpointName = "http";
    internal const string ContainerScopedCaMountPath = "/run/aspire-localstack-azure/certs";
    internal const string ContainerScopedCaBundlePath = ContainerScopedCaMountPath + "/floci-azure-ca-bundle.pem";

    private readonly Lock _caSync = new();
    private EndpointReference? _primaryEndpoint;
    private string? _scopedCaBundleDirectory;
    private string? _cachedCaCertificatePem;
    private int _writtenForHostPort;
    private Task<string>? _inFlightCaWrite;

    internal FlociAzureResource(string name, FlociAzureHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        ManagedIdentityHeaderSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        CertificateAuthorityCollection = new CertificateAuthorityCollection($"{name}-ca");
    }

    /// <summary>
    /// Gets whether this emulator resource is enabled.
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Gets the primary endpoint for the Floci Azure gateway port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    /// <summary>
    /// Gets the per-run, per-resource random Managed Identity header secret. This package never logs it;
    /// like every Aspire resource environment secret, it is included in the participating resources'
    /// environment snapshot delivered to the dashboard, where environment values are masked by default.
    /// </summary>
    internal string ManagedIdentityHeaderSecret { get; }

    internal CertificateAuthorityCollection CertificateAuthorityCollection { get; }

    internal bool CaReadySubscribed { get; set; }

    internal string ScopedCaBundleDirectory
    {
        get
        {
            lock (_caSync)
            {
                return _scopedCaBundleDirectory ??= CreateScopedCaBundleDirectory(Name);
            }
        }
    }

    internal string HostScopedCaBundlePath => Path.Combine(ScopedCaBundleDirectory, "floci-azure-ca-bundle.pem");

    internal string? CachedCaCertificatePem
    {
        get
        {
            lock (_caSync)
            {
                return _cachedCaCertificatePem;
            }
        }
    }

    bool IAzureEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAzureEmulatorBackend.ArmEndpoint => PrimaryEndpoint;

    string IAzureEmulatorBackend.BackendDisplayName => "Floci Azure";

    string IAzureEmulatorBackend.EnabledConfigurationKey => FlociAzureConfigurationKeys.Enabled;

    string IAzureEmulatorBackend.DefaultSubscriptionId => "00000000-0000-0000-0000-000000000001";

    string IAzureEmulatorBackend.DefaultTenantId => "00000000-0000-0000-0000-000000000002";

    string IAzureEmulatorBackend.DefaultLocation => "eastus";

    string IAzureEmulatorBackend.ArmAudience => "https://127.0.0.1";

    void IAzureEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        // Floci Azure requires no vendor activation token.
    }

    Uri IAzureEmulatorBackend.GetLocalArmEndpoint()
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"Floci Azure endpoint '{PrimaryEndpointName}' must be allocated before ARM provisioning begins.");
        }

        return new Uri(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://127.0.0.1:{PrimaryEndpoint.Port}"));
    }

    async Task IAzureEmulatorBackend.EnsureArmReadyAsync(CancellationToken cancellationToken)
    {
        await EnsureCaBundleWrittenAsync(cancellationToken).ConfigureAwait(false);
        var caPem = CachedCaCertificatePem
            ?? throw new DistributedApplicationException($"Floci Azure '{Name}' CA certificate was not loaded.");
        await WaitForHttpsReadyAsync(PrimaryEndpoint.Port, caPem, cancellationToken).ConfigureAwait(false);
    }

    HttpMessageHandler IAzureEmulatorBackend.CreateLocalArmTransportHandler()
    {
        var caPem = CachedCaCertificatePem
            ?? throw new DistributedApplicationException($"Floci Azure '{Name}' CA certificate must be fetched before creating the ARM transport.");
        return FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
    }

    AzureResolvedEndpoint IAzureEmulatorBackend.TranslateAdvertisedStorageEndpoint(
        string advertisedEndpoint,
        string expectedAccountName,
        AzureEndpointView view)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"Floci Azure endpoint '{PrimaryEndpointName}' must be allocated before translating storage outputs.");
        }

        return AzureEndpointTranslator.TranslateForFloci(
            advertisedEndpoint,
            expectedAccountName,
            Name,
            PrimaryEndpoint.Port,
            FlociAzureContainerImageTags.DefaultContainerPort,
            view,
            useHttps: true);
    }

    Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck IAzureEmulatorBackend.CreateAdoptedStorageChildHealthCheck(IResource childResource) =>
        new FlociStorageChildHealthCheck(this, childResource);

    internal Task<string> EnsureCaBundleWrittenAsync(CancellationToken cancellationToken)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new InvalidOperationException(
                $"Floci Azure endpoint '{PrimaryEndpointName}' must be allocated before writing the scoped CA bundle.");
        }

        var port = PrimaryEndpoint.Port;
        var directory = ScopedCaBundleDirectory;
        var expectedPath = Path.Combine(directory, "floci-azure-ca-bundle.pem");

        Task<string> writeTask;
        lock (_caSync)
        {
            if (_writtenForHostPort == port && File.Exists(expectedPath) && CertificateAuthorityCollection.Certificates.Count > 0)
            {
                return Task.FromResult(expectedPath);
            }

            if (_inFlightCaWrite is null || _inFlightCaWrite.IsCompleted || _writtenForHostPort != port)
            {
                _inFlightCaWrite = WriteBundleForPortAsync(directory, port, cancellationToken);
            }

            writeTask = _inFlightCaWrite;
        }

        return writeTask.WaitAsync(cancellationToken);
    }

    internal void CleanupScopedCaBundleDirectory()
    {
        string? directory;
        X509Certificate2[] certificatesToDispose;
        lock (_caSync)
        {
            directory = _scopedCaBundleDirectory;
            _scopedCaBundleDirectory = null;
            _cachedCaCertificatePem = null;
            _writtenForHostPort = 0;
            _inFlightCaWrite = null;
            certificatesToDispose = [.. CertificateAuthorityCollection.Certificates];
            CertificateAuthorityCollection.Certificates.Clear();
        }

        foreach (var cert in certificatesToDispose)
        {
            cert.Dispose();
        }

        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private async Task<string> WriteBundleForPortAsync(string directory, int port, CancellationToken cancellationToken)
    {
        var pem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port, cancellationToken).ConfigureAwait(false);
        var bundlePath = await FlociAzureCaTrust.WriteScopedCaBundleAsync(directory, pem, cancellationToken).ConfigureAwait(false);
        var parsedCert = X509Certificate2.CreateFromPem(pem);
        X509Certificate2[] previousCerts;
        lock (_caSync)
        {
            previousCerts = [.. CertificateAuthorityCollection.Certificates];
            CertificateAuthorityCollection.Certificates.Clear();
            CertificateAuthorityCollection.Certificates.Add(parsedCert);
            _cachedCaCertificatePem = pem;
            _writtenForHostPort = port;
        }

        foreach (var previous in previousCerts)
        {
            previous.Dispose();
        }

        return bundlePath;
    }

    private static async Task WaitForHttpsReadyAsync(int allocatedHostPort, string caPem, CancellationToken cancellationToken)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var healthUri = new Uri(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/_floci/health"));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        Exception? lastFailure = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var response = await client.GetAsync(healthUri, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException ex)
            {
                lastFailure = ex;
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastFailure = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
        }

        var timeoutMessage = $"Floci Azure HTTPS endpoint on 127.0.0.1:{allocatedHostPort} did not become ready within 30 seconds.";
        throw lastFailure is not null
            ? new DistributedApplicationException(timeoutMessage, lastFailure)
            : new DistributedApplicationException(timeoutMessage);
    }

    private static string CreateScopedCaBundleDirectory(string resourceName)
    {
        var safePrefix = string.Concat(resourceName.Where(char.IsAsciiLetterOrDigit));
        var directory = Directory.CreateTempSubdirectory($"floci-az-ca-{safePrefix}-").FullName;
        if (!OperatingSystem.IsWindows())
        {
            // Mode 0755 so non-root workload containers can traverse the read-only bind mount to read the public CA PEM.
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        return directory;
    }
}
