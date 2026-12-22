using System.Runtime.CompilerServices;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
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
    internal const string SqsEventSourceConfig = "SQS_EVENTSOURCE_CONFIG";
    internal const string DynamoDbStreamsEventSourceConfig = "DYNAMODB_STREAMS_EVENTSOURCE_CONFIG";
    internal const string AspireDashboardName = "aspire-dashboard";
    internal const string AspireOrchestratorHostService = "Aspire.Hosting.Orchestrator.OrchestratorHostService";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetResource")]
    private static extern string GetCloudFormationTargetResource(
        [UnsafeAccessorType(CloudFormationReferenceAnnotation + ", Aspire.Hosting.AWS")] object annotation);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetResource")]
    private static extern string GetConstructTargetResource(
        [UnsafeAccessorType(ConstructReferenceAnnotation + ", Aspire.Hosting.AWS")] object annotation);

    internal static bool Is(IResource resource, string fullName)
        => string.Equals(resource.GetType().FullName, fullName, StringComparison.Ordinal);

    internal static bool HasAnnotation(IResource resource, string fullName)
        => resource.Annotations.Any(annotation => string.Equals(annotation.GetType().FullName, fullName, StringComparison.Ordinal));

    internal static bool ReferencesAwsResource(ContainerResource container, IEnumerable<IResource> modelResources)
    {
        var targetName = container.Name;
        var upstreamAssembly = typeof(IAWSResource).Assembly;
        foreach (var resource in modelResources)
        {
            if (resource is ICloudFormationResource
                && HasTargetAnnotation(resource, CloudFormationReferenceAnnotation, targetName, upstreamAssembly, GetCloudFormationTargetResource))
            {
                return true;
            }

            if (resource is IResourceWithConstruct
                && HasTargetAnnotation(resource, ConstructReferenceAnnotation, targetName, upstreamAssembly, GetConstructTargetResource))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasTargetAnnotation(IResource resource, string fullName, string targetName,
        System.Reflection.Assembly expectedAssembly, Func<IResourceAnnotation, string?> readTarget)
    {
        foreach (var annotation in resource.Annotations)
        {
            var annotationType = annotation.GetType();
            if (!string.Equals(annotationType.FullName, fullName, StringComparison.Ordinal))
            {
                continue;
            }

            // UnsafeAccessorType does not validate the receiver against the named type.
            if (annotationType.Assembly != expectedAssembly)
            {
                throw InvalidAnnotationShape(resource, fullName);
            }

            string target;
            try
            {
                target = readTarget(annotation) ?? throw InvalidAnnotationShape(resource, fullName);
            }
            // The getter accessor reports a removed or retyped TargetResource as MissingMethodException and an unresolvable
            // annotation type as TypeLoadException; native-load failures derive from TypeLoadException but are not seam drift.
            catch (Exception error) when (error is MissingMethodException
                or (TypeLoadException and not (DllNotFoundException or EntryPointNotFoundException)))
            {
                throw InvalidAnnotationShape(resource, fullName, error);
            }

            if (string.Equals(target, targetName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static InvalidOperationException InvalidAnnotationShape(IResource resource, string fullName, Exception? cause = null)
    {
        var version = typeof(IAWSResource).Assembly.GetName().Version?.ToString() ?? "unknown";
        return new InvalidOperationException(
            $"Resource '{resource.Name}' carries '{fullName}', but Aspire.Hosting.AWS {version} does not expose a readable string 'TargetResource' property on it.",
            cause);
    }
}
