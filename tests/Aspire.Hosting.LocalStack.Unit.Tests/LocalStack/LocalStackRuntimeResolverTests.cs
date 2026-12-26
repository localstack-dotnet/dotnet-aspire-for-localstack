namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class LocalStackRuntimeResolverTests
{
    private static readonly LocalStackRuntimeImage TestCurrentImage = new("docker.io", "localstack/localstack", "test-current", null);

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
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithImageSHA256(new string('a', 64));
        localStack.WithImageTag("custom-tag");

        var image = ReadEffectiveImage(localStack);

        await Assert.That(image.Tag).IsEqualTo("custom-tag");
        await Assert.That(image.Digest).IsNull();
        var reference = await CaptureImageReference(localStack.Resource);
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, LocalStackRuntimeCatalog.Production.Current)).IsFalse();
    }

    [Test]
    public async Task Annotation_Identity_Preserves_Core_Digest_And_Default_Registry()
    {
        var annotation = new ContainerImageAnnotation
        {
            Image = "localstack/localstack",
            SHA256 = new string('b', 64),
        };

        var reference = await CaptureImageReference(annotation);

        // Without a registry in front, the reference means Docker Hub.
        await Assert.That(reference).IsEqualTo($"localstack/localstack@sha256:{new string('b', 64)}");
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
    [Arguments(null, null, null, "docker.io", "localstack/localstack", null)]
    [Arguments("mirror.example", null, null, "mirror.example", "localstack/localstack", null)]
    [Arguments(null, "team/localstack", null, "docker.io", "team/localstack", "latest")]
    [Arguments(null, null, "custom-tag", "docker.io", "localstack/localstack", "custom-tag")]
    [Arguments("mirror.example", "team/localstack", "custom-tag", "mirror.example", "team/localstack", "custom-tag")]
    [Arguments(null, null, "", "docker.io", "localstack/localstack", "")]
    public async Task Explicit_Components_Override_Only_Their_Preset_Component(
        string? registry, string? image, string? tag,
        string expectedRegistry, string expectedImage, string? expectedTag)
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
        var reference = await CaptureImageReference(localStack.Resource);
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, LocalStackRuntimeCatalog.Production.Current)).IsFalse();
    }

    [Test]
    [Arguments("mirror.example", "test-legacy", null)]
    [Arguments("Docker.io", "test-legacy", null)]
    [Arguments("index.docker.io", "test-legacy", null)]
    [Arguments("docker.io", "latest", null)]
    [Arguments("docker.io", null, "different-digest")]
    public async Task Other_Registry_Tag_Or_Digest_Does_Not_Require_A_Token(string registry, string? tag, string? digest)
    {
        var reference = await CaptureImageReference(new ContainerImageAnnotation
        {
            Registry = registry,
            Image = "localstack/localstack",
            Tag = tag,
            SHA256 = digest,
        });

        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, TestCurrentImage)).IsFalse();
    }

    [Test]
    [Arguments("")]
    [Arguments("sha256:")]
    public async Task Digest_Reference_Does_Not_Match_The_Tagged_Current_Image(string prefix)
    {
        var digest = new string('a', 64);
        var reference = await CaptureImageReference(new ContainerImageAnnotation
        {
            Image = "localstack/localstack",
            SHA256 = prefix + digest,
        });

        await Assert.That(reference).IsEqualTo($"localstack/localstack@sha256:{prefix}{digest}");
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, LocalStackRuntimeCatalog.Production.Current)).IsFalse();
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
        await Assert.That(image.Tag).IsEqualTo(LocalStackContainerImageTags.Tag);
        await Assert.That(image.SHA256).IsNull();
    }

    [Test]
    public async Task Registry_Only_Override_Keeps_The_Current_Image_And_Tag()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithImageRegistry("mirror.example");

        var image = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Registry).IsEqualTo("mirror.example");
        await Assert.That(image.Image).IsEqualTo("localstack/localstack");
        await Assert.That(image.Tag).IsEqualTo(LocalStackContainerImageTags.Tag);
    }

    [Test]
    public async Task Production_Catalog_Resolves_Qualified_Legacy_Image()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        var selected = ReadEffectiveImage(localStack);

        await Assert.That(selected.Registry).IsEqualTo("docker.io");
        await Assert.That(selected.Image).IsEqualTo("localstack/localstack");
        await Assert.That(selected.Tag).IsEqualTo(LocalStackContainerImageTags.LegacyTag);
        await Assert.That(selected.Digest).IsNull();
        var reference = await CaptureImageReference(localStack.Resource);
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, LocalStackRuntimeCatalog.Production.Current)).IsFalse();
    }

    [Test]
    [Arguments(null, "docker.io", true)]
    [Arguments("docker.io", "docker.io", true)]
    [Arguments("", "", true)]
    [Arguments("index.docker.io", "index.docker.io", true)]
    [Arguments("Docker.io", "Docker.io", false)]
    public async Task Current_Image_Activation_Uses_The_Rendered_Registry(
        string? registry, string expectedRegistry, bool requiresToken)
    {
        var annotation = new ContainerImageAnnotation
        {
            Registry = registry,
            Image = "localstack/localstack",
            Tag = "test-current",
        };

        var reference = await CaptureImageReference(annotation);

        await Assert.That(reference).IsEqualTo(string.IsNullOrEmpty(registry) ? "localstack/localstack:test-current" : $"{expectedRegistry}/localstack/localstack:test-current");
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, TestCurrentImage with { Registry = expectedRegistry })).IsTrue();
        await Assert.That(LocalStackActivation.RequiresActivationToken(reference, TestCurrentImage)).IsEqualTo(requiresToken);
    }

    [Test]
    public async Task Legacy_Preset_Rejects_Null_Builder()
    {
        await Assert.That(() => LocalStackResourceBuilderExtensions.WithLegacyRuntime(null!))
            .ThrowsExactly<ArgumentNullException>();
    }

    /// <summary>The image as the product has written it into the model, without a default of its own.</summary>
    private static LocalStackRuntimeImage ReadEffectiveImage(IResourceBuilder<LocalStackResource> builder)
    {
        var image = builder.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        return new LocalStackRuntimeImage(image.Registry ?? "(no registry)", image.Image, image.Tag, image.SHA256);
    }

    private static Task<string?> CaptureImageReference(ContainerImageAnnotation annotation)
    {
        var resource = new LocalStackResource("emulator", new LocalStackHostingOptions());
        resource.Annotations.Add(annotation);
        return CaptureImageReference(resource);
    }

    private static async Task<string?> CaptureImageReference(LocalStackResource resource)
    {
        var capture = new LocalStackActivationImageCapture(new DistributedApplicationModel([resource]));
        await capture.StartAsync(CancellationToken.None);
        return resource.Activation.PreparedImageReference;
    }
}
