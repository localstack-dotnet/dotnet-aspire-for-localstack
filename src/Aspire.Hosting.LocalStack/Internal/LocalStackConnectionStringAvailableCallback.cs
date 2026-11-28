using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CDK;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack.Annotations;
using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack.Internal;

/// <summary>
/// Factory for creating LocalStack connection string callbacks with proper configuration logic.
/// </summary>
internal static class LocalStackConnectionStringAvailableCallback
{
    /// <summary>
    /// Creates a callback that configures referenced resources when the LocalStack connection string becomes available.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <returns>A callback function for LocalStack connection string availability.</returns>
    internal static Func<ILocalStackResource, ConnectionStringAvailableEvent, CancellationToken, Task> CreateCallback(
        IDistributedApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return async (localStackResource, _, ct) =>
        {
            var provider = localStackResource.GetIdentityProvider();

            if (!provider.IsEnabled)
            {
                return;
            }

            var hostingState = provider.Identity;
            var connectionString = await localStackResource.ConnectionStringExpression.GetValueAsync(ct).ConfigureAwait(false)
                                   ?? throw new DistributedApplicationException(
                                       $"ConnectionStringAvailableEvent was published for the '{localStackResource.Name}' resource but the connection string was null.");

            var localStackUrl = new Uri(connectionString);

            var resourceBuilder = builder.CreateResourceBuilder(localStackResource);
            resourceBuilder.WithEnvironment("LOCALSTACK_HOST", $"{localStackUrl.Host}:{localStackUrl.Port.ToString(CultureInfo.InvariantCulture)}");

            var referencedResources = localStackResource.Annotations.OfType<LocalStackReferenceAnnotation>();
            var hasCdkStackResources = false;

            foreach (var resource in referencedResources.Select(annotation => annotation.Resource))
            {
                var hasLocalStackEnabledAnnotation = resource.Annotations.OfType<LocalStackEnabledAnnotation>()
                    .Any(annotation => ReferenceEquals(annotation.LocalStackResource, localStackResource));

                if (!hasLocalStackEnabledAnnotation)
                {
                    continue;
                }

                if (resource is IStackResource stackResource)
                {
                    LocalStackResourceConfigurator.ConfigureCloudFormationResource(stackResource, localStackUrl, hostingState);
                    LocalStackResourceConfigurator.ConfigureStackResource(stackResource, hostingState);
                    hasCdkStackResources = true;
                }
                else if (resource is ICloudFormationResource cft)
                {
                    LocalStackResourceConfigurator.ConfigureCloudFormationResource(cft, localStackUrl, hostingState);
                }
                else if (resource is ExecutableResource er && AwsUpstreamTypes.Is(er, AwsUpstreamTypes.SqsEventSourceResource))
                {
                    var executableResourceBuilder = builder.CreateResourceBuilder(er);
                    LocalStackResourceConfigurator.ConfigureSqsEventSourceResource(executableResourceBuilder, localStackUrl, hostingState);
                }
                else if (resource is ExecutableResource dynamoDbStreamsResource &&
                         AwsUpstreamTypes.Is(dynamoDbStreamsResource, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource))
                {
                    var executableResourceBuilder = builder.CreateResourceBuilder(dynamoDbStreamsResource);
                    LocalStackResourceConfigurator.ConfigureDynamoDbStreamsEventSourceResource(executableResourceBuilder, localStackUrl, hostingState);
                }
                else if (resource is IResourceWithEnvironment resourceWithEnvironment and IResourceWithWaitSupport)
                {
                    var projectResourceBuilder = builder.CreateResourceBuilder(resourceWithEnvironment);
                    var source = localStackResource as IResourceWithEndpoints
                        ?? throw new DistributedApplicationException("The LocalStack source has no workload endpoint.");
                    LocalStackResourceConfigurator.ConfigureProjectResource(projectResourceBuilder,
                        new EndpointReference(source, LocalStackResource.PrimaryEndpointName), hostingState);
                    LocalStackEndpointConflictWarning.MoveAfterExistingCallbacks(resourceWithEnvironment);
                }
            }

            if (hasCdkStackResources)
            {
                LocalStackCdkCredentialsOverride.Apply(hostingState);
                LocalStackCdkAssetUploadEndpointCustomizer.Register(localStackUrl);
            }
        };
    }
}
