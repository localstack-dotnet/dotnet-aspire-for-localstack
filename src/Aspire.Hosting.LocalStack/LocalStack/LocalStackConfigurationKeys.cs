namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:LocalStack";
    internal const string Enabled = Section + ":" + nameof(LocalStackHostingOptions.Enabled);
    internal const string LegacySection = "LocalStack";
    internal const string AuthToken = "LOCALSTACK_AUTH_TOKEN";
    internal const string Debug = "DEBUG";
    internal const string LogLevel = "LS_LOG";
    internal const string DockerHost = "DOCKER_HOST";
    internal const string Services = "SERVICES";
    internal const string EagerServiceLoading = "EAGER_SERVICE_LOADING";
}
