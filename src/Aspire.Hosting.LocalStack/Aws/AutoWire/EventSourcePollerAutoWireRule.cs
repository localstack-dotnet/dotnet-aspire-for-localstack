using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Auto-wires the AWS Lambda tooling's SQS and DynamoDB Streams event source pollers. They are AWS SDK processes, so
/// they receive the standard AWS endpoint and credential variables.
/// </summary>
internal sealed class EventSourcePollerAutoWireRule(LambdaTestToolWarning toolWarning) : IAwsAutoWireRule
{
    public bool Applies(IResource resource, IReadOnlyCollection<IResource> modelResources) => resource is ExecutableResource
        && (AwsUpstreamTypes.Is(resource, AwsUpstreamTypes.SqsEventSourceResource)
            || AwsUpstreamTypes.Is(resource, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource));

    public void AutoWire(IResource resource, AwsAutoWireContext context)
    {
        var poller = context.Builder.CreateResourceBuilder((ExecutableResource)resource);
        var emulator = context.Emulator;
        var profiles = context.Profiles;
        var dynamoDbStreams = AwsUpstreamTypes.Is(resource, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource);
        toolWarning.Watch(context.Builder, resource, emulator, dynamoDbStreams);
        poller.WaitFor(context.Builder.CreateResourceBuilder(emulator)).WithEnvironment(async environment =>
        {
            var workload = new AwsWorkloadEnvironment(environment, emulator, profiles, style: null);
            var files = await workload.PrepareFilesAsync().ConfigureAwait(false);
            await workload.RefuseForeignFilesAsync(files).ConfigureAwait(false);
            var variables = environment.EnvironmentVariables;
            var identity = emulator.Identity;
            variables[AwsSdkSettings.EndpointUrl] = emulator.Edge;
            if (dynamoDbStreams)
            {
                variables[AwsSdkSettings.DynamoDbEndpoint] = emulator.Edge;
                variables[AwsSdkSettings.DynamoDbStreamsEndpoint] = emulator.Edge;
            }

            AwsConnectionSettings.KeepEndpointsInForce(variables);
            variables[AwsSdkSettings.AccessKeyId] = identity.AccessKeyId;
            variables[AwsSdkSettings.SecretAccessKey] = identity.SecretAccessKey;

            // An explicit empty value stops the poller from reusing a session token inherited from the AppHost.
            variables[AwsSdkSettings.SessionToken] = identity.SessionToken ?? string.Empty;

            // The poller's AWS SDK reads AWS_REGION and not AWS_DEFAULT_REGION, so an inherited value would select the signing region.
            variables[AwsSdkSettings.Region] = identity.Region;
            variables[AwsSdkSettings.DefaultRegion] = identity.Region;
            profiles.Use(variables, files);
            RemoveFunctionIdentity(variables, dynamoDbStreams
                ? AwsUpstreamTypes.DynamoDbStreamsEventSourceConfig
                : AwsUpstreamTypes.SqsEventSourceConfig);
        });
    }

    /// <summary>
    /// Aspire.Hosting.AWS copies the profile and region of the Lambda function's AWS SDK configuration into this list of
    /// <c>Key=Value</c> entries. The poller sets both in code, and the profile wins over the credential variables.
    /// </summary>
    private static void RemoveFunctionIdentity(Dictionary<string, object> variables, string configKey)
    {
        if (variables.GetValueOrDefault(configKey) is string config)
        {
            variables[configKey] = string.Join(',', config.Split(',').Where(entry =>
                entry.Split('=')[0].Trim() is not ("Profile" or "Region")));
        }
    }
}
