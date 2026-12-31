namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>
/// Creates Aspire.Hosting.AWS helper resources (e.g., DynamoDB Streams event sources)
/// by type name without depending on another test having loaded the AWS assembly.
/// </summary>
internal static class TestResourceFactory
{
    public static ExecutableResource CreateExecutableResourceByTypeName(string typeName, string name)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
                       .Select(assembly => assembly.GetType(typeName, throwOnError: false))
                       .FirstOrDefault(t => t is not null)
                   ?? System.Reflection.Assembly.Load("Aspire.Hosting.AWS").GetType(typeName, throwOnError: false)
                   ?? throw new InvalidOperationException($"Type '{typeName}' was not found in the current assembly context.");

        return (ExecutableResource)(Activator.CreateInstance(
                                        type,
                                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                                        binder: null,
                                        args: [name],
                                        culture: null)
                                    ?? throw new InvalidOperationException($"Type '{typeName}' could not be created."));
    }

    /// <summary>
    /// Creates a CDK stack resource without constructing a CDK <c>Stack</c>, which would start the jsii runtime.
    /// <see cref="IAWSResource.AWSSDKConfig"/> and <see cref="ICloudFormationResource.CloudFormationClient"/> start as <see langword="null"/>.
    /// </summary>
    public static IStackResource CreateStackResource(string name)
    {
        var stack = Substitute.For<IStackResource>();
        var annotations = new ResourceAnnotationCollection();
        stack.Name.Returns(name);
        stack.Annotations.Returns(annotations);
        stack.AWSSDKConfig = null;
        stack.CloudFormationClient = null;
        return stack;
    }
}
