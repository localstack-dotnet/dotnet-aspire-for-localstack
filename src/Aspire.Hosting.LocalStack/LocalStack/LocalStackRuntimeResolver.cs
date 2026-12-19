using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackRuntimeResolver
{
    internal static LocalStackRuntimeImage FromAnnotation(ContainerImageAnnotation image)
    {
        ArgumentNullException.ThrowIfNull(image);

        return new LocalStackRuntimeImage(
            image.Registry ?? LocalStackContainerImageTags.Registry,
            image.Image,
            image.Tag,
            image.SHA256);
    }
}
