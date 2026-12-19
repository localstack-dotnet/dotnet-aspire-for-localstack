using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Internal;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Gives each workload that references the emulator, or a CloudFormation template that publishes outputs to it, the
/// LocalStack.Client settings for the emulator, and a warning when the workload also carries a standard AWS endpoint.
/// </summary>
internal static class ReferencedWorkloadSettings
{
    /// <summary>LocalStack.Client 3.0 reads this key; it is written with its default value.</summary>
    private const string UseLegacyPorts = "LocalStack__Config__UseLegacyPorts";

    internal static void Apply(IDistributedApplicationBuilder builder, IAwsEmulatorBackend emulator,
        DistributedApplicationModel model, ResourceLoggerService logs)
    {
        foreach (var workload in model.Resources.OfType<IResourceWithEnvironment>().ToArray())
        {
            if (workload is IAwsEmulatorBackend || workload.HasAnnotationOfType<AwsAutoWiredAnnotation>() || !Receives(workload, emulator))
            {
                continue;
            }

            // A project or executable that reads CloudFormation outputs gets the same reference an explicit call adds.
            switch (workload)
            {
                case ProjectResource project when !CloudEmulatorReference.References(project, emulator):
                    CloudEmulatorReference.Add(builder.CreateResourceBuilder(project), emulator);
                    break;
                case ExecutableResource executable when !CloudEmulatorReference.References(executable, emulator):
                    CloudEmulatorReference.Add(builder.CreateResourceBuilder(executable), emulator);
                    break;
            }

            workload.Annotations.Add(new AwsAutoWiredAnnotation(emulator));
            builder.CreateResourceBuilder(workload).WithEnvironment(context => Write(context, emulator));
            LocalStackEndpointConflictWarning.Register(workload, logs);
        }
    }

    private static bool Receives(IResourceWithEnvironment workload, IAwsEmulatorBackend emulator) =>
        CloudEmulatorReference.References(workload, emulator)
        || (workload is ProjectResource or ExecutableResource
            && workload.Annotations.OfType<ResourceRelationshipAnnotation>().Any(relationship =>
                relationship.Resource is ICloudFormationTemplateResource template
                && AwsUpstreamTypes.HasAnnotation(template, AwsUpstreamTypes.CloudFormationReferenceAnnotation)));

    private static void Write(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator)
    {
        var variables = context.EnvironmentVariables;
        var identity = emulator.Identity;
        var edge = emulator.Edge;
        variables[LocalStackClientSettings.UseLocalStack] = bool.TrueString;
        variables[LocalStackClientSettings.AccessKeyId] = identity.AccessKeyId;
        variables[LocalStackClientSettings.SecretAccessKey] = identity.SecretAccessKey;
        if (identity.SessionToken is { } token)
        {
            variables[LocalStackClientSettings.SessionToken] = token;
        }

        variables[LocalStackClientSettings.RegionName] = identity.Region;
        variables[LocalStackClientSettings.LocalStackHost] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Host)}");
        variables[LocalStackClientSettings.UseSsl] =
            string.Equals(edge.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? bool.TrueString : bool.FalseString;
        variables[UseLegacyPorts] = bool.FalseString;
        variables[LocalStackClientSettings.EdgePort] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Port)}");
    }
}
