using global::LocalStack.Tools;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class ToolCommandTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("localstack-command-tests-");

    [Test]
    public async Task Package_Version_Accepts_An_Output_Path_With_Spaces()
    {
        var output = Path.Combine(_directory.FullName, "version output.txt");

        var result = await ToolApp.RunAsync(["package-version", "refs/heads/default", "default", "42", output]);

        await Assert.That(result).IsEqualTo(0);
        var lines = await File.ReadAllLinesAsync(output);
        await Assert.That(lines).Contains("artifact_suffix=ci-42");
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
