using Aspire.Hosting.Eventing;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>Allocates the emulator endpoints and evaluates workload environments, without starting DCP.</summary>
internal static class AutoWireTestHost
{
    internal const string HostName = "localhost";
    internal const int HostPort = 45123;
    internal const string ContainerAlias = "localstack-alias";
    internal const int ContainerPort = 4566;

    /// <summary>Allocates the emulator's host and container views and publishes the allocation event, as Aspire does once per run.</summary>
    internal static Task AllocateEndpointsAsync(DistributedApplication app, LocalStackResource emulator) =>
        AllocateEndpointsAsync(app.Services, emulator, HostName, HostPort, CancellationToken.None);

    internal static Task AllocateEndpointsAsync(IServiceProvider services, LocalStackResource emulator, string hostName, int hostPort,
        CancellationToken cancellationToken)
    {
        var endpoint = emulator.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, hostName, hostPort, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
            new AllocatedEndpoint(endpoint, ContainerAlias, ContainerPort, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
        return services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new ResourceEndpointsAllocatedEvent(emulator, services), cancellationToken);
    }

    internal static Task<IReadOnlyDictionary<string, string>> EvaluateAsync(
        IDistributedApplicationBuilder builder, IResource resource, NetworkIdentifier network) =>
        LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(resource, builder.ExecutionContext, resource, network);
}
