using Aspire.Hosting.Dotnet;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class CloudEmulatorReferenceExtensionsTests
{
    private const string ProjectName = "test-project";

    [Test]
    public async Task Reference_Adds_Wait_Relationship_And_Signal()
    {
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStack("localstack");
            builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath()).WithReference(localStack);
        });
        var localStack = app.GetResource<LocalStackResource>("localstack");
        var project = app.GetResource<DotnetProjectResource>(ProjectName);

        await project.ShouldWaitFor(localStack);
        await Assert.That(ReferenceRelationships(project, localStack)).IsEqualTo(1);
        await Assert.That(project.Annotations.OfType<CloudEmulatorReferenceAnnotation>().Single().Emulator).IsSameReferenceAs(localStack);
    }

    [Test]
    public async Task Reference_Adds_No_Connection_String()
    {
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStack("localstack");
            builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath()).WithReference(localStack);
        });
        var project = app.GetResource<DotnetProjectResource>(ProjectName);

        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(project,
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), project, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables.Keys.Any(key => key.StartsWith("ConnectionStrings__", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task Reference_To_A_Disabled_Emulator_Is_A_No_Op()
    {
        IResourceBuilder<DotnetProjectResource>? project = null;
        IResourceBuilder<DotnetProjectResource>? result = null;
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStack("localstack", options => options.WithEnabled(false));
            project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());
            result = project.WithReference(localStack);
        });

        await Assert.That(result).IsSameReferenceAs(project);
        await Assert.That(app.HasResource<LocalStackResource>("localstack")).IsFalse();
        await Assert.That(project!.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
        await Assert.That(project.Resource.Annotations.OfType<WaitAnnotation>().Any(wait => wait.Resource is LocalStackResource)).IsFalse();
        await Assert.That(project.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Any(relationship => relationship.Resource is LocalStackResource)).IsFalse();
    }

    [Test]
    public async Task Reference_Is_Idempotent()
    {
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStack("localstack");
            var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());
            project.WithReference(localStack);
            project.WithReference(localStack);
            project.WithReference(localStack);
        });
        var localStack = app.GetResource<LocalStackResource>("localstack");
        var project = app.GetResource<DotnetProjectResource>(ProjectName);

        await Assert.That(project.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).HasSingleItem();
        await Assert.That(project.Annotations.OfType<WaitAnnotation>().Count(wait => ReferenceEquals(wait.Resource, localStack))).IsEqualTo(1);
        await Assert.That(ReferenceRelationships(project, localStack)).IsEqualTo(1);
    }

    [Test]
    public async Task Reference_Rejects_A_Null_Builder_Or_Emulator()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack("localstack");
        var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());

        await Assert.That(() => ((IResourceBuilder<DotnetProjectResource>)null!).WithReference(localStack))
            .ThrowsExactly<ArgumentNullException>();
        await Assert.That(() => project.WithReference((IResourceBuilder<LocalStackResource>)null!))
            .ThrowsExactly<ArgumentNullException>();
    }

    private static int ReferenceRelationships(DotnetProjectResource workload, LocalStackResource emulator) =>
        workload.Annotations.OfType<ResourceRelationshipAnnotation>().Count(relationship =>
            ReferenceEquals(relationship.Resource, emulator) && string.Equals(relationship.Type, "Reference", StringComparison.Ordinal));
}
