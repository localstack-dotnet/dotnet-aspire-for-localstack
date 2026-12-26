using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// A resource that represents a Floci Azure container. It is an endpoint resource: workloads reach
/// adopted Azure resources through their typed references rather than an emulator connection string.
/// </summary>
[AspireExport(ExposeProperties = true)]
public sealed class FlociAzureResource : ContainerResource, IAzureEmulatorBackend, IResourceWithCustomWithReference<FlociAzureResource>
{
    internal const string PrimaryEndpointName = "http";

    private readonly Lock _caSync = new();
    private readonly bool _showResources;
    private int _caGeneration;
    private Task? _caFetch;

    internal FlociAzureResource(string name, FlociAzureHostingOptions options)
        : base(name)
    {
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
    public EndpointReference PrimaryEndpoint => new(this, PrimaryEndpointName); // Aspire keeps the first answer of IsAllocated in the object, also a "no".

    /// <summary>
    /// Gets the per-run, per-resource random Managed Identity header secret. This package never logs it;
    /// like every Aspire resource environment secret, it is included in the participating resources'
    /// environment snapshot delivered to the dashboard, where environment values are masked by default.
    /// </summary>
    internal string ManagedIdentityHeaderSecret { get; }

    internal CertificateAuthorityCollection CertificateAuthorityCollection { get; }

    /// <summary>The clock that ends the wait for HTTPS. A test gives the resource one that it moves.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Gets the name that Aspire gives the container in its network. A developer certificate contains it, and not the bare name.</summary>
    internal string ContainerHostName => $"{Name}.dev.internal";

    internal bool CaReadySubscribed { get; set; }

    internal string? CachedCaCertificatePem
    {
        get
        {
            lock (_caSync)
            {
                return field;
            }
        }

        private set;
    }

    static IResourceBuilder<TDestination>? IResourceWithCustomWithReference<FlociAzureResource>.TryWithReference<TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name) =>
        EmulatorReference.TryWithReference<FlociAzureResource, TDestination>(builder, source, connectionName, optional, name);

    bool ICloudEmulator.ShowResources => _showResources;

    string ICloudEmulator.BackendDisplayName => "Floci Azure";

    string ICloudEmulator.EnabledConfigurationKey => FlociAzureConfigurationKeys.Enabled;

    string IAzureEmulatorBackend.DefaultSubscriptionId => "00000000-0000-0000-0000-000000000001";

    string IAzureEmulatorBackend.DefaultTenantId => "00000000-0000-0000-0000-000000000002";

    string IAzureEmulatorBackend.ArmAudience => "https://127.0.0.1";

    void ICloudEmulator.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        // Floci Azure requires no vendor activation token.
    }

    Uri IAzureEmulatorBackend.GetLocalArmEndpoint() =>
        new(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{PrimaryEndpoint.Port}"));

    async Task IAzureEmulatorBackend.EnsureArmReadyAsync(CancellationToken cancellationToken)
    {
        await EnsureCaCertificateAsync(cancellationToken).ConfigureAwait(false);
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

    Uri IAzureEmulatorBackend.TranslateAdvertisedStorageEndpoint(string advertisedEndpoint, string expectedAccountName) =>
        AzureEndpointTranslator.TranslateForFloci(advertisedEndpoint, expectedAccountName, PrimaryEndpoint.Port);

    Uri? IAzureEmulatorBackend.TranslateServiceAddress(Uri advertised, string? resourceName) =>
        AzureEndpointTranslator.TranslateFlociService(advertised, resourceName, PrimaryEndpoint.Port);

    HttpRequestMessage IAzureEmulatorBackend.CreateTokenRequest(string audience) => new(HttpMethod.Get, new Uri(string.Create(
        CultureInfo.InvariantCulture,
        $"https://127.0.0.1:{PrimaryEndpoint.Port}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}?api-version=2019-08-01&resource={Uri.EscapeDataString(audience)}")))
    {
        Headers = { { "X-IDENTITY-HEADER", ManagedIdentityHeaderSecret } },
    };

    internal Task EnsureCaCertificateAsync(CancellationToken cancellationToken)
    {
        Task fetch;
        lock (_caSync)
        {
            // A failed or timed-out fetch is retried by the next caller.
            if (_caFetch is null or { IsCompleted: true, IsCompletedSuccessfully: false })
            {
                _caFetch = FetchCaCertificateAsync(PrimaryEndpoint.Port, _caGeneration);
            }

            fetch = _caFetch;
        }

        return fetch.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Makes the next caller fetch the CA again. A fetch that is still running for the previous container is discarded.
    /// </summary>
    internal void ForgetCaCertificate()
    {
        lock (_caSync)
        {
            _caGeneration++;
            _caFetch = null;
            CachedCaCertificatePem = null;
        }
    }

    /// <summary>
    /// Takes no caller's token, because every workload that starts now waits for this one fetch. It has a timeout.
    /// </summary>
    private async Task FetchCaCertificateAsync(int port, int generation)
    {
        var pem = await FlociAzureCaTrust.FetchCaCertificatePemAsync(port, CancellationToken.None).ConfigureAwait(false);
        lock (_caSync)
        {
            if (generation != _caGeneration)
            {
                throw new InvalidOperationException($"Floci Azure '{Name}' stopped or restarted while its CA certificate was being fetched.");
            }

            // The replaced certificates are not disposed: Aspire may still be reading them for a workload that is starting.
            CertificateAuthorityCollection.Certificates.Clear();
            CertificateAuthorityCollection.Certificates.Add(X509Certificate2.CreateFromPem(pem));
            CachedCaCertificatePem = pem;
        }
    }

    private async Task WaitForHttpsReadyAsync(int allocatedHostPort, string caPem, CancellationToken cancellationToken)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var healthUri = new Uri(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/_floci/health"));
        var started = Clock.GetTimestamp();
        Exception? lastFailure = null;

        while (Clock.GetElapsedTime(started) < TimeSpan.FromSeconds(30))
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

            await Task.Delay(TimeSpan.FromMilliseconds(200), Clock, cancellationToken).ConfigureAwait(false);
        }

        var timeoutMessage = string.Create(CultureInfo.InvariantCulture, $"Floci Azure HTTPS endpoint on 127.0.0.1:{allocatedHostPort} did not become ready within 30 seconds.");
        throw lastFailure is not null
            ? new DistributedApplicationException(timeoutMessage, lastFailure)
            : new DistributedApplicationException(timeoutMessage);
    }
}
