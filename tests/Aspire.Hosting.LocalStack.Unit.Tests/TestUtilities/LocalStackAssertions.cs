namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

internal static class LocalStackAssertions
{
    public static async Task ShouldWaitFor(this IResource resource, IResource dependencyResource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(dependencyResource);

        var tryGetAnnotationsOfType = resource.TryGetAnnotationsOfType<WaitAnnotation>(out var annotations);
        await Assert.That(tryGetAnnotationsOfType).IsTrue();
        await Assert.That(annotations).IsNotNull();

        var hasWaitForDependencyResource = annotations!.Any(annotation => annotation.Resource == dependencyResource);
        await Assert.That(hasWaitForDependencyResource).IsTrue()
            .Because($"Resource '{resource.Name}' should wait for resource '{dependencyResource.Name}'.");
    }
}
