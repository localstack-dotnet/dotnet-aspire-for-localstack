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

    private EndpointReference? _primaryEndpoint;

    internal FlociAzureResource(string name, FlociAzureHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        ManagedIdentityHeaderSecret = $"floci-az-msi-{name}";
    }

    /// <summary>
    /// Gets whether this emulator resource is enabled.
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Gets the primary endpoint for the Floci Azure gateway port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    internal string ManagedIdentityHeaderSecret { get; }

    bool IAzureEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAzureEmulatorBackend.ArmEndpoint => PrimaryEndpoint;

    string IAzureEmulatorBackend.BackendDisplayName => "Floci Azure";

    string IAzureEmulatorBackend.EnabledConfigurationKey => FlociAzureConfigurationKeys.Enabled;

    void IAzureEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        // Floci Azure requires no vendor activation token.
    }
}
