using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.S3;

namespace Aspire.Hosting.LocalStack.Aws.Cdk;

/// <summary>
/// Forces S3 path-style addressing when the client has no service URL distinct from its ambient endpoint.
/// Runs before endpoint resolution so the bucket is placed in the request path.
/// </summary>
internal sealed class CdkAssetUploadForcePathStyleHandler : PipelineHandler
{
    public override void InvokeSync(IExecutionContext executionContext)
    {
        EnableForcePathStyle(executionContext);
        base.InvokeSync(executionContext);
    }

    public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
    {
        EnableForcePathStyle(executionContext);
        return base.InvokeAsync<T>(executionContext);
    }

    private static void EnableForcePathStyle(IExecutionContext executionContext)
    {
        if (executionContext.RequestContext.ClientConfig is AmazonS3Config config && !CdkAssetUploadRedirect.HasAssignedServiceUrl(config))
        {
            config.ForcePathStyle = true;
        }
    }
}
