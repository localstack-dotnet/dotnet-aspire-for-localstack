using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CloudFormation;

[assembly: AspireExport(typeof(ICloudFormationTemplateResource))]

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>Gives AppHosts in TypeScript and Go the CloudFormation methods that Aspire.Hosting.AWS has for C# only.</summary>
/// <remarks>
/// The names are not those of AWS. When two packages export one name for the same type, Aspire drops one of them, so an update of
/// Aspire.Hosting.AWS could change an AppHost that uses these.
/// </remarks>
internal static class CloudFormationExports
{
    /// <summary>Adds a CloudFormation stack from a template file. A relative path starts at the folder of the AppHost.</summary>
    [AspireExport]
    internal static IResourceBuilder<ICloudFormationTemplateResource> AddCloudFormationTemplate(
        this IDistributedApplicationBuilder builder, [ResourceName] string name, string templatePath, string? stackName = null) =>
        builder.AddAWSCloudFormationTemplate(name, Path.GetFullPath(templatePath, builder.AppHostDirectory), stackName);

    /// <summary>Sets a parameter of the template.</summary>
    [AspireExport]
    internal static IResourceBuilder<ICloudFormationTemplateResource> WithTemplateParameter(
        this IResourceBuilder<ICloudFormationTemplateResource> builder, string name, string value) =>
        builder.WithParameter(name, value);

    /// <summary>Gives all outputs of the stack to an app and makes it wait for the stack.</summary>
    [AspireExport]
    internal static IResourceBuilder<TDestination> WithStackOutputs<TDestination>(
        this IResourceBuilder<TDestination> builder, IResourceBuilder<ICloudFormationTemplateResource> stack)
        where TDestination : IResourceWithEnvironment, IResourceWithWaitSupport =>
        builder.WithReference(stack);

    /// <summary>Gives one output of the stack to an app as an environment variable.</summary>
    [AspireExport]
    internal static IResourceBuilder<TDestination> WithStackOutput<TDestination>(
        this IResourceBuilder<TDestination> builder, string variable, IResourceBuilder<ICloudFormationTemplateResource> stack, string output)
        where TDestination : IResourceWithEnvironment =>
        builder.WithEnvironment(variable, stack.GetOutput(output));
}
