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
