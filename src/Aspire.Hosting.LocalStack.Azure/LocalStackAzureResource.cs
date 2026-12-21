using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.LocalStack;
using Microsoft.Extensions.Diagnostics.HealthChecks;

#pragma warning disable IDE0130
namespace Aspire.Hosting.ApplicationModel;
#pragma warning restore IDE0130

/// <summary>
/// A resource that represents a LocalStack Azure container. It is an endpoint resource: workloads reach
/// adopted Azure resources through their typed references rather than an emulator connection string.
/// </summary>
public sealed class LocalStackAzureResource : ContainerResource, IAzureEmulatorBackend
{
    internal const string PrimaryEndpointName = "http";

    private EndpointReference? _primaryEndpoint;
    private int _activationOverrideWarned;

    internal LocalStackAzureResource(string name, LocalStackAzureHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
    }

    /// <summary>
    /// Gets whether this emulator resource is enabled.
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Gets the primary endpoint for the LocalStack Azure gateway port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    bool IAzureEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAzureEmulatorBackend.ArmEndpoint => PrimaryEndpoint;

    string IAzureEmulatorBackend.BackendDisplayName => "LocalStack Azure";

    string IAzureEmulatorBackend.EnabledConfigurationKey => LocalStackAzureConfigurationKeys.Enabled;

    string IAzureEmulatorBackend.DefaultSubscriptionId => "00000000-0000-0000-0000-000000000000";

    string IAzureEmulatorBackend.DefaultTenantId => "00000000-0000-0000-0000-000000000000";

    string IAzureEmulatorBackend.DefaultLocation => "eastus";

    string IAzureEmulatorBackend.ArmAudience => "https://azure.localhost.localstack.cloud";

    void IAzureEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
        LocalStackAzureActivation.ValidateBeforeStart(this, builder, startEvent);

    Uri IAzureEmulatorBackend.GetLocalArmEndpoint()
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure endpoint '{PrimaryEndpointName}' must be allocated before ARM provisioning begins.");
        }

        return new Uri(string.Create(CultureInfo.InvariantCulture, $"https://azure.localhost.localstack.cloud:{PrimaryEndpoint.Port}"));
    }

    Task IAzureEmulatorBackend.EnsureArmReadyAsync(CancellationToken cancellationToken)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure endpoint '{PrimaryEndpointName}' must be allocated before ARM provisioning begins.");
        }

        return Task.CompletedTask;
    }

    HttpMessageHandler IAzureEmulatorBackend.CreateLocalArmTransportHandler()
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure endpoint '{PrimaryEndpointName}' must be allocated before creating the ARM transport.");
        }

        var localPort = PrimaryEndpoint.Port;
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, localPort, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }

    AzureResolvedEndpoint IAzureEmulatorBackend.TranslateAdvertisedStorageEndpoint(
        string advertisedEndpoint,
        string expectedAccountName,
        AzureEndpointView view)
    {
        if (!PrimaryEndpoint.IsAllocated)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure endpoint '{PrimaryEndpointName}' must be allocated before translating storage outputs.");
        }

        return AzureEndpointTranslator.TranslateForLocalStack(
            advertisedEndpoint,
            expectedAccountName,
            Name,
            PrimaryEndpoint.Port,
            view);
    }

    IHealthCheck IAzureEmulatorBackend.CreateAdoptedStorageChildHealthCheck(IResource childResource) =>
        new LocalStackAzureUnsupportedHealthCheck(Name, childResource.Name);

    internal IResourceBuilder<ParameterResource>? ActivationParameter { get; set; }

    internal bool ActivationSelected { get; set; }

    internal string? PreparedImageReference { get; set; }

    internal bool ActivationCallbackAdded { get; set; }

    internal bool TryClaimActivationOverrideWarning() => Interlocked.Exchange(ref _activationOverrideWarned, 1) == 0;

    internal void ResetActivationOverrideWarning() => Volatile.Write(ref _activationOverrideWarned, 0);
}
