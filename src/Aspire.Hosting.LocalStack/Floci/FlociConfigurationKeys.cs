namespace Aspire.Hosting.LocalStack.Floci;

internal static class FlociConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:Floci:Aws";
    internal const string Enabled = Section + ":" + nameof(FlociAwsHostingOptions.Enabled);
    internal const string BaseUrl = "FLOCI_BASE_URL";
    internal const string DefaultRegion = "FLOCI_DEFAULT_REGION";
    internal const string StorageMode = "FLOCI_STORAGE_MODE";
    internal const string StorageModeMemory = "memory";
    internal const string StorageModePersistent = "persistent";
    internal const string DataDirectory = "/app/data";
    internal const string LogLevel = "QUARKUS_LOG_LEVEL";
}
