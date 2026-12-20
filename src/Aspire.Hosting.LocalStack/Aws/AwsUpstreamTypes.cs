using System.Reflection;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CDK;
using Aspire.Hosting.AWS.CloudFormation;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsUpstreamTypes
{
    internal const string CloudFormationReferenceAnnotation = "Aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation";
    internal const string ConstructReferenceAnnotation = "Aspire.Hosting.AWS.CDK.ConstructReferenceAnnotation";
    internal const string SdkResourceAnnotation = "Aspire.Hosting.AWS.SDKResourceAnnotation";
    internal const string SqsEventSourceResource = "Aspire.Hosting.AWS.Lambda.SQSEventSourceResource";
    internal const string DynamoDbStreamsEventSourceResource = "Aspire.Hosting.AWS.Lambda.DynamoDBStreamsEventSourceResource";
    internal const string AspireDashboardName = "aspire-dashboard";
    internal const string AspireOrchestratorHostService = "Aspire.Hosting.Orchestrator.OrchestratorHostService";

    internal static bool Is(IResource resource, string fullName)
        => string.Equals(resource.GetType().FullName, fullName, StringComparison.Ordinal);

    internal static bool HasAnnotation(IResource resource, string fullName)
        => resource.Annotations.Any(annotation => string.Equals(annotation.GetType().FullName, fullName, StringComparison.Ordinal));

    internal static bool ReferencesAwsResource(ContainerResource container, IEnumerable<IResource> modelResources)
    {
        var targetName = container.Name;
        foreach (var resource in modelResources)
        {
            if (resource is ICloudFormationResource
                && HasTargetAnnotation(resource, CloudFormationReferenceAnnotation, targetName))
            {
                return true;
            }

            if (resource is IResourceWithConstruct
                && HasTargetAnnotation(resource, ConstructReferenceAnnotation, targetName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTargetAnnotation(IResource resource, string fullName, string targetName)
    {
        foreach (var annotation in resource.Annotations)
        {
            var annotationType = annotation.GetType();
            if (!string.Equals(annotationType.FullName, fullName, StringComparison.Ordinal))
            {
                continue;
            }

            // Aspire.Hosting.AWS 13.7.4 keeps CloudFormationReferenceAnnotation.TargetResource and
            // ConstructReferenceAnnotation.TargetResource internal with no public seam; remove when
            // Aspire.Hosting.AWS exposes the referencing resource publicly.
#pragma warning disable S3011
            var property = annotationType.GetProperty("TargetResource", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
#pragma warning restore S3011
            if (property is not { CanRead: true } || property.PropertyType != typeof(string))
            {
                throw InvalidAnnotationShape(resource, fullName);
            }

            var target = property.GetValue(annotation) as string
                ?? throw InvalidAnnotationShape(resource, fullName);
            if (string.Equals(target, targetName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static InvalidOperationException InvalidAnnotationShape(IResource resource, string fullName)
    {
        var version = typeof(Aspire.Hosting.AWS.IAWSResource).Assembly.GetName().Version?.ToString() ?? "unknown";
        return new InvalidOperationException(
            $"Resource '{resource.Name}' carries '{fullName}', but Aspire.Hosting.AWS {version} does not expose a readable string 'TargetResource' property on it.");
    }
}
