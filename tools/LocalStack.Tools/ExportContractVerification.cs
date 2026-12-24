using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalStack.Tools;

/// <summary>Compares what an AppHost in TypeScript or Go sees of our packages with a text that somebody read and approved.</summary>
internal static class ExportContractVerification
{
    private const string ApprovedDirectory = "tools/LocalStack.Tools/ApprovedExports";
    private static readonly string[] SupportedLanguages = ["typescript", "go"];

    internal static async Task<int> RunAsync(string root, string outputPath, CancellationToken cancellationToken)
    {
        var output = ToolApp.NewOutput(outputPath);
        var aws = await VerifyPackageAsync(root, ToolApp.HostingProject, PackageVerification.Aws, Path.Combine(output, "aws"), cancellationToken).ConfigureAwait(false);
        var azure = await VerifyPackageAsync(root, ToolApp.AzureHostingProject, PackageVerification.Azure, Path.Combine(output, "azure"), cancellationToken)
            .ConfigureAwait(false);
        return aws && azure ? 0 : 1;
    }

    private static async Task<bool> VerifyPackageAsync(string root, string projectPath, PackageContract contract, string output, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(output);
        var project = Path.Combine(root, projectPath);
        var properties = await PackageVerification.ReadProjectMetadataAsync(project, cancellationToken).ConfigureAwait(false);
        var frameworks = properties.TargetFrameworks;
        var candidateVersion = $"{properties.VersionPrefix}-export.0";
        var scratch = Directory.CreateTempSubdirectory("localstack-export-");
        try
        {
            var feed = Path.Combine(scratch.FullName, "feed");
            var stage = Path.Combine(scratch.FullName, "stage");
            var packages = Path.Combine(scratch.FullName, "packages");
            Directory.CreateDirectory(feed);
            Directory.CreateDirectory(stage);
            Directory.CreateDirectory(packages);

            var archive = await PackageVerification.PackAsync(root, project, feed, properties.PackageId, candidateVersion, output, cancellationToken).ConfigureAwait(false);
            await PackageVerification.VerifyArchiveAsync(archive, contract, properties.PackageId, candidateVersion, frameworks, cancellationToken)
                .ConfigureAwait(false);
            await RestoreStageAsync(stage, feed, packages, frameworks[0], properties.PackageId, candidateVersion, output, cancellationToken).ConfigureAwait(false);

            var checksum = Path.Combine(
                packages,
                properties.PackageId.ToLowerInvariant(),
                candidateVersion.ToLowerInvariant(),
                $"{properties.PackageId.ToLowerInvariant()}.{candidateVersion.ToLowerInvariant()}.nupkg.sha512");
            await ConsumerVerification.VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);

            var approved = true;
            foreach (var language in SupportedLanguages)
            {
                var json = await ExportSdkAsync(root, packages, properties.AspireVersion, language, properties.PackageId, candidateVersion, output, cancellationToken)
                    .ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(output, $"{language}.json"), json, cancellationToken).ConfigureAwait(false);

                var file = $"{properties.PackageId}.{language}.txt";
                var received = Path.Combine(output, file);
                await File.WriteAllTextAsync(received, Describe(json, properties.PackageId), cancellationToken).ConfigureAwait(false);
                var comparison = ProcessRunner.Create("git", root, ["diff", "--no-index", "--", $"{ApprovedDirectory}/{file}", received]);
                if ((await ProcessRunner.RunAsync(comparison, null, null, echo: true, cancellationToken).ConfigureAwait(false)).ExitCode != 0)
                {
                    approved = false;
                    await Console.Error.WriteLineAsync(
                        $"The {language} API of {properties.PackageId} is not the approved one. For an intended change, copy '{received}' over '{ApprovedDirectory}/{file}' and review the difference."
                            .AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }

            return approved;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>
    /// One line for each type, function and member, as Aspire declares it in that language. Aspire's order follows the order of our source files,
    /// which is not the same on every system, so types and members are sorted. The lines end with a line feed, as the approved files do everywhere.
    /// </summary>
    private static string Describe(string exportJson, string packageId)
    {
        var module = JsonNode.Parse(exportJson)!["modules"]!.AsArray().Single(module => (string?)module!["name"] == packageId)!;
        return string.Concat(module["items"]!.AsArray().Select(static item => $"{item!["declaration"]}\n" + Members(item)).Order(StringComparer.Ordinal));

        static string Members(JsonNode type) =>
            string.Concat((type["members"]?.AsArray() ?? []).Select(static member => $"  {member!["declaration"]}\n").Order(StringComparer.Ordinal));
    }

    private static async Task RestoreStageAsync(
        string stage,
        string feed,
        string packages,
        string framework,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        var projectPath = Path.Combine(stage, "Stage.csproj");
        var stageProject = new XDocument(
            new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement("PropertyGroup",
                    new XElement("TargetFramework", framework),
                    new XElement("ImportDirectoryBuildProps", "false"),
                    new XElement("ImportDirectoryBuildTargets", "false")),
                new XElement("ItemGroup",
                    new XElement("PackageReference", new XAttribute("Include", packageId), new XAttribute("Version", version)))));
        await File.WriteAllTextAsync(projectPath, stageProject.ToString(), cancellationToken).ConfigureAwait(false);

        var info = await ConsumerVerification.CreateCandidateRestoreAsync(stage, feed, packages, [projectPath, "-nodeReuse:false"], cancellationToken)
            .ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, "restore.log"), echo: true, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Restoring candidate {packageId}@{version} into isolated cache failed; see restore.log.");
        }
    }

    private static async Task<string> ExportSdkAsync(
        string root,
        string packages,
        string aspireVersion,
        string language,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = ProcessRunner.Create("dotnet", root,
        [
            "dnx", "--yes", $"aspire.cli@{aspireVersion}", "--", "sdk", "export",
            "--language", language, "--package", $"{packageId}@{version}", "--non-interactive", "--nologo",
        ]);
        info.Environment["NUGET_PACKAGES"] = packages;
        var result = await ProcessRunner.RunWithStreamsAsync(info, null, Path.Combine(output, $"export-{language}.log"), echo: false, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"aspire sdk export --language {language} --package {packageId}@{version} exited with code {result.ExitCode}.{Environment.NewLine}{result.StandardOutput}{result.StandardError}");
        }

        return result.StandardOutput.Trim();
    }
}
