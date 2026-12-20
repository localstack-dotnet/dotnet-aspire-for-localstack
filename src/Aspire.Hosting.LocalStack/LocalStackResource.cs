// ReSharper disable CheckNamespace

using System.Collections.Immutable;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Aws;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.LocalStack;
using Microsoft.Extensions.Diagnostics.HealthChecks;

#pragma warning disable IDE0130
namespace Aspire.Hosting.ApplicationModel;
#pragma warning restore IDE0130

/// <summary>
/// A resource that represents a LocalStack container. It is an endpoint resource: workloads reach it through its
/// endpoints, not through a connection string.
/// </summary>
[AspireExport(ExposeProperties = true)]
public sealed class LocalStackResource : ContainerResource, IAwsEmulatorBackend, IResourceWithCustomWithReference<LocalStackResource>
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

    internal LocalStackResource(string name, LocalStackHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        _configuredRegion = options.Region;
        _accessKeyId = options.AccessKeyId;
        _secretAccessKey = options.SecretAccessKey;
        _sessionToken = options.SessionToken;
        _connectionStyle = options.ConnectionStyle;
    }

    /// <summary>Gets whether this resource is enabled and added to the application model.</summary>
    public bool IsEnabled { get; }

    internal AwsEmulatorIdentity Identity => new(
        _configuredRegion ?? Annotations.OfType<AwsSdkConfigReferenceAnnotation>().LastOrDefault()?.Config.Region?.SystemName
            ?? AwsEmulatorIdentity.DefaultRegion,
        _accessKeyId, _secretAccessKey, _sessionToken);

    bool IAwsEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAwsEmulatorBackend.Edge => PrimaryEndpoint;

    AwsEmulatorIdentity IAwsEmulatorBackend.Identity => Identity;

    AwsConnectionStyle? IAwsEmulatorBackend.ConnectionStyle => _connectionStyle;

    string IAwsEmulatorBackend.BackendDisplayName => "LocalStack";

    string IAwsEmulatorBackend.EnabledConfigurationKey => LocalStackConfigurationKeys.Enabled;

    void IAwsEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
        LocalStackActivation.ValidateBeforeStart(this, builder, startEvent);

    internal IResourceBuilder<ParameterResource>? ActivationParameter { get; set; }

    internal bool ActivationSelected { get; set; }

    internal string? PreparedImageReference { get; set; }

    internal bool ActivationCallbackAdded { get; set; }

    private int _activationOverrideWarned;

    internal bool TryClaimActivationOverrideWarning() => Interlocked.Exchange(ref _activationOverrideWarned, 1) == 0;

    internal void ResetActivationOverrideWarning() => Volatile.Write(ref _activationOverrideWarned, 0);

    internal ImmutableArray<string> EagerServices { get; private set; } = [];

    internal HealthCheckRegistration? HealthCheckRegistration { get; set; }

    internal void SetEagerServices(ImmutableArray<string> services)
    {
        EagerServices = services;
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
        string? name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);

        if (source is not IResourceBuilder<LocalStackResource> localStackSource)
        {
            return null;
        }

        if (connectionName is not null)
        {
            throw new InvalidOperationException("Reference names are not supported for LocalStack resources.");
        }

        if (optional)
        {
            throw new InvalidOperationException("Optional references are not supported for LocalStack resources.");
        }

        if (name is not null)
        {
            throw new InvalidOperationException("Named service references are not supported for LocalStack resources.");
        }

        if (builder.Resource is not IResourceWithWaitSupport waitTarget)
        {
            throw new InvalidOperationException(
                $"The resource '{builder.Resource.Name}' cannot reference LocalStack because it does not support waiting for dependencies.");
        }

        if (localStackSource.Resource.IsEnabled)
        {
            var waitBuilder = builder as IResourceBuilder<IResourceWithWaitSupport>
                ?? builder.ApplicationBuilder.CreateResourceBuilder(waitTarget);
            CloudEmulatorReference.Add(waitBuilder, localStackSource.Resource);
        }

        return builder;
    }
}
