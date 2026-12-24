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
[AspireExport(ExposeProperties = true)]
public sealed class FlociAzureResource : ContainerResource, IAzureEmulatorBackend, IResourceWithCustomWithReference<FlociAzureResource>
{
    internal const string PrimaryEndpointName = "http";
    internal const string ContainerScopedCaMountPath = "/run/aspire-localstack-azure/certs";
    internal const string ContainerScopedCaBundlePath = ContainerScopedCaMountPath + "/floci-azure-ca-bundle.pem";

    private readonly Lock _caSync = new();
    private readonly bool _showResources;
    private EndpointReference? _primaryEndpoint;
    private string? _scopedCaBundleDirectory;
    private string? _cachedCaCertificatePem;
    private int _caGeneration;
    private Task<string>? _caWrite;

    internal FlociAzureResource(string name, FlociAzureHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        _showResources = options.ShowResources;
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

    /// <summary>Gets the name that Aspire gives the container in its network. A developer certificate contains it, and not the bare name.</summary>
    internal string ContainerHostName => $"{Name}.dev.internal";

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

    static IResourceBuilder<TDestination>? IResourceWithCustomWithReference<FlociAzureResource>.TryWithReference<TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name) =>
        AzureCloudEmulatorReference.TryWithReference<FlociAzureResource, TDestination>(builder, source, connectionName, optional, name);

    bool IAzureEmulatorBackend.IsEnabled => IsEnabled;

    bool IAzureEmulatorBackend.ShowResources => _showResources;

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

    Uri IAzureEmulatorBackend.TranslateAdvertisedStorageEndpoint(string advertisedEndpoint, string expectedAccountName)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"Floci Azure endpoint '{PrimaryEndpointName}' must be allocated before translating storage outputs.");
        }

        return AzureEndpointTranslator.TranslateForFloci(advertisedEndpoint, expectedAccountName, PrimaryEndpoint.Port);
    }

    Uri? IAzureEmulatorBackend.TranslateServiceAddress(Uri advertised, string? resourceName) =>
        AzureEndpointTranslator.TranslateFlociService(advertised, resourceName, PrimaryEndpoint.Port);

    HttpRequestMessage IAzureEmulatorBackend.CreateTokenRequest(string audience) => new(HttpMethod.Get, new Uri(string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"https://127.0.0.1:{PrimaryEndpoint.Port}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}?api-version=2019-08-01&resource={Uri.EscapeDataString(audience)}")))
    {
        Headers = { { "X-IDENTITY-HEADER", ManagedIdentityHeaderSecret } },
    };

    internal Task<string> EnsureCaBundleWrittenAsync(CancellationToken cancellationToken)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new InvalidOperationException(
                $"Floci Azure endpoint '{PrimaryEndpointName}' must be allocated before writing the scoped CA bundle.");
        }

        Task<string> writeTask;
        lock (_caSync)
        {
            // A failed or timed-out write is retried by the next caller.
            if (_caWrite is null
                || (_caWrite.IsCompleted && !(_caWrite.IsCompletedSuccessfully && File.Exists(HostScopedCaBundlePath))))
            {
                _caWrite = WriteCaBundleAsync(HostScopedCaBundlePath, PrimaryEndpoint.Port, _caGeneration);
            }

            writeTask = _caWrite;
        }

        return writeTask.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Makes the next caller fetch the CA again. A write that is still running for the previous container is discarded.
    /// </summary>
    internal void ForgetCaBundle()
    {
        lock (_caSync)
        {
            _caGeneration++;
            _caWrite = null;
            _cachedCaCertificatePem = null;
        }
    }

    internal void CleanupScopedCaBundleDirectory()
    {
        string? directory;
        lock (_caSync)
        {
            ForgetCaBundle();
            directory = _scopedCaBundleDirectory;
            _scopedCaBundleDirectory = null;
        }

        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Takes no caller's token, because every workload that starts now waits for this one write. The fetch has a timeout.
    /// </summary>
    private async Task<string> WriteCaBundleAsync(string bundlePath, int port, int generation)
    {
        var pem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port, CancellationToken.None).ConfigureAwait(false);
        var stagedPath = await FlociAzureCaTrust.StageScopedCaBundleAsync(
            Path.GetDirectoryName(bundlePath)!, pem, CancellationToken.None).ConfigureAwait(false);

        lock (_caSync)
        {
            if (generation != _caGeneration)
            {
                File.Delete(stagedPath);
                throw new InvalidOperationException($"Floci Azure '{Name}' stopped or restarted while its CA certificate was being written.");
            }

            File.Move(stagedPath, bundlePath, overwrite: true);

            // The replaced certificates are not disposed: Aspire may still be reading them for a workload that is starting.
            CertificateAuthorityCollection.Certificates.Clear();
            CertificateAuthorityCollection.Certificates.Add(X509Certificate2.CreateFromPem(pem));
            _cachedCaCertificatePem = pem;
        }

        return bundlePath;
    }

    private static async Task WaitForHttpsReadyAsync(int allocatedHostPort, string caPem, CancellationToken cancellationToken)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var healthUri = new Uri(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/_floci/health"));
        var started = TimeProvider.System.GetTimestamp();
        Exception? lastFailure = null;

        while (TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromSeconds(30))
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
