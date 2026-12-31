using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal sealed record LocalStackRuntimeCatalog(LocalStackRuntimeImage Current, LocalStackRuntimeImage Legacy)
{
    internal static LocalStackRuntimeCatalog Production { get; } = new(
        new LocalStackRuntimeImage(LocalStackContainerImageTags.Registry, LocalStackContainerImageTags.Image, LocalStackContainerImageTags.Tag, null),
        new LocalStackRuntimeImage(LocalStackContainerImageTags.Registry, LocalStackContainerImageTags.Image, LocalStackContainerImageTags.LegacyTag, null));
}
