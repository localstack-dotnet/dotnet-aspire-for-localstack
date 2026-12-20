using Aspire.Hosting.LocalStack.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge;
using Aspire.Hosting.LocalStack.Azure.LocalStack;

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

    void IAzureEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
        LocalStackAzureActivation.ValidateBeforeStart(this, builder, startEvent);

    internal IResourceBuilder<ParameterResource>? ActivationParameter { get; set; }

    internal bool ActivationSelected { get; set; }

    internal string? PreparedImageReference { get; set; }

    internal bool ActivationCallbackAdded { get; set; }

    internal bool TryClaimActivationOverrideWarning() => Interlocked.Exchange(ref _activationOverrideWarned, 1) == 0;

    internal void ResetActivationOverrideWarning() => Volatile.Write(ref _activationOverrideWarned, 0);
}
