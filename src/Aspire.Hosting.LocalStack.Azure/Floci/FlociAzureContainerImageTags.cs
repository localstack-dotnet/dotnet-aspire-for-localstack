namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Container image coordinates for Floci Azure.
/// </summary>
internal static class FlociAzureContainerImageTags
{
    internal const string Registry = "docker.io";

    internal const string Image = "floci/floci-az";

    internal const string Tag = "0.20.0";

    /// <summary>
    /// Container listener port selected from Azure Storage SDK's path-style port set so container callers
    /// can address Floci Azure by its Docker service name without public DNS or hosts edits.
    /// </summary>
    internal const int DefaultContainerPort = 10000;
}
