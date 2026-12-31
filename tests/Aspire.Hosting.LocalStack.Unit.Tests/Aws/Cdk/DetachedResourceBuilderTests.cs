using Aspire.Hosting.Publishing;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

public sealed class DetachedResourceBuilderTests
{
    [Test]
    public async Task Factory_Configures_The_Same_Template_Without_Changing_The_Built_Host()
    {
        const string name = "CDKBootstrap";
        var templatePath = CdkBootstrapManager.GetBootstrapTemplatePath();
        var referenceBuilder = AwsBridgeTests.CreateRunBuilder();
        var expected = referenceBuilder.AddAWSCloudFormationTemplate(name, templatePath).Resource;
        await using var referenceApp = referenceBuilder.Build();
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddAWSCloudFormationTemplate("already-registered", templatePath);
        await using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var modelBefore = model.Resources.ToArray();
        var servicesBefore = builder.Services.ToArray();
        var detached = new DetachedResourceBuilder(builder);

        var actual = detached.AddAWSCloudFormationTemplate(name, templatePath).Resource;

        await Assert.That(builder.Services).IsEquivalentTo(servicesBefore, CollectionOrdering.Matching);
        await Assert.That(model.Resources.AsEnumerable()).IsEquivalentTo(modelBefore, CollectionOrdering.Matching);
        await Assert.That(actual.GetType()).IsEqualTo(expected.GetType());
        await Assert.That(actual.Name).IsEqualTo(name);
        await Assert.That(actual.StackName).IsEqualTo(expected.StackName).And.IsEqualTo(name);
        await Assert.That(actual.TemplatePath).IsEqualTo(expected.TemplatePath);
        var expectedState = expected.Annotations.OfType<ResourceSnapshotAnnotation>().Single().InitialSnapshot;
        var actualState = actual.Annotations.OfType<ResourceSnapshotAnnotation>().Single().InitialSnapshot;
        await Assert.That(actualState.ResourceType).IsEqualTo(expectedState.ResourceType).And.IsEqualTo("CloudFormationTemplate");
        await Assert.That(actualState.State).IsEqualTo(expectedState.State);
        await Assert.That(actualState.Properties).IsEquivalentTo(expectedState.Properties, CollectionOrdering.Matching);
        var actualTemplate = await RenderCallbackAsync(builder, actual);
        var expectedTemplate = await RenderCallbackAsync(referenceBuilder, expected);
        await Assert.That(actualTemplate).IsEqualTo(expectedTemplate);
        await Assert.That(() => detached.Build()).ThrowsExactly<NotSupportedException>();
    }

    internal static async Task<string> RenderCallbackAsync(IDistributedApplicationBuilder builder, IResource resource)
    {
        var publish = resource.Annotations.OfType<ManifestPublishingCallbackAnnotation>().First().Callback
            ?? throw new InvalidOperationException("The AWS factory did not attach its manifest callback.");
        using var buffer = new MemoryStream();
        await using var json = new Utf8JsonWriter(buffer);
        var path = Path.Combine(Path.GetTempPath(), "manifest.json");
        var context = new ManifestPublishingContext(builder.ExecutionContext, path, json);
        json.WriteStartObject();
        await publish(context);
        json.WriteEndObject();
        await json.FlushAsync();
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
