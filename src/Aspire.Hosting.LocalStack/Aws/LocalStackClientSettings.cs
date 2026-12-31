namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// The <c>LocalStack__*</c> configuration keys that LocalStack.Client reads. The package writes them for
/// compatibility and does not reference LocalStack.Client.
/// </summary>
internal static class LocalStackClientSettings
{
    private const string Prefix = "LocalStack__";
    private const string Session = Prefix + "Session__";
    private const string Config = Prefix + "Config__";

    internal const string UseLocalStack = Prefix + "UseLocalStack";
    internal const string AccessKeyId = Session + "AwsAccessKeyId";
    internal const string SecretAccessKey = Session + "AwsAccessKey";

    /// <summary>Written only when the emulator identity has a session token.</summary>
    internal const string SessionToken = Session + "AwsSessionToken";

    internal const string RegionName = Session + "RegionName";
    internal const string LocalStackHost = Config + "LocalStackHost";
    internal const string UseSsl = Config + "UseSsl";
    internal const string EdgePort = Config + "EdgePort";
}
