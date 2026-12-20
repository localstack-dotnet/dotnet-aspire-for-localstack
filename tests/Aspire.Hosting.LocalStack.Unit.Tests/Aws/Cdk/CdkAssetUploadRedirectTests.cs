using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.S3;
using Amazon.S3.Internal;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

[NotInParallel("AwsSdkPipelineCustomizer")]
public class CdkAssetUploadRedirectTests
{
    [Test]
    public async Task ForcePathStyleHandler_Should_Enable_ForcePathStyle_For_S3_Config()
    {
        var requestContext = Substitute.For<IRequestContext>();
        requestContext.ClientConfig.Returns(new AmazonS3Config());

        var executionContext = Substitute.For<IExecutionContext>();
        executionContext.RequestContext.Returns(requestContext);

        var innerHandler = Substitute.For<IPipelineHandler>();
        var handler = new CdkAssetUploadForcePathStyleHandler { InnerHandler = innerHandler };

        handler.InvokeSync(executionContext);

        await Assert.That(((AmazonS3Config)requestContext.ClientConfig).ForcePathStyle).IsTrue();
        innerHandler.Received(1).InvokeSync(executionContext);
    }

    [Test]
    public async Task EndpointRedirectHandler_Should_Swap_Authority_And_Preserve_Path()
    {
        var request = Substitute.For<IRequest>();
        request.Endpoint = new Uri("https://s3.us-east-1.amazonaws.com/my-bucket");

        var requestContext = Substitute.For<IRequestContext>();
        requestContext.Request.Returns(request);

        var executionContext = Substitute.For<IExecutionContext>();
        executionContext.RequestContext.Returns(requestContext);

        var innerHandler = Substitute.For<IPipelineHandler>();
        var handler = new CdkAssetUploadEndpointRedirectHandler(new Uri("http://localhost:4566"))
        {
            InnerHandler = innerHandler
        };

        handler.InvokeSync(executionContext);

        await Assert.That(request.Endpoint).IsEqualTo(new Uri("http://localhost:4566/my-bucket"));
        innerHandler.Received(1).InvokeSync(executionContext);
    }

    [Test]
    public async Task Explicit_S3_Client_Keeps_Its_Resolved_Endpoint_And_Path_Style()
    {
        var endpoint = new Uri("http://bucket.localhost:4570/key");
        var config = new AmazonS3Config { ServiceURL = "http://localhost:4570", ForcePathStyle = false };
        using var client = new AmazonS3Client(new BasicAWSCredentials("test", "test"), config);
        var executionContext = CreateRequestContext(client, endpoint);
        var innerHandler = Substitute.For<IPipelineHandler>();
        var pathStyle = new CdkAssetUploadForcePathStyleHandler { InnerHandler = innerHandler };
        var redirect = new CdkAssetUploadEndpointRedirectHandler(new Uri("http://localhost:4566")) { InnerHandler = innerHandler };

        pathStyle.InvokeSync(executionContext);
        redirect.InvokeSync(executionContext);

        await Assert.That(executionContext.RequestContext.Request.Endpoint).IsEqualTo(endpoint);
        await Assert.That(config.ForcePathStyle).IsFalse();
    }

    [Test]
    public async Task Explicit_Sts_Client_Keeps_Its_Resolved_Endpoint()
    {
        var endpoint = new Uri("http://localhost:4571/");
        using var client = new Amazon.SecurityToken.AmazonSecurityTokenServiceClient(new BasicAWSCredentials("test", "test"),
            new Amazon.SecurityToken.AmazonSecurityTokenServiceConfig { ServiceURL = endpoint.AbsoluteUri });
        var executionContext = CreateRequestContext(client, endpoint);
        var redirect = new CdkAssetUploadEndpointRedirectHandler(new Uri("http://localhost:4566"))
        {
            InnerHandler = Substitute.For<IPipelineHandler>(),
        };

        redirect.InvokeSync(executionContext);

        await Assert.That(executionContext.RequestContext.Request.Endpoint).IsEqualTo(endpoint);
    }

    [Test]
    public async Task Register_Should_Insert_S3_Handlers_Around_S3_Endpoint_Resolver()
    {
        CdkAssetUploadRedirect.Deregister();
        try
        {
            CdkAssetUploadRedirect.Register(new Uri("http://localhost:4566"));

            using var client = new AmazonS3Client(
                new BasicAWSCredentials("test", "test"),
                new AmazonS3Config { ServiceURL = "http://localhost:4566", ForcePathStyle = true });

            var handlers = GetRuntimePipeline(client).EnumerateHandlers().ToList();
            var resolverIndex = handlers.FindIndex(static h => h is AmazonS3EndpointResolver);
            var forcePathStyleIndex = handlers.FindIndex(static h => h is CdkAssetUploadForcePathStyleHandler);
            var redirectIndex = handlers.FindIndex(static h => h is CdkAssetUploadEndpointRedirectHandler);

            await Assert.That(resolverIndex).IsGreaterThanOrEqualTo(0);
            await Assert.That(forcePathStyleIndex).IsEqualTo(resolverIndex - 1);
            await Assert.That(redirectIndex).IsEqualTo(resolverIndex + 1);
        }
        finally
        {
            CdkAssetUploadRedirect.Deregister();
        }
    }

    [Test]
    public async Task Register_Should_Insert_Redirect_Handler_After_Sts_Endpoint_Resolver()
    {
        CdkAssetUploadRedirect.Deregister();
        try
        {
            CdkAssetUploadRedirect.Register(new Uri("http://localhost:4566"));

            using var client = new Amazon.SecurityToken.AmazonSecurityTokenServiceClient(
                new BasicAWSCredentials("test", "test"),
                new Amazon.SecurityToken.AmazonSecurityTokenServiceConfig { ServiceURL = "http://localhost:4566" });

            var handlers = GetRuntimePipeline(client).EnumerateHandlers().ToList();
            var resolverIndex = handlers.FindIndex(static h => h is Amazon.SecurityToken.Internal.AmazonSecurityTokenServiceEndpointResolver);
            var redirectIndex = handlers.FindIndex(static h => h is CdkAssetUploadEndpointRedirectHandler);

            await Assert.That(resolverIndex).IsGreaterThanOrEqualTo(0);
            await Assert.That(redirectIndex).IsEqualTo(resolverIndex + 1);
        }
        finally
        {
            CdkAssetUploadRedirect.Deregister();
        }
    }

    internal static RuntimePipeline GetRuntimePipeline(AmazonServiceClient client)
    {
        var property = typeof(AmazonServiceClient).GetProperty(
            "RuntimePipeline", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("AmazonServiceClient.RuntimePipeline property not found.");

        return property.GetValue(client) as RuntimePipeline
            ?? throw new InvalidOperationException("AmazonServiceClient.RuntimePipeline value is null.");
    }

    private static IExecutionContext CreateRequestContext(AmazonServiceClient client, Uri endpoint)
    {
        var request = Substitute.For<IRequest>();
        request.Endpoint = endpoint;

        var requestContext = Substitute.For<IRequestContext>();
        requestContext.ClientConfig.Returns(client.Config);
        requestContext.Request.Returns(request);

        var executionContext = Substitute.For<IExecutionContext>();
        executionContext.RequestContext.Returns(requestContext);
        return executionContext;
    }
}
