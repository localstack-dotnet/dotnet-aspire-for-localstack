namespace Aspire.Hosting.LocalStack.LocalStack;

/// <summary>
/// Container image tags for LocalStack.
/// </summary>
internal static class LocalStackContainerImageTags
{
    /// <summary>
    /// The registry where LocalStack images are hosted.
    /// </summary>
    internal const string Registry = "docker.io";

    /// <summary>
    /// The LocalStack container image name.
    /// </summary>
    internal const string Image = "localstack/localstack";

    /// <summary>
    /// The default LocalStack container image tag.
    /// </summary>
    internal const string Tag = "2026.12.2";

    /// <summary>
    /// The explicitly selected, token-free compatibility image tag.
    /// </summary>
    internal const string LegacyTag = "4.14.0";
}
