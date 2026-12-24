// ReSharper disable CheckNamespace

using System.Collections.Immutable;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Floci;
using Aspire.Hosting.LocalStack.Shared;

#pragma warning disable IDE0130
namespace Aspire.Hosting.ApplicationModel;
#pragma warning restore IDE0130

/// <summary>
/// A resource that represents a Floci AWS emulator container. It is an endpoint resource: workloads reach it through its
/// endpoints, not through a connection string.
/// </summary>
[AspireExport(ExposeProperties = true)]
public sealed class FlociAwsResource : ContainerResource, IAwsEmulatorBackend, IResourceWithCustomWithReference<FlociAwsResource>
{
    internal const string PrimaryEndpointName = "http";

    private EndpointReference? _primaryEndpoint;
    private readonly string? _configuredRegion;
    private readonly string _accessKeyId;
    private readonly string _secretAccessKey;
    private readonly string? _sessionToken;
    private readonly AwsConnectionStyle? _connectionStyle;
    private readonly bool _showResources;

    internal FlociAwsResource(string name, FlociAwsHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        _configuredRegion = options.Region;
        _accessKeyId = options.AccessKeyId;
        _secretAccessKey = options.SecretAccessKey;
        _sessionToken = options.SessionToken;
        _connectionStyle = options.ConnectionStyle;
        _showResources = options.ShowResources;
    }

    /// <summary>Gets whether this resource is enabled and added to the application model.</summary>
    public bool IsEnabled { get; }

    internal AwsEmulatorIdentity Identity => AwsEmulatorIdentityBinding.Resolve(
        _configuredRegion, _accessKeyId, _secretAccessKey, _sessionToken, Annotations);

    bool IAwsEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAwsEmulatorBackend.Edge => PrimaryEndpoint;

    AwsEmulatorIdentity IAwsEmulatorBackend.Identity => Identity;

    AwsConnectionStyle? IAwsEmulatorBackend.ConnectionStyle => _connectionStyle;

    bool IEmulatorWithInventory.ShowResources => _showResources;

    Task<ImmutableArray<ServiceInventory>> IAwsEmulatorBackend.ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken) =>
        FlociInventory.ReadAsync(client, Identity, cancellationToken);

    ImmutableArray<QueueMessage> IAwsEmulatorBackend.ReadMessages(string answer) => FlociInventory.ReadMessages(answer);

    string IAwsEmulatorBackend.BackendDisplayName => "Floci";

    string IAwsEmulatorBackend.EnabledConfigurationKey => FlociConfigurationKeys.Enabled;

    void IAwsEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
        FlociServiceRequirements.ValidateBeforeStart(this);

    internal ImmutableArray<AwsEmulatorService> RequiredServices { get; private set; } = [];

    internal ImmutableArray<string> ResolveRequiredServiceKeys() => FlociServiceRequirements.ResolveExternalKeys(this);

    internal void SetRequiredServices(ImmutableArray<AwsEmulatorService> services) => RequiredServices = services;

    /// <summary>
    /// Gets the primary endpoint for the Floci AWS edge port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    static IResourceBuilder<TDestination>? IResourceWithCustomWithReference<FlociAwsResource>.TryWithReference<TDestination>(
        IResourceBuilder<TDestination> builder, IResourceBuilder<IResource> source, string? connectionName, bool optional, string? name) =>
        CloudEmulatorReference.TryWithReference<FlociAwsResource, TDestination>(builder, source, connectionName, optional, name);
}
