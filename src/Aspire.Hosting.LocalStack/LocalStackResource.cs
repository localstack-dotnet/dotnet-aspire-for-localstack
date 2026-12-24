// ReSharper disable CheckNamespace

using System.Collections.Immutable;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.Diagnostics.HealthChecks;

#pragma warning disable IDE0130
namespace Aspire.Hosting.ApplicationModel;
#pragma warning restore IDE0130

/// <summary>
/// A resource that represents a LocalStack container. It is an endpoint resource: workloads reach it through its
/// endpoints, not through a connection string.
/// </summary>
[AspireExport(ExposeProperties = true)]
public sealed class LocalStackResource : ContainerResource, IAwsEmulatorBackend, IActivatedLocalStack, IResourceWithCustomWithReference<LocalStackResource>
{
    /// <summary>
    /// The well-known endpoint name for the LocalStack
    /// </summary>
    internal const string PrimaryEndpointName = "http";

    private EndpointReference? _primaryEndpoint;
    private readonly string? _configuredRegion;
    private readonly string _accessKeyId;
    private readonly string _secretAccessKey;
    private readonly string? _sessionToken;
    private readonly AwsConnectionStyle? _connectionStyle;
    private readonly bool _showResources;

    internal LocalStackResource(string name, LocalStackHostingOptions options)
        : base(name)
    {
        IsEnabled = options.Enabled;
        _configuredRegion = options.Region;
        _accessKeyId = options.AccessKeyId;
        _secretAccessKey = options.SecretAccessKey;
        _sessionToken = options.SessionToken;
        _connectionStyle = options.ConnectionStyle;
        _showResources = options.ShowResources;
        Activation = new LocalStackActivation(this, "LocalStack", LocalStackRuntimeCatalog.Production.Current,
            ", pass a secret parameter with WithAuthToken(...), call WithLegacyRuntime(), or switch to the token-free Floci backend with AddFlociForAws()");
    }

    /// <summary>Gets whether this resource is enabled and added to the application model.</summary>
    public bool IsEnabled { get; }

    internal AwsEmulatorIdentity Identity => AwsEmulatorIdentityBinding.Resolve(
        _configuredRegion, _accessKeyId, _secretAccessKey, _sessionToken, Annotations);

    EndpointReference IAwsEmulatorBackend.Edge => PrimaryEndpoint;

    AwsEmulatorIdentity IAwsEmulatorBackend.Identity => Identity;

    AwsConnectionStyle? IAwsEmulatorBackend.ConnectionStyle => _connectionStyle;

    bool IAwsEmulatorBackend.ShowResources => _showResources;

    Task<ImmutableArray<ServiceInventory>> IAwsEmulatorBackend.ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken) =>
        LocalStackInventory.ReadAsync(client, Identity, cancellationToken);

    ImmutableArray<QueueMessage> IAwsEmulatorBackend.ReadMessages(string answer) => LocalStackInventory.ReadMessages(answer);

    string IAwsEmulatorBackend.BackendDisplayName => "LocalStack";

    string IAwsEmulatorBackend.EnabledConfigurationKey => LocalStackConfigurationKeys.Enabled;

    void IAwsEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        _ = ResolveRequiredServiceKeys();
        Activation.ValidateBeforeStart(builder, startEvent);
    }

    internal LocalStackActivation Activation { get; }

    LocalStackActivation IActivatedLocalStack.Activation => Activation;

    internal ImmutableArray<AwsEmulatorService> RequiredServices { get; private set; } = [];

    internal bool EagerServicesCallbackRegistered { get; set; }

    internal HealthCheckRegistration? HealthCheckRegistration { get; set; }

    internal ImmutableArray<string> ResolveEagerLoadingNames() => LocalStackServiceRequirements.Resolve(this).EagerLoadingNames;

    internal ImmutableArray<string> ResolveRequiredServiceKeys() => LocalStackServiceRequirements.Resolve(this).StatusKeys;

    internal void SetRequiredServices(ImmutableArray<AwsEmulatorService> services)
    {
        RequiredServices = services;
        if (HealthCheckRegistration is { } healthCheck)
        {
            healthCheck.Tags.Remove("lazy");
            healthCheck.Tags.Add("eager");
        }
    }

    /// <summary>
    /// Gets the primary endpoint for the LocalStack edge port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    static IResourceBuilder<TDestination>? IResourceWithCustomWithReference<LocalStackResource>.TryWithReference<TDestination>(
        IResourceBuilder<TDestination> builder,
        IResourceBuilder<IResource> source,
        string? connectionName,
        bool optional,
        string? name) =>
        CloudEmulatorReference.TryWithReference<LocalStackResource, TDestination>(builder, source, connectionName, optional, name);
}
