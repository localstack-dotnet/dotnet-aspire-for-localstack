namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public class LocalStackRuntimeResolverTests
{
    private static readonly LocalStackRuntimeCatalog Catalog = new(
        new LocalStackRuntimeImage("docker.io", "localstack/localstack", "test-current", null),
        new LocalStackRuntimeImage("docker.io", "localstack/localstack", "test-legacy", null));

    [Test]
    public async Task Legacy_Preset_Does_Not_Mutate_Explicit_Image_Fields()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithImageRegistry("mirror.example").WithImage("team/localstack", "test-tag");

        var returned = localStack.WithLegacyRuntime();
        var image = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(returned).IsSameReferenceAs(localStack);
        await Assert.That(image.Registry).IsEqualTo("mirror.example");
        await Assert.That(image.Image).IsEqualTo("team/localstack");
        await Assert.That(image.Tag).IsEqualTo("test-tag");
    }

    [Test]
    public async Task Explicit_Tag_Clears_Preset_Digest()
    {
        var catalog = Catalog with
        {
            Legacy = new LocalStackRuntimeImage("docker.io", "localstack/localstack", null, new string('a', 64)),
        };
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithImageSHA256(new string('a', 64));
        localStack.WithImageTag("custom-tag");

        var image = ReadEffectiveImage(localStack);

        await Assert.That(image.Tag).IsEqualTo("custom-tag");
        await Assert.That(image.Digest).IsNull();
        await Assert.That(LocalStackRuntimeResolver.Classify(image, catalog)).IsEqualTo(LocalStackRuntimeKind.Custom);
    }

    [Test]
    public async Task Annotation_Identity_Preserves_Core_Digest_And_Default_Registry()
    {
        var annotation = new ContainerImageAnnotation
        {
            Image = "localstack/localstack",
            SHA256 = new string('b', 64),
        };

        var image = LocalStackRuntimeResolver.FromAnnotation(annotation);

        await Assert.That(image.Registry).IsEqualTo("docker.io");
        await Assert.That(image.Image).IsEqualTo("localstack/localstack");
        await Assert.That(image.Tag).IsNull();
        await Assert.That(image.Digest).IsEqualTo(new string('b', 64));
    }

    [Test]
    public async Task Native_Image_Without_A_Tag_Uses_Latest_While_An_Explicit_Tag_Is_Kept()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var latest = builder.AddLocalStack("floating").WithLegacyRuntime().WithImage("team/localstack");
        var explicitTag = builder.AddLocalStack("pinned").WithLegacyRuntime().WithImage("team/localstack", "custom-tag");

        await Assert.That(ReadEffectiveImage(latest).Tag).IsEqualTo("latest");
        await Assert.That(ReadEffectiveImage(explicitTag).Tag).IsEqualTo("custom-tag");
    }

    [Test]
    public async Task Native_Same_Value_Tag_Override_Is_Indistinguishable_From_The_Default()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();
        var original = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        var originalImage = ReadEffectiveImage(localStack);
        var originalAnnotationCount = localStack.Resource.Annotations.Count;

        localStack.WithImageTag(LocalStackContainerImageTags.Tag);

        await Assert.That(localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single()).IsSameReferenceAs(original);
        await Assert.That(ReadEffectiveImage(localStack)).IsEqualTo(originalImage);
        await Assert.That(localStack.Resource.Annotations.Count).IsEqualTo(originalAnnotationCount);
    }

    [Test]
    [Arguments(null, null, null, "docker.io", "localstack/localstack", null, "KnownLegacy")]
    [Arguments("mirror.example", null, null, "mirror.example", "localstack/localstack", null, "Custom")]
    [Arguments(null, "team/localstack", null, "docker.io", "team/localstack", "latest", "Custom")]
    [Arguments(null, null, "custom-tag", "docker.io", "localstack/localstack", "custom-tag", "Custom")]
    [Arguments("mirror.example", "team/localstack", "custom-tag", "mirror.example", "team/localstack", "custom-tag", "Custom")]
    [Arguments(null, null, "", "docker.io", "localstack/localstack", "", "Custom")]
    public async Task Explicit_Components_Override_Only_Their_Preset_Component(
        string? registry, string? image, string? tag,
        string expectedRegistry, string expectedImage, string? expectedTag, string expectedKind)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        if (registry is not null)
        {
            localStack.WithImageRegistry(registry);
        }
        if (image is not null)
        {
            localStack.WithImage(image);
        }
        if (tag is not null)
        {
            localStack.WithImageTag(tag);
        }

        var selected = ReadEffectiveImage(localStack);

        await Assert.That(selected.Registry).IsEqualTo(expectedRegistry);
        await Assert.That(selected.Image).IsEqualTo(expectedImage);
        await Assert.That(selected.Tag).IsEqualTo(expectedTag ?? LocalStackContainerImageTags.LegacyTag);
        await Assert.That(LocalStackRuntimeResolver.Classify(selected, LocalStackRuntimeCatalog.Production).ToString()).IsEqualTo(expectedKind);
    }

    [Test]
    [Arguments("mirror.example", "test-legacy", null)]
    [Arguments("Docker.io", "test-legacy", null)]
    [Arguments("index.docker.io", "test-legacy", null)]
    [Arguments("docker.io", "latest", null)]
    [Arguments("docker.io", null, "different-digest")]
    public async Task Different_Mirror_Or_Digest_Is_Custom(string registry, string? tag, string? digest)
    {
        var image = new LocalStackRuntimeImage(registry, "localstack/localstack", tag, digest);

        var kind = LocalStackRuntimeResolver.Classify(image, Catalog);

        await Assert.That(kind).IsEqualTo(LocalStackRuntimeKind.Custom);
    }

    [Test]
    [Arguments("", "KnownCurrent")]
    [Arguments("sha256:", "Custom")]
    public async Task Qualified_Digest_Uses_Core_Bare_Hex_Identity(string prefix, string expectedKind)
    {
        var digest = new string('a', 64);
        var catalog = Catalog with
        {
            Current = new LocalStackRuntimeImage("docker.io", "localstack/localstack", null, digest),
        };
        var annotation = new ContainerImageAnnotation
        {
            Image = "localstack/localstack",
            SHA256 = prefix + digest,
        };

        var kind = LocalStackRuntimeResolver.Classify(LocalStackRuntimeResolver.FromAnnotation(annotation), catalog);

        await Assert.That(kind.ToString()).IsEqualTo(expectedKind);
    }

    [Test]
    public async Task Default_Container_Uses_Qualified_Current_Image()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var resource = builder.AddLocalStack("localstack", options => options.WithEnabled(true));
        await Assert.That(resource).IsNotNull();
        var image = resource.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Registry).IsEqualTo("docker.io");
        await Assert.That(image.Image).IsEqualTo("localstack/localstack");
        await Assert.That(image.Tag).IsEqualTo("2026.10.6");
        await Assert.That(image.SHA256).IsNull();
    }

    [Test]
    public async Task Production_Catalog_Resolves_Qualified_Legacy_Image()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var selected = ReadEffectiveImage(builder.AddLocalStack().WithLegacyRuntime());

        await Assert.That(selected.Registry).IsEqualTo("docker.io");
        await Assert.That(selected.Image).IsEqualTo("localstack/localstack");
        await Assert.That(selected.Tag).IsEqualTo(LocalStackContainerImageTags.LegacyTag);
        await Assert.That(selected.Digest).IsNull();
        await Assert.That(LocalStackRuntimeResolver.Classify(selected, LocalStackRuntimeCatalog.Production)).IsEqualTo(LocalStackRuntimeKind.KnownLegacy);
    }

    [Test]
    [Arguments(null, "docker.io", "KnownCurrent")]
    [Arguments("docker.io", "docker.io", "KnownCurrent")]
    [Arguments("", "", "Custom")]
    [Arguments("index.docker.io", "index.docker.io", "Custom")]
    public async Task Annotation_Registry_Normalizes_Only_Absent_Default(
        string? registry, string expectedRegistry, string expectedKind)
    {
        var annotation = new ContainerImageAnnotation
        {
            Registry = registry,
            Image = "localstack/localstack",
            Tag = "test-current",
        };

        var image = LocalStackRuntimeResolver.FromAnnotation(annotation);

        await Assert.That(image.Registry).IsEqualTo(expectedRegistry);
        await Assert.That(LocalStackRuntimeResolver.Classify(image, Catalog).ToString()).IsEqualTo(expectedKind);
    }

    [Test]
    public async Task Legacy_Preset_Rejects_Null_Builder()
    {
        await Assert.That(() => LocalStackResourceBuilderExtensions.WithLegacyRuntime(null!))
            .ThrowsExactly<ArgumentNullException>();
    }

    private static LocalStackRuntimeImage ReadEffectiveImage(IResourceBuilder<LocalStackResource> builder) =>
        LocalStackRuntimeResolver.FromAnnotation(builder.Resource.Annotations.OfType<ContainerImageAnnotation>().Single());
}
