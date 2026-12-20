using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.S3;
using Amazon.S3.Internal;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Internal;

namespace Aspire.Hosting.LocalStack.Aws.Cdk;

internal sealed class CdkAssetUploadRedirect(Uri emulatorUrl) : IRuntimePipelineCustomizer
{
    internal const string UniqueNameValue = "Aspire.Hosting.LocalStack.CdkAssetUpload";

    public string UniqueName => UniqueNameValue;

    /// <summary>
    /// Registers a fresh customizer for the given emulator endpoint, replacing any previous registration
    /// (last-writer-wins; the composition guard allows one AWS cloud emulator per AppHost).
    /// </summary>
    internal static void Register(Uri emulatorUrl)
    {
        ArgumentNullException.ThrowIfNull(emulatorUrl);
        RuntimePipelineCustomizerRegistry.Instance.Deregister(UniqueNameValue);
        RuntimePipelineCustomizerRegistry.Instance.Register(new CdkAssetUploadRedirect(emulatorUrl));
    }

    internal static void Deregister() => RuntimePipelineCustomizerRegistry.Instance.Deregister(UniqueNameValue);

    internal static bool HasAssignedServiceUrl(IClientConfig? config)
    {
        if (config?.ServiceURL is not { Length: > 0 } serviceUrl)
        {
            return false;
        }

        // ServiceURL caches ambient configuration, including during S3 client validation.
        // A fresh config lets the SDK resolve that endpoint for the same service and profile.
        var ambientConfig = (ClientConfig?)Activator.CreateInstance(config.GetType())
            ?? throw new InvalidOperationException("Could not create a fresh AWS client configuration.");
        ambientConfig.Profile = config.Profile;
        return !string.Equals(serviceUrl, ambientConfig.ServiceURL, StringComparison.Ordinal);
    }

    public void Customize(Type type, RuntimePipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(pipeline);

        // The insertion points intentionally depend on the S3/STS endpoint resolver handler types and ordering.
        // If the AWS SDK renames or reorders them, AddHandlerBefore/AddHandlerAfter fails during client
        // construction; the focused unit tests pin the resulting positions and fail first.
        if (type == typeof(AmazonS3Client))
        {
            if (!HasHandler<CdkAssetUploadForcePathStyleHandler>(pipeline))
            {
                pipeline.AddHandlerBefore<AmazonS3EndpointResolver>(new CdkAssetUploadForcePathStyleHandler());
            }

            if (!HasHandler<CdkAssetUploadEndpointRedirectHandler>(pipeline))
            {
                pipeline.AddHandlerAfter<AmazonS3EndpointResolver>(new CdkAssetUploadEndpointRedirectHandler(emulatorUrl));
            }
        }
        else if (type == typeof(AmazonSecurityTokenServiceClient) && !HasHandler<CdkAssetUploadEndpointRedirectHandler>(pipeline))
        {
            pipeline.AddHandlerAfter<AmazonSecurityTokenServiceEndpointResolver>(new CdkAssetUploadEndpointRedirectHandler(emulatorUrl));
        }
    }

    private static bool HasHandler<THandler>(RuntimePipeline pipeline)
        where THandler : IPipelineHandler
        => pipeline.EnumerateHandlers().Any(static handler => handler is THandler);
}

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
        ArgumentNullException.ThrowIfNull(executionContext);

        if (executionContext.RequestContext.ClientConfig is AmazonS3Config config && !CdkAssetUploadRedirect.HasAssignedServiceUrl(config))
        {
            config.ForcePathStyle = true;
        }
    }
}

/// <summary>
/// Rewrites only the authority (scheme/host/port) of the already-resolved request endpoint to the
/// emulator endpoint for clients without a service URL distinct from their ambient endpoint, preserving the resolved path.
/// Runs after endpoint resolution and does not touch the client config, so
/// <see cref="Amazon.Runtime.ClientConfig.RegionEndpoint"/> stays set — the CDK asset uploader reads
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
        ArgumentNullException.ThrowIfNull(executionContext);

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
