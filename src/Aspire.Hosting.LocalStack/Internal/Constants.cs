namespace Aspire.Hosting.LocalStack.Internal;

internal static class Constants
{
    /// <summary>
    /// Internal port is always 4566.
    /// </summary>
    internal const int DefaultContainerPort = 4566;

    internal const string CdkAssetUploadPipelineCustomizeName = "Aspire.Hosting.LocalStack.CdkAssetUpload";

    internal const string LocalStackHealthClientName = "localstack_health_client";
    internal const string LocalStackHealthCheckName = "localstack_health";
}
