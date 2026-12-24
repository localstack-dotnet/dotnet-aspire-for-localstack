namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

internal static class LocalStackAzureConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:LocalStack:Azure";
    internal const string Enabled = Section + ":" + nameof(LocalStackAzureHostingOptions.Enabled);
    internal const string AuthToken = "LOCALSTACK_AUTH_TOKEN";
    internal const string LocalStackHost = "LOCALSTACK_HOST";
    internal const string GatewayListen = "GATEWAY_LISTEN";
    internal const string HealthCheckNamePrefix = "localstack_azure_health";
    internal const string HealthClientName = "LocalStackAzureHealthClient";
}
