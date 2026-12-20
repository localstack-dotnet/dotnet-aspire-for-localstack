namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:LocalStack";
    internal const string Enabled = Section + ":" + nameof(LocalStackHostingOptions.Enabled);
    internal const string LegacySection = "LocalStack";
    internal const string AuthToken = "LOCALSTACK_AUTH_TOKEN";
    internal const string LogLevel = "LS_LOG";
    internal const string DockerHost = "DOCKER_HOST";
    internal const string Persistence = "PERSISTENCE";
    internal const string PersistenceEnabled = "1";
    internal const string DataDirectory = "/var/lib/localstack";
    internal const string Services = "SERVICES";
    internal const string EagerServiceLoading = "EAGER_SERVICE_LOADING";
    internal const string SqsEndpointStrategy = "SQS_ENDPOINT_STRATEGY";

    /// <summary>Derives each advertised SQS queue URL from the request that created or listed the queue.</summary>
    internal const string SqsEndpointStrategyDynamic = "dynamic";
}
