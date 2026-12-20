namespace Aspire.Hosting.LocalStack.Floci;

internal static class FlociConfigurationKeys
{
    internal const string Section = "Aspire:Hosting:Floci:Aws";
    internal const string Enabled = Section + ":" + nameof(FlociAwsHostingOptions.Enabled);
}
