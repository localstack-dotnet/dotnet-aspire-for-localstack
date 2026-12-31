using System.IO.Abstractions;
using System.IO.Compression;
using System.Security.Cryptography;
using LocalStack.Tools;
using Testably.Abstractions.Testing;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class PackageVerificationTests
{
    private readonly MockFileSystem _fileSystem = new();
    private readonly IDirectoryInfo _directory;

    public PackageVerificationTests() => _directory = _fileSystem.Directory.CreateTempSubdirectory("localstack-package-tests-");

    [Test]
    public async Task ConsumerVerification_Rejects_A_Candidate_With_A_Mismatched_Package_Hash()
    {
        var archive = Path.Combine(_directory.FullName, "candidate.nupkg");
        var checksum = Path.Combine(_directory.FullName, "candidate.sha512");
        await _fileSystem.File.WriteAllTextAsync(archive, "candidate package bytes");
        var packed = await _fileSystem.File.ReadAllBytesAsync(archive);
        await _fileSystem.File.WriteAllTextAsync(checksum, Convert.ToBase64String(SHA512.HashData(packed)));

        await new ConsumerVerification(_fileSystem).VerifyPackageHashAsync(archive, checksum, CancellationToken.None);
        await _fileSystem.File.WriteAllTextAsync(archive, "different package bytes");

        await Assert.That(async () => await new ConsumerVerification(_fileSystem).VerifyPackageHashAsync(archive, checksum, CancellationToken.None))
            .ThrowsExactly<InvalidDataException>();
    }

    [Test]
    [Arguments("ok", null)]
    [Arguments("missing-framework", "The packed archive is missing 'lib/net11.0/Aspire.Hosting.LocalStack.dll'.")]
    [Arguments("missing-asset", "The packed archive is missing 'localstack-dotnet-square.png'.")]
    [Arguments("missing-notices", "The packed archive is missing 'THIRD-PARTY-NOTICES.md'.")]
    [Arguments("relative-link", "The packed README.md has the relative link 'docs/CONFIGURATION.md#azure'. nuget.org shows it without a target.")]
    [Arguments("extra-dependency", "The packed nuspec must depend on exactly Aspire.Hosting, Aspire.Hosting.AWS for net11.0, but it lists: Aspire.Hosting, Aspire.Hosting.AWS, LocalStack.Client.")]
    [Arguments("missing-dependency", "The packed nuspec must depend on exactly Aspire.Hosting, Aspire.Hosting.AWS for net11.0, but it lists: Aspire.Hosting.")]
    [Arguments("extra-group", "The packed nuspec must have dependency groups for exactly net10.0, net11.0, but it lists: net10.0, net11.0, net9.0.")]
    [Arguments("missing-tag", "The packed nuspec is missing the 'aws' tag.")]
    [Arguments("comma-joined-polyglot", "The packed nuspec must carry the 'polyglot' tag: 'aspire hosting,localstack,aws,polyglot'.")]
    public async Task PackageVerification_Validates_Archive_Targets_Assets_Dependencies_And_Tags(string defect, string? expectedError)
    {
        var archive = Path.Combine(_directory.FullName, $"archive-{defect}.nupkg");
        await using (var zip = new ZipArchive(_fileSystem.File.Create(archive), ZipArchiveMode.Create))
        {
            string[] frameworks = defect == "missing-framework" ? ["net10.0"] : ["net10.0", "net11.0"];
            string?[] assets =
            [
                "LICENSE",
                defect == "missing-notices" ? null : "THIRD-PARTY-NOTICES.md",
                defect == "missing-asset" ? null : "localstack-dotnet-square.png",
            ];
            foreach (var name in frameworks.Select(framework => $"lib/{framework}/Aspire.Hosting.LocalStack.dll").Concat(assets.OfType<string>()))
            {
                zip.CreateEntry(name);
            }

            await using (var readme = new StreamWriter(await zip.CreateEntry("README.md").OpenAsync()))
            {
                var guide = defect == "relative-link" ? "docs/CONFIGURATION.md#azure" : "https://github.com/a/b/blob/0123abc/docs/CONFIGURATION.md#azure";
                await readme.WriteAsync($"[Install](#installation), [badge](http://localhost) and the [guide]({guide})");
            }

            var tags = defect switch
            {
                "missing-tag" => "aspire hosting,localstack polyglot",
                "comma-joined-polyglot" => "aspire hosting,localstack,aws,polyglot",
                _ => "aspire hosting,localstack,aws polyglot",
            };
            const string awsDependency = """<dependency id="Aspire.Hosting.AWS" version="13.7.4" />""";
            var dependencies = defect switch
            {
                "extra-dependency" => awsDependency + """<dependency id="LocalStack.Client" version="3.0.0" />""",
                "missing-dependency" => string.Empty,
                _ => awsDependency,
            };
            var extraGroup = defect == "extra-group" ? """<group targetFramework="net9.0" />""" : string.Empty;
            var nuspec = $"""
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>LocalStack.Aspire.Hosting</id>
                    <version>17.0.0</version>
                    <tags>{tags}</tags>
                    <dependencies>
                      <group targetFramework="net10.0"><dependency id="Aspire.Hosting" version="17.0.0" />{awsDependency}</group>
                      <group targetFramework="net11.0"><dependency id="Aspire.Hosting" version="17.0.0" />{dependencies}</group>
                      {extraGroup}
                    </dependencies>
                  </metadata>
                </package>
                """;
            await using var specEntry = await zip.CreateEntry("LocalStack.Aspire.Hosting.nuspec").OpenAsync();
            await using var writer = new StreamWriter(specEntry);
            await writer.WriteAsync(nuspec);
        }

        var verify = async () => await new PackageVerification(_fileSystem).VerifyArchiveAsync(
            archive, PackageVerification.Aws, "LocalStack.Aspire.Hosting", "17.0.0", ["net10.0", "net11.0"], CancellationToken.None);

        if (expectedError is null)
        {
            await Assert.That(verify).ThrowsNothing();
        }
        else
        {
            await Assert.That(verify).ThrowsExactly<InvalidDataException>().WithMessage(expectedError, StringComparison.Ordinal);
        }
    }

    [Test]
    [Arguments("ok")]
    [Arguments("project-type")]
    [Arguments("wrong-hash")]
    [Arguments("missing-dependency")]
    [Arguments("client-dll")]
    public async Task ConsumerVerification_Validates_Resolved_Assemblies_And_Assets(string defect)
    {
        var outputDir = _directory.CreateSubdirectory($"resolved-{defect}").FullName;
        var libraryBytes = "candidate-library"u8.ToArray();
        var expectedHash = Convert.ToHexString(SHA256.HashData(libraryBytes));
        await _fileSystem.File.WriteAllBytesAsync(Path.Combine(outputDir, "Aspire.Hosting.LocalStack.dll"),
            defect == "wrong-hash" ? "other-library"u8.ToArray() : libraryBytes);
        await _fileSystem.File.WriteAllBytesAsync(Path.Combine(outputDir, "Aspire.Hosting.dll"), [1]);

        if (defect != "missing-dependency")
        {
            await _fileSystem.File.WriteAllBytesAsync(Path.Combine(outputDir, "Aspire.Hosting.AWS.dll"), [1]);
        }

        if (defect == "client-dll")
        {
            await _fileSystem.File.WriteAllBytesAsync(Path.Combine(outputDir, "LocalStack.Client.dll"), [1]);
        }

        var packageType = defect == "project-type" ? "project" : "package";
        var assetsPath = Path.Combine(outputDir, "project.assets.json");
        await _fileSystem.File.WriteAllTextAsync(assetsPath, $$"""
            {
              "targets": {
                "net10.0": {
                  "LocalStack.Aspire.Hosting/17.0.0": {
                    "runtime": {
                      "lib/net10.0/Aspire.Hosting.LocalStack.dll": {}
                    }
                  }
                }
              },
              "libraries": {
                "LocalStack.Aspire.Hosting/17.0.0": {
                  "type": "{{packageType}}"
                }
              }
            }
            """);

        if (defect == "ok")
        {
            await new ConsumerVerification(_fileSystem).VerifyResolvedAssembliesAsync(
                assetsPath, outputDir, "LocalStack.Aspire.Hosting", "17.0.0", "net10.0", expectedHash, CancellationToken.None);
        }
        else
        {
            await Assert.That(async () => await new ConsumerVerification(_fileSystem).VerifyResolvedAssembliesAsync(
                    assetsPath, outputDir, "LocalStack.Aspire.Hosting", "17.0.0", "net10.0", expectedHash, CancellationToken.None))
                .ThrowsExactly<InvalidDataException>();
        }
    }
}
