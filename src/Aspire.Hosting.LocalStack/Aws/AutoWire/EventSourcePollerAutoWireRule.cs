using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Auto-wires the AWS Lambda tooling's SQS and DynamoDB Streams event source pollers. They are AWS SDK processes, so
/// they receive the standard AWS endpoint and credential variables.
/// </summary>
internal sealed class EventSourcePollerAutoWireRule(LambdaTestToolWarning toolWarning) : IAwsAutoWireRule
{
    public bool TryAutoWire(IResource resource, AwsAutoWireContext context)
    {
        if (resource is not ExecutableResource executable)
        {
            return false;
        }

        var dynamoDbStreams = AwsUpstreamTypes.Is(executable, AwsUpstreamTypes.DynamoDbStreamsEventSourceResource);

        if (!dynamoDbStreams && !AwsUpstreamTypes.Is(executable, AwsUpstreamTypes.SqsEventSourceResource))
        {
            return false;
        }

        var poller = context.Builder.CreateResourceBuilder(executable);
        var emulator = context.Emulator;
        var profiles = context.Profiles;
        toolWarning.Watch(context.Builder, resource, emulator, dynamoDbStreams);
        poller.WaitFor(context.Builder.CreateResourceBuilder(emulator)).WithEnvironment(async environment =>
        {
            var workload = new AwsWorkloadEnvironment(environment, emulator, profiles, style: null);
            await workload.RefuseForeignFilesAsync().ConfigureAwait(false);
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
            await workload.ReplaceProfilesAsync().ConfigureAwait(false);
            RemoveFunctionIdentity(variables, dynamoDbStreams
                ? AwsUpstreamTypes.DynamoDbStreamsEventSourceConfig
                : AwsUpstreamTypes.SqsEventSourceConfig);
        });
        return true;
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
