using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

[NotInParallel(TestLocks.Jsii)]
public sealed class CdkBootstrapWiringTests
{
    [Test]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    [Arguments(true, true, false)]
    [Arguments(false, true, true)]
    public async Task Bootstrap_Precedes_All_Aws_Resources_And_Is_Wired_Once(
        bool emulatorLast, bool secondStack, bool ordinaryTemplateFirst)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();

        if (ordinaryTemplateFirst)
        {
            builder.AddAWSCloudFormationTemplate("template", "not-read.template");
        }

        if (!emulatorLast)
        {
            builder.AddLocalStack("localstack").WithLegacyRuntime();
        }

        var stacks = new List<IStackResource> { builder.AddAWSCDKStack("first").Resource };

        if (secondStack)
        {
            stacks.Add(builder.AddAWSCDKStack("second", scope => new Amazon.CDK.Stack(scope, "second")).Resource);
        }

        if (emulatorLast)
        {
            builder.AddLocalStack("localstack").WithLegacyRuntime();
        }

        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var firstAwsResource = model.Resources.OfType<IAWSResource>().First();
        await Assert.That(firstAwsResource.Name).IsEqualTo("CDKBootstrap");
        var bootstrap = (ICloudFormationTemplateResource)firstAwsResource;
        await Assert.That(bootstrap.StackName).IsEqualTo("CDKBootstrap");
        var rendered = await DetachedResourceBuilderTests.RenderCallbackAsync(builder, bootstrap);
        await Assert.That(rendered)
            .Contains("aws.cloudformation.template.v0");
        await Assert.That(bootstrap.Annotations.OfType<ManifestPublishingCallbackAnnotation>().Last())
            .IsSameReferenceAs(ManifestPublishingCallbackAnnotation.Ignore);
        await bootstrap.ShouldWaitFor(app.GetResource<LocalStackResource>("localstack"));

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await Assert.That(model.Resources.Where(resource => resource.Name == "CDKBootstrap")).HasSingleItem();
        await Assert.That(model.Resources.OfType<ICloudFormationResource>().Where(resource => resource.StackName == "CDKBootstrap"))
            .HasSingleItem();
        foreach (var stack in stacks)
        {
            var waits = stack.Annotations.OfType<WaitAnnotation>().Where(wait => ReferenceEquals(wait.Resource, bootstrap)).ToArray();
            await Assert.That(waits).HasSingleItem();
            await Assert.That(waits.Single().WaitBehavior).IsEqualTo(WaitBehavior.StopOnResourceUnavailable);
        }

        await Assert.That(bootstrap.Annotations.OfType<WaitAnnotation>()).HasSingleItem();
    }

    [Test]
    public async Task A_Cdk_Stack_Added_Between_Sweeps_Waits_Once_For_The_Existing_Bootstrap()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var first = builder.AddAWSCDKStack("first").Resource;
        var late = builder.AddAWSCDKStack("late").Resource;
        await using var app = builder.Build();
        var resources = app.Services.GetRequiredService<DistributedApplicationModel>().Resources;
        resources.Remove(late);
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var bootstrap = app.GetResource<ICloudFormationTemplateResource>("CDKBootstrap");
        resources.Add(late);

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(app.GetResource<ICloudFormationTemplateResource>("CDKBootstrap")).IsSameReferenceAs(bootstrap);
        foreach (var stack in new[] { late, first })
        {
            var waits = stack.Annotations.OfType<WaitAnnotation>().Where(wait => ReferenceEquals(wait.Resource, bootstrap)).ToArray();
            await Assert.That(waits).HasSingleItem();
            await Assert.That(waits.Single().WaitBehavior).IsEqualTo(WaitBehavior.StopOnResourceUnavailable);
        }
    }

    [Test]
    public async Task A_Cdk_Stack_Prepended_Between_Sweeps_Moves_The_Existing_Bootstrap_Ahead_Of_It()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var first = builder.AddAWSCDKStack("first").Resource;
        var late = builder.AddAWSCDKStack("late").Resource;
        await using var app = builder.Build();
        var resources = app.Services.GetRequiredService<DistributedApplicationModel>().Resources;
        resources.Remove(late);
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var bootstrap = app.GetResource<ICloudFormationTemplateResource>("CDKBootstrap");
        resources.Insert(0, late);

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        string[] order = [.. resources.Select(resource => resource.Name)];
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(resources.OfType<IAWSResource>().First()).IsSameReferenceAs(bootstrap);
        await Assert.That(resources.Select(resource => resource.Name)).IsEquivalentTo(order, CollectionOrdering.Matching)
            .Because("a further sweep must leave the corrected order unchanged");
        await Assert.That(resources.Where(resource => resource.Name == "CDKBootstrap")).HasSingleItem();
        foreach (var stack in new[] { late, first })
        {
            await Assert.That(stack.Annotations.OfType<WaitAnnotation>().Where(wait => ReferenceEquals(wait.Resource, bootstrap)))
                .HasSingleItem();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Startup_Rejects_A_Physical_Bootstrap_Collision_Added_Between_Sweeps(bool removeCdkStack)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var stack = builder.AddAWSCDKStack("stack").Resource;
        var other = builder.AddAWSCloudFormationTemplate("other", "not-read.template", "CDKBootstrap").Resource;
        await using var app = builder.Build();
        var resources = app.Services.GetRequiredService<DistributedApplicationModel>().Resources;
        resources.Remove(other);
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        resources.Add(other);

        if (removeCdkStack)
        {
            resources.Remove(stack);
        }

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("other").And.Contains("same CloudFormation stack 'CDKBootstrap'");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Startup_Rejects_Another_Owner_Of_The_Bootstrap_Name(bool physicalCollision)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        builder.AddAWSCDKStack("stack");
        var owner = physicalCollision
            ? builder.AddAWSCloudFormationTemplate("owner", "not-read.template", "CDKBootstrap").Resource.Name
            : builder.AddExecutable("cdkbootstrap", "not-run", ".").Resource.Name;
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains(owner).And.Contains("CDKBootstrap");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task No_Cdk_Does_Not_Add_A_Bootstrap_Or_An_Aws_Subscriber(bool ordinaryTemplate)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();

        if (ordinaryTemplate)
        {
            builder.AddAWSCloudFormationTemplate("template", "not-read.template");
        }

        builder.AddLocalStack("localstack").WithLegacyRuntime();
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(app.HasResource<IResource>("CDKBootstrap")).IsFalse();
        var subscribers = app.Services.GetServices<Lifecycle.IDistributedApplicationEventingSubscriber>()
            .Count(subscriber => subscriber.GetType().Assembly == typeof(IAWSResource).Assembly);
        await Assert.That(subscribers).IsEqualTo(ordinaryTemplate ? 1 : 0);
    }

    [Test]
    public async Task A_Template_With_A_Cdk_File_List_Waits_For_The_Bootstrap()
    {
        var folder = Directory.CreateTempSubdirectory("cdk-template-");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "stack.assets.json"), "{}");
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var stack = builder.AddAWSCloudFormationTemplate("stack", Path.Combine(folder.FullName, "stack.template.json")).Resource;
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await stack.ShouldWaitFor(app.GetResource<ICloudFormationTemplateResource>("CDKBootstrap"));
        folder.Delete(recursive: true);
    }

    [Test]
    public async Task A_User_Stack_Implementation_Does_Not_Activate_The_Bootstrap()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        builder.AddResource(TestResourceFactory.CreateStackResource("third-party"));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(app.HasResource<IResource>("CDKBootstrap")).IsFalse();
    }

    [Test]
    public async Task Bootstrap_Is_Absent_When_Emulator_Is_Disabled()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack", options => options.WithEnabled(false)).WithLegacyRuntime();
        var stack = builder.AddAWSCDKStack("stack").Resource;
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(app.HasResource<IResource>("CDKBootstrap")).IsFalse();
        await Assert.That(stack.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task Publish_Does_Not_Add_A_Bootstrap_To_The_Model()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        builder.AddLocalStack("localstack").WithLegacyRuntime();
        var stack = builder.AddAWSCDKStack("stack").Resource;
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(app.HasResource<IResource>("CDKBootstrap")).IsFalse();
        await Assert.That(stack.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }
}
