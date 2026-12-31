using System.Reflection;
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

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetResource")]
    private static extern string GetCloudFormationTargetResource(
        [UnsafeAccessorType(CloudFormationReferenceAnnotation + ", Aspire.Hosting.AWS")] object annotation);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetResource")]
    private static extern string GetConstructTargetResource(
        [UnsafeAccessorType(ConstructReferenceAnnotation + ", Aspire.Hosting.AWS")] object annotation);

    internal static bool Is(IResource resource, string fullName) => HasType(resource, fullName);

    internal static bool HasAnnotation(IResource resource, string fullName) =>
        resource.Annotations.Any(annotation => HasType(annotation, fullName));

    /// <summary>
    /// Whether an object has the internal type with this name. When Aspire.Hosting.AWS has no such type any more, one of its objects can be
    /// the renamed one, so the start stops instead of leaving a program without the emulator.
    /// </summary>
    private static bool HasType(object candidate, string fullName)
    {
        var type = candidate.GetType();

        if (string.Equals(type.FullName, fullName, StringComparison.Ordinal))
        {
            return true;
        }

        var upstream = typeof(IAWSResource).Assembly;
        return type.Assembly == upstream && upstream.GetType(fullName) is null
            ? throw new InvalidOperationException(
                $"Aspire.Hosting.AWS {VersionOf(upstream)} has no type '{fullName}', so it is unknown whether '{type.FullName}' uses an AWS resource. Use a newer LocalStack.Aspire.Hosting or an older Aspire.Hosting.AWS.")
            : false;
    }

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
        Assembly expectedAssembly, Func<IResourceAnnotation, string?> readTarget)
    {
        foreach (var annotation in resource.Annotations)
        {
            if (!HasType(annotation, fullName))
            {
                continue;
            }

            // UnsafeAccessorType does not validate the receiver against the named type.
            if (annotation.GetType().Assembly != expectedAssembly)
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

    private static InvalidOperationException InvalidAnnotationShape(IResource resource, string fullName, Exception? cause = null) =>
        new($"Resource '{resource.Name}' carries '{fullName}', but Aspire.Hosting.AWS {VersionOf(typeof(IAWSResource).Assembly)} does not expose a readable string 'TargetResource' property on it.",
            cause);

    private static string VersionOf(Assembly assembly) => assembly.GetName().Version?.ToString() ?? "unknown";
}
