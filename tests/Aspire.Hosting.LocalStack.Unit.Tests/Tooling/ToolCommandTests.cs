using LocalStack.Tools;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class ToolCommandTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("localstack-command-tests-");

    [Test]
    [Arguments("refs/heads/release/17.0", "preview")]
    [Arguments("refs/heads/main-line", "ci")]
    [Arguments("refs/heads/feat/Floci_AWS", "feat-floci-aws")]
    [Arguments("refs/tags/v17.0.0", "v17-0-0")]
    public async Task Package_Version_Carries_The_Channel_Of_Its_Ref(string gitRef, string channel)
    {
        var packageVersion = typeof(LocalStackResource).Assembly.GetName().Version!.ToString(3);
        var output = Path.Combine(_directory.FullName, "version output.txt");

        var result = await ToolApp.RunAsync(["package-version", gitRef, "main-line", "42", output]);

        await Assert.That(result).IsEqualTo(0);
        var lines = await File.ReadAllLinesAsync(output);
        await Assert.That(lines).IsEquivalentTo(
            [$"version={packageVersion}-{channel}.42", $"artifact_suffix={channel}-42"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("azure", "17.0.0")]
    [Arguments("all", "17.0.0")]
    public async Task Pack_Refuses_A_Stable_Version_For_A_Preview_Package(string package, string version)
    {
        var output = Path.Combine(_directory.FullName, "packages");

        var result = await ToolApp.RunAsync(["pack", package, version, output]);

        await Assert.That(Directory.Exists(output)).IsFalse();
        await Assert.That(result).IsEqualTo(1);
    }

    [Test]
    [Arguments("aws", "")]
    [Arguments("all", "-preview.1")]
    public async Task Pack_Refuses_A_Number_That_The_Source_Does_Not_Say(string package, string label)
    {
        var next = typeof(LocalStackResource).Assembly.GetName().Version!.Major + 1;
        var output = Path.Combine(_directory.FullName, "packages");

        var result = await ToolApp.RunAsync(["pack", package, $"{next}.0.0{label}", output]);

        await Assert.That(Directory.Exists(output)).IsFalse();
        await Assert.That(result).IsEqualTo(1);
    }

    [After(Test)]
    public void DeleteFiles() => _directory.Delete(recursive: true);
}
