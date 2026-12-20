namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

/// <summary>
/// Container image coordinates for LocalStack Azure.
/// </summary>
internal static class LocalStackAzureContainerImageTags
{
    internal const string Registry = "docker.io";

    internal const string Image = "localstack/localstack-azure";

    internal const string Tag = "2026.12.0";

    internal const int DefaultContainerPort = 4566;
}
