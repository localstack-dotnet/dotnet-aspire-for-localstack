using Amazon;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CDK;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack.Aws.Cdk;
using Aspire.Hosting.LocalStack.Aws.CloudFormation;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Auto-wires CloudFormation templates, imported CloudFormation stacks and CDK stacks.</summary>
internal sealed class CloudFormationAutoWireRule : IAwsAutoWireRule
{
    public bool Applies(IResource resource, IReadOnlyCollection<IResource> modelResources) => resource is ICloudFormationResource;

    public void AutoWire(IResource resource, AwsAutoWireContext context)
    {
        var cloudFormation = (ICloudFormationResource)resource;
        var builder = context.Builder;
        var emulator = context.Emulator;
        builder.CreateResourceBuilder(cloudFormation).WaitFor(builder.CreateResourceBuilder(emulator));

        // Aspire allocates the emulator's host port once per run, before any resource is created or provisioned.
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(emulator, (_, _) =>
        {
            var hostUrl = new Uri(emulator.Edge.Url);
            var identity = emulator.Identity;
            cloudFormation.CloudFormationClient = AwsCloudFormationClientFactory.Create(hostUrl, identity);

            if (cloudFormation is IStackResource stack)
            {
                // The CDK asset uploader builds its own STS and S3 clients from this region and the process hooks. It has no profile on
                // purpose: the credentials come from those hooks.
                stack.AWSSDKConfig = builder.AddAWSSDKConfig()
                    .WithRegion(RegionEndpoint.GetBySystemName(identity.Region))
                    .WithSdkValidation(stack.AWSSDKConfig?.SDKValidationEnabled ?? false);
                CdkCredentialsOverride.Apply(identity);
                CdkAssetUploadRedirect.Register(hostUrl);
            }

            return Task.CompletedTask;
        });
    }
}
