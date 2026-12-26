using LocalStack.Tools;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class ToolCommandTests : IDisposable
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
        await Assert.That(await File.ReadAllLinesAsync(output)).IsEquivalentTo(
            [$"version={packageVersion}-{channel}.42", $"artifact_suffix={channel}-42"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("azure", "17.0.0")]
    [Arguments("all", "17.0.0")]
    [Arguments("aws", "not-a-version")]
    public async Task Pack_Rejects_Invalid_Or_Unsupported_Versions_Before_Creating_Output(string package, string version)
    {
        var output = Path.Combine(_directory.FullName, "packages");

        var result = await ToolApp.RunAsync(["pack", package, version, output]);

        await Assert.That(Directory.Exists(output)).IsFalse();
        await Assert.That(result).IsEqualTo(1);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
