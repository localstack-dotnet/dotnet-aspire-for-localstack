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

    /// <summary>The variables of a resource. A variable that names an existing file has the content of that file.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>> EvaluateAsync(
        IDistributedApplicationBuilder builder, IResource resource, NetworkIdentifier network, CancellationToken cancellationToken = default)
    {
        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(resource, builder.ExecutionContext, resource, network, cancellationToken);
        Dictionary<string, string> readable = [with(StringComparer.Ordinal)];
        foreach (var (key, value) in variables)
        {
            readable[key] = File.Exists(value) ? await File.ReadAllTextAsync(value, cancellationToken) : value;
        }

        return readable;
    }

    /// <summary>The variables of a program on this machine and of a container.</summary>
    internal static async Task<WorkloadEnvironments> EvaluateBothAsync(IDistributedApplicationBuilder builder, IResource host, IResource container)
    {
        var hostSettings = await EvaluateAsync(builder, host, KnownNetworkIdentifiers.LocalhostNetwork);
        var containerSettings = await EvaluateAsync(builder, container, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        return new WorkloadEnvironments(hostSettings, containerSettings);
    }

    /// <summary>The identity settings of every host process beside an emulator with these values.</summary>
    internal static Dictionary<string, string> HostIdentity(string sessionToken) => new(StringComparer.Ordinal)
    {
        ["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"] = "false",
        ["AWS_ACCESS_KEY_ID"] = "synthetic-id",
        ["AWS_SECRET_ACCESS_KEY"] = "synthetic-key",
        ["AWS_SESSION_TOKEN"] = sessionToken,
        ["AWS_REGION"] = "eu-central-1",
        ["AWS_DEFAULT_REGION"] = "eu-central-1",
        ["AWS__Region"] = "eu-central-1",
        ["AWS_EC2_METADATA_DISABLED"] = "true",
        ["AWS_PROFILE"] = "default",
        ["AWS_DEFAULT_PROFILE"] = "default",
        ["AWS_CONFIG_FILE"] = "[default]\nregion = eu-central-1\n",
        ["AWS_SHARED_CREDENTIALS_FILE"] = "[default]\naws_access_key_id = synthetic-id\naws_secret_access_key = synthetic-key\n"
            + (sessionToken.Length == 0 ? string.Empty : $"aws_session_token = {sessionToken}\n"),
        ["AWS__Profile"] = string.Empty,
    };

    /// <summary>Reads the lines already written to a resource's own log.</summary>
    internal static async Task<List<string>> ReadLogsAsync(DistributedApplication app, IResource resource)
    {
        var loggerService = app.Services.GetRequiredService<ResourceLoggerService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            // The first batch is the backlog of everything logged before the watch started.
            await using var lines = loggerService.WatchAsync(resource).WithCancellation(timeout.Token).GetAsyncEnumerator();

            if (await lines.MoveNextAsync())
            {
                return [.. lines.Current.Select(static line => line.Content)];
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // WatchAsync yields no first batch while the backlog is empty.
            return [];
        }

        return [];
    }
}
