namespace Aspire.Hosting.LocalStack.Azure.Floci;

internal static class FlociAzureConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:Floci:Azure";
    internal const string Enabled = Section + ":" + nameof(FlociAzureHostingOptions.Enabled);
    internal const string TlsEnabled = "FLOCI_AZ_TLS_ENABLED";
    internal const string TlsCertificateFile = "FLOCI_AZ_TLS_CERT_PATH";
    internal const string TlsKeyFile = "FLOCI_AZ_TLS_KEY_PATH";
    internal const string Port = "FLOCI_AZ_PORT";
    internal const string Hostname = "FLOCI_AZ_HOSTNAME";
    internal const string ManagedIdentityHeaderSecret = "FLOCI_AZ_SERVICES_MANAGED_IDENTITY_APP_SERVICE_HEADER_SECRET";
    internal const string ManagedIdentityTokenPath = "/msi/token";
    internal const string TlsCertificatePath = "/_floci/tls-cert";
    internal const string HealthCheckNamePrefix = "floci_azure_health";
    internal const string HealthClientName = "FlociAzureHealthClient";
}
