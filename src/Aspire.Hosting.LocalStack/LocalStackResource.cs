#pragma warning disable IDE0130
// ReSharper disable CheckNamespace

using Aspire.Hosting.LocalStack.Internal;

namespace Aspire.Hosting.ApplicationModel;

public interface ILocalStackResource : IResourceWithWaitSupport, IResourceWithConnectionString, IResourceWithEnvironment
{
}

internal interface ILocalStackHostingStateProvider
{
    public LocalStackHostingState HostingState { get; }
}

/// <summary>
/// A resource that represents a LocalStack container.
/// </summary>
public sealed class LocalStackResource : ContainerResource, ILocalStackResource, ILocalStackHostingStateProvider
{
    /// <summary>
    /// The well-known endpoint name for the LocalStack
    /// </summary>
    internal const string PrimaryEndpointName = "http";

    private EndpointReference? _primaryEndpoint;

    internal LocalStackResource(string name, LocalStackHostingState hostingState)
        : base(name)
    {
        HostingState = hostingState ?? throw new ArgumentNullException(nameof(hostingState));
    }

    internal LocalStackHostingState HostingState { get; }

    LocalStackHostingState ILocalStackHostingStateProvider.HostingState => HostingState;

    /// <summary>
    /// Gets the primary endpoint for the LocalStack edge port.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    /// <summary>
    /// Gets the connection string expression for the LocalStack resource.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression => ReferenceExpression.Create(
        $"{(HostingState.UseSsl ? "https://" : "http://")}{PrimaryEndpoint.Property(EndpointProperty.Host)}:{PrimaryEndpoint.Property(EndpointProperty.Port)}");

}
