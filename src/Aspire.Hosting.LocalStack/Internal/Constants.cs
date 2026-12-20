namespace Aspire.Hosting.LocalStack.Internal;

internal static class Constants
{
    /// <summary>
    /// Internal port is always 4566.
    /// </summary>
    internal const int DefaultContainerPort = 4566;

    internal const string LocalStackHealthClientName = "localstack_health_client";
    internal const string LocalStackHealthCheckName = "localstack_health";
    internal const string LocalStackHealthPath = "/_localstack/health";
    internal const string LocalStackReadyInitPath = "/_localstack/init/ready";
}
