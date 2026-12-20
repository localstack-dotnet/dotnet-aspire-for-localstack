namespace Aspire.Hosting.LocalStack.Floci;

/// <summary>
/// Container image tags for Floci AWS.
/// </summary>
internal static class FlociAwsContainerImageTags
{
    /// <summary>
    /// The registry where Floci images are hosted.
    /// </summary>
    internal const string Registry = "docker.io";

    /// <summary>
    /// The Floci AWS container image name.
    /// </summary>
    internal const string Image = "floci/floci";

    /// <summary>
    /// The pinned Floci AWS container image tag.
    /// </summary>
    internal const string Tag = "2.5.0";
}
