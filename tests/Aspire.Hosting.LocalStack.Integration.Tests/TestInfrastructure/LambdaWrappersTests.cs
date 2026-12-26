using Aspire.Hosting.AWS.Lambda;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

public sealed class LambdaWrappersTests
{
    [Test]
    public async Task Deletes_Only_Wrappers_Reported_By_This_AppHost()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var dcp = temp.CreateSubdirectory("aspire-dcpSeparateOwner");
            var otherWrapper = temp.CreateSubdirectory(Guid.NewGuid().ToString());
            var wrapper = temp.CreateSubdirectory(Guid.NewGuid().ToString());
            var originalProject = Path.Combine(temp.FullName, "Function.csproj");
            var wrapperProject = Path.Combine(wrapper.FullName, "WrapperFunction.csproj");
            var otherProject = Path.Combine(otherWrapper.FullName, "WrapperFunction.csproj");
            await File.WriteAllTextAsync(originalProject, "source");
            await File.WriteAllTextAsync(wrapperProject, "wrapper");
            await File.WriteAllTextAsync(otherProject, "another app's wrapper");
            await File.WriteAllTextAsync(Path.Combine(dcp.FullName, "kubeconfig"), "owned by DCP");

            var resource = new LambdaProjectResource("function");
            var metadata = new ProjectMetadata(originalProject);
            resource.Annotations.Add(metadata);
            var wrappers = new LambdaWrappers([resource], temp.FullName);
            metadata.ProjectPath = wrapperProject;

            wrappers.Delete();

            await Assert.That(Directory.Exists(wrapper.FullName)).IsFalse();
            var original = await File.ReadAllTextAsync(originalProject);
            var other = await File.ReadAllTextAsync(otherProject);
            var kubeconfig = await File.ReadAllTextAsync(Path.Combine(dcp.FullName, "kubeconfig"));
            await Assert.That(original).IsEqualTo("source");
            await Assert.That(other).IsEqualTo("another app's wrapper");
            await Assert.That(kubeconfig).IsEqualTo("owned by DCP");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Refuses_To_Delete_A_Directory_Containing_An_Original_Project()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var projectDirectory = temp.CreateSubdirectory(Guid.NewGuid().ToString());
            var originalProject = Path.Combine(projectDirectory.FullName, "Function.csproj");
            var resource = new LambdaProjectResource("function");
            var metadata = new ProjectMetadata(originalProject);
            resource.Annotations.Add(metadata);
            var wrappers = new LambdaWrappers([resource], temp.FullName);
            await File.WriteAllTextAsync(originalProject, "source");
            metadata.ProjectPath = Path.Combine(projectDirectory.FullName, "WrapperFunction.csproj");

            await Assert.That(wrappers.Delete).ThrowsExactly<InvalidOperationException>();
            var original = await File.ReadAllTextAsync(originalProject);
            await Assert.That(original).IsEqualTo("source");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private sealed class ProjectMetadata(string projectPath) : IProjectMetadata
    {
        public string ProjectPath { get; set; } = projectPath;
    }
}
