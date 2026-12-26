using LocalStack.Tools;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class CdkTemplateVerificationTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("cdk-template-tests-");

    [Test]
    public async Task Accepts_The_Installed_Pinned_Template()
    {
        await CreateFixtureAsync();

        var version = await CdkTemplateVerification.VerifyAsync(_directory.FullName, CancellationToken.None);

        await Assert.That(version).IsEqualTo("42.3.1");
    }

    [Test]
    public async Task Rejects_A_One_Byte_Template_Change()
    {
        await CreateFixtureAsync();
        var template = Path.Combine(_directory.FullName, "src", "Aspire.Hosting.LocalStack", "Aws", "Cdk", "cdk-bootstrap.template");
        await File.WriteAllBytesAsync(template, [1, 2, 4]);

        await Assert.That(await ReadRejectionAsync()).Contains("bootstrap template differs");
    }

    [Test]
    public async Task Rejects_Notices_That_Name_Another_Version_Of_The_Template()
    {
        await CreateFixtureAsync();
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "THIRD-PARTY-NOTICES.md"), "package `aws-cdk` 42.3.10\n");

        await Assert.That(await ReadRejectionAsync()).StartsWith("THIRD-PARTY-NOTICES.md must name `aws-cdk` 42.3.1,");
    }

    [Test]
    public async Task Rejects_A_Different_Installed_Cdk_Version()
    {
        await CreateFixtureAsync();
        var manifest = Path.Combine(_directory.FullName, "tools", "cdk", "node_modules", "aws-cdk", "package.json");
        await File.WriteAllTextAsync(manifest, """{"name":"aws-cdk","version":"42.3.2"}""");

        await Assert.That(await ReadRejectionAsync()).Contains("does not match the exact pin");
    }

    [Test]
    public async Task Reports_How_To_Install_The_Pinned_Cdk()
    {
        var tooling = _directory.CreateSubdirectory("tools/cdk");
        await File.WriteAllTextAsync(Path.Combine(tooling.FullName, "package.json"), """{"dependencies":{"aws-cdk":"42.3.1"}}""");

        var error = await Assert.That(async () => { await CdkTemplateVerification.VerifyAsync(_directory.FullName, CancellationToken.None); })
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(error!.Message).Contains("npm ci --prefix tools/cdk");
    }

    [After(Test)]
    public void DeleteFiles() => _directory.Delete(recursive: true);

    private async Task<string> ReadRejectionAsync()
    {
        var error = await Assert.That(async () => { await CdkTemplateVerification.VerifyAsync(_directory.FullName, CancellationToken.None); })
            .ThrowsExactly<InvalidDataException>();

        return error!.Message;
    }

    private async Task CreateFixtureAsync()
    {
        var tooling = _directory.CreateSubdirectory("tools/cdk");
        var package = tooling.CreateSubdirectory("node_modules/aws-cdk");
        var upstream = package.CreateSubdirectory("lib/api/bootstrap");
        var embedded = _directory.CreateSubdirectory("src/Aspire.Hosting.LocalStack/Aws/Cdk");
        await File.WriteAllTextAsync(Path.Combine(tooling.FullName, "package.json"), """{"dependencies":{"aws-cdk":"42.3.1"}}""");
        await File.WriteAllTextAsync(Path.Combine(package.FullName, "package.json"), """{"name":"aws-cdk","version":"42.3.1"}""");
        await File.WriteAllBytesAsync(Path.Combine(upstream.FullName, "bootstrap-template.yaml"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(embedded.FullName, "cdk-bootstrap.template"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "THIRD-PARTY-NOTICES.md"), "package `aws-cdk` 42.3.1\n");
    }
}
