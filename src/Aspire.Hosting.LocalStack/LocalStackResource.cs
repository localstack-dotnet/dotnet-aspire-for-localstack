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

public interface ILocalStackResource : IResourceWithWaitSupport, IResourceWithConnectionString, IResourceWithEnvironment
{
}

/// <summary>
/// A resource that represents a LocalStack container.
/// </summary>
public sealed class LocalStackResource : ContainerResource, ILocalStackResource, ILocalStackIdentityProvider, IAwsEmulatorBackend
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

    internal LocalStackResource(string name, LocalStackHostingOptions options)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsEnabled = options.Enabled;
        _configuredRegion = options.Region;
        _accessKeyId = options.AccessKeyId;
        _secretAccessKey = options.SecretAccessKey;
        _sessionToken = options.SessionToken;
    }

    /// <summary>Gets whether this resource is enabled and added to the application model.</summary>
    public bool IsEnabled { get; }

    internal AwsEmulatorIdentity Identity => new(
        _configuredRegion ?? Annotations.OfType<AwsSdkConfigReferenceAnnotation>().LastOrDefault()?.Config.Region?.SystemName
            ?? AwsEmulatorIdentity.DefaultRegion,
        _accessKeyId, _secretAccessKey, _sessionToken);

    AwsEmulatorIdentity ILocalStackIdentityProvider.Identity => Identity;

    bool IAwsEmulatorBackend.IsEnabled => IsEnabled;

    EndpointReference IAwsEmulatorBackend.Edge => PrimaryEndpoint;

    AwsEmulatorIdentity IAwsEmulatorBackend.Identity => Identity;

    string IAwsEmulatorBackend.BackendDisplayName => "LocalStack";

    string IAwsEmulatorBackend.EnabledConfigurationKey => LocalStackConfigurationKeys.Enabled;

    void IAwsEmulatorBackend.ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent) =>
        LocalStackActivation.ValidateBeforeStart(this, builder, startEvent);

    internal IResourceBuilder<ParameterResource>? ActivationParameter { get; set; }

    internal bool ActivationSelected { get; set; }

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

    /// <summary>
    /// Gets the connection string expression for the LocalStack resource.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression => ReferenceExpression.Create(
        $"{Uri.UriSchemeHttp}://{PrimaryEndpoint.Property(EndpointProperty.Host)}:{PrimaryEndpoint.Property(EndpointProperty.Port)}");

}
