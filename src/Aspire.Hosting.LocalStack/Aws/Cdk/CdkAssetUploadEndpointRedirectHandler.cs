using Amazon.Runtime;
using Amazon.Runtime.Internal;

namespace Aspire.Hosting.LocalStack.Aws.Cdk;

/// <summary>
/// Rewrites only the authority (scheme/host/port) of the already-resolved request endpoint to the
/// emulator endpoint for clients without a service URL distinct from their ambient endpoint, preserving the resolved path.
/// Runs after endpoint resolution and does not touch the client config, so
/// <see cref="ClientConfig.RegionEndpoint"/> stays set — the CDK asset uploader reads
/// that region back from its STS client after GetCallerIdentity.
/// </summary>
internal sealed class CdkAssetUploadEndpointRedirectHandler(Uri emulatorUrl) : PipelineHandler
{
    public override void InvokeSync(IExecutionContext executionContext)
    {
        RedirectEndpoint(executionContext);
        base.InvokeSync(executionContext);
    }

    public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
    {
        RedirectEndpoint(executionContext);
        return base.InvokeAsync<T>(executionContext);
    }

    private void RedirectEndpoint(IExecutionContext executionContext)
    {
        var requestContext = executionContext.RequestContext;

        if (CdkAssetUploadRedirect.HasAssignedServiceUrl(requestContext.ClientConfig))
        {
            return;
        }

        var request = requestContext.Request;

        if (request?.Endpoint is { } resolved)
        {
            request.Endpoint = new UriBuilder(resolved)
            {
                Scheme = emulatorUrl.Scheme,
                Host = emulatorUrl.Host,
                Port = emulatorUrl.Port,
            }.Uri;
        }
    }
}
