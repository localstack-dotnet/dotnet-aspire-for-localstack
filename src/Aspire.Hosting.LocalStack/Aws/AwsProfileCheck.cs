using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Aspire.Hosting.LocalStack.Aws.Cdk;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Answers the profile check of Aspire.Hosting.AWS while this AppHost has an enabled emulator. The package asks the real STS who the developer
/// is: for the default profile when the AppHost starts, and for every AWS SDK configuration when it prepares a program that uses one.
/// </summary>
/// <remarks>
/// The hook of the AWS SDK belongs to the process, and nothing in a request tells which AppHost sent it. So the answer holds for the process
/// until the last AppHost with an emulator is disposed.
/// </remarks>
internal sealed class AwsProfileCheck : IDisposable
{
    private static int appHosts;
    private bool _isAnswered;

    internal void AnswerLocally()
    {
        if (_isAnswered)
        {
            return;
        }

        _isAnswered = true;
        Interlocked.Increment(ref appHosts);
        RuntimePipelineCustomizerRegistry.Instance.Register(new Customizer());
    }

    public void Dispose()
    {
        if (_isAnswered)
        {
            _isAnswered = false;
            Interlocked.Decrement(ref appHosts);
        }
    }

    private sealed class Customizer : IRuntimePipelineCustomizer
    {
        public string UniqueName => "Aspire.Hosting.LocalStack.ProfileCheck";

        /// <summary>Puts the answer before every other handler, so that no credentials are read and no login starts.</summary>
        public void Customize(Type type, RuntimePipeline pipeline)
        {
            if (type == typeof(AmazonSecurityTokenServiceClient))
            {
                pipeline.AddHandler(new AnswerHandler());
            }
        }
    }

    private sealed class AnswerHandler : PipelineHandler
    {
        /// <summary>The account of an emulator.</summary>
        private const string Account = "000000000000";

        public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
        {
            var request = executionContext.RequestContext;

            // The check is a client without credentials of its own. The CDK asset upload brings the credentials of the emulator, and a client
            // with an address of its own has a purpose of its own.
            if (Volatile.Read(ref appHosts) == 0
                || request.OriginalRequest is not GetCallerIdentityRequest
                || request.ExplicitAWSCredentials is not null
                || CdkAssetUploadRedirect.HasAssignedServiceUrl(request.ClientConfig))
            {
                return base.InvokeAsync<T>(executionContext);
            }

            AmazonWebServiceResponse answer = new GetCallerIdentityResponse { Account = Account };
            return Task.FromResult((T)answer);
        }
    }
}
