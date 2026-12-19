using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsUpstreamTypes
{
    internal const string CloudFormationReferenceAnnotation = "Aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation";
    internal const string SdkResourceAnnotation = "Aspire.Hosting.AWS.SDKResourceAnnotation";
    internal const string SqsEventSourceResource = "Aspire.Hosting.AWS.Lambda.SQSEventSourceResource";
    internal const string DynamoDbStreamsEventSourceResource = "Aspire.Hosting.AWS.Lambda.DynamoDBStreamsEventSourceResource";
    internal const string AspireDashboardName = "aspire-dashboard";
    internal const string AspireOrchestratorHostService = "Aspire.Hosting.Orchestrator.OrchestratorHostService";

    internal static bool Is(IResource resource, string fullName)
        => string.Equals(resource.GetType().FullName, fullName, StringComparison.Ordinal);

    internal static bool HasAnnotation(IResource resource, string fullName)
        => resource.Annotations.Any(annotation => string.Equals(annotation.GetType().FullName, fullName, StringComparison.Ordinal));
}
