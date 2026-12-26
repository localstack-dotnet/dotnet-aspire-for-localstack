using System.IO.Abstractions;
using System.Text.Json.Nodes;

namespace LocalStack.Tools;

/// <summary>Runs one TypeScript and one Go AppHost with both packed packages, as the Aspire CLI runs them for a consumer.</summary>
internal sealed class AppHostVerification(IFileSystem fileSystem)
{
    private const string Fixtures = "tests/compatibility/AppHosts";
    private const string Template = "queue.yaml";
    private const string EmptyAwsFile = "empty-aws";
    private const string BlobApp = "Aspire.Hosting.LocalStack.Azure.Integration.Workload";
    private static readonly (string Emulator, string[] Apps)[] Runs = [("localstack", ["app"]), ("floci", ["app", "blob-app"])];
    private readonly ConsumerVerification _consumerVerification = new(fileSystem);
    private readonly PackageVerification _packageVerification = new(fileSystem);

    internal async Task<int> RunAsync(string root, string outputPath, CancellationToken cancellationToken)
    {
        var project = Path.Combine(root, PackageVerification.Aws.Project);
        var metadata = await PackageVerification.ReadProjectMetadataAsync(project, cancellationToken).ConfigureAwait(false);
        var azureProject = Path.Combine(root, PackageVerification.Azure.Project);
        var azure = await PackageVerification.ReadProjectMetadataAsync(azureProject, cancellationToken).ConfigureAwait(false);
        var version = $"{metadata.VersionPrefix}-apphost.0";
        var output = ToolApp.NewOutput(fileSystem, outputPath);
        var scratch = fileSystem.Directory.CreateTempSubdirectory("localstack-apphosts-");
        try
        {
            var feed = fileSystem.Directory.CreateDirectory(Path.Combine(scratch.FullName, "feed")).FullName;
            await _packageVerification.PackAsync(root, project, feed, metadata.PackageId, version, output, cancellationToken).ConfigureAwait(false);
            await _packageVerification.PackAsync(root, azureProject, feed, azure.PackageId, version, output, cancellationToken).ConfigureAwait(false);
            await BuildBlobAppAsync(root, scratch.FullName, output, cancellationToken).ConfigureAwait(false);
            await fileSystem.File.WriteAllTextAsync(Path.Combine(scratch.FullName, EmptyAwsFile), string.Empty, cancellationToken).ConfigureAwait(false);
            await _consumerVerification.WriteCandidateSourcesAsync(scratch.FullName, feed, cancellationToken).ConfigureAwait(false);
            foreach (var (directory, language, file) in new[] { ("typescript", "typescript/nodejs", "apphost.mts"), ("go", "go", "apphost.go") })
            {
                var appHost = Path.Combine(scratch.FullName, directory);
                ProcessRunner.CopyDirectory(Path.Combine(root, Fixtures, directory), appHost);
                fileSystem.File.Copy(Path.Combine(root, Fixtures, Template), Path.Combine(appHost, Template));
                var config = new JsonObject
                {
                    ["appHost"] = new JsonObject { ["path"] = file, ["language"] = language },
                    ["sdk"] = new JsonObject { ["version"] = metadata.AspireVersion },
                    ["packages"] = new JsonObject
                    {
                        [metadata.PackageId] = version,
                        [azure.PackageId] = version,
                        ["Aspire.Hosting.Azure.Storage"] = metadata.AspireVersion,
                    },
                };
                await fileSystem.File.WriteAllTextAsync(Path.Combine(appHost, "aspire.config.json"), config.ToJsonString(), cancellationToken).ConfigureAwait(false);
                foreach (var (emulator, apps) in Runs)
                {
                    await VerifyAppsAsync(new AspireCli(appHost, emulator, scratch.FullName, metadata.AspireVersion, output), apps, cancellationToken).ConfigureAwait(false);
                    await Console.Out.WriteLineAsync($"{directory} with {emulator}: {string.Join(" and ", apps)} passed.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }

            return 0;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task BuildBlobAppAsync(string root, string scratch, string output, CancellationToken cancellationToken)
    {
        var info = ProcessRunner.Create("dotnet", root,
            ["build", $"tests/{BlobApp}", "--configuration", ToolApp.Configuration, "--output", Path.Combine(scratch, BlobApp), "-nodeReuse:false"]);
        var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, "blob-app.log"), echo: true, cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("Building the app that writes a blob failed; see blob-app.log.");
        }
    }

    private static async Task VerifyAppsAsync(AspireCli aspire, string[] apps, CancellationToken cancellationToken)
    {
        await aspire.ExecuteAsync(["start", "--isolated"], cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var app in apps)
            {
                await aspire.ExecuteAsync(["wait", app, "--status", "down", "--timeout", "180"], cancellationToken).ConfigureAwait(false);
                var state = await aspire.ExecuteAsync(["describe", app, "--format", "json"], cancellationToken).ConfigureAwait(false);

                if (JsonNode.Parse(state)?["resources"]?[0]?["exitCode"]?.GetValue<int>() != 0)
                {
                    var log = await aspire.ExecuteAsync(["logs", app], cancellationToken).ConfigureAwait(false);
                    throw new InvalidDataException($"'{app}' did not end with exit code 0:{Environment.NewLine}{log}");
                }
            }
        }
        finally
        {
            // Also after a cancelled run, so that no emulator stays behind.
            await aspire.ExecuteAsync(["stop"], CancellationToken.None).ConfigureAwait(false);
        }
    }

    private sealed record AspireCli(string AppHost, string Emulator, string Scratch, string Version, string Output)
    {
        internal async Task<string> ExecuteAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var info = ProcessRunner.Create("dotnet", AppHost, ["dnx", "--yes", $"aspire.cli@{Version}", "--", .. arguments, "--non-interactive", "--nologo"]);
            info.Environment["NUGET_PACKAGES"] = Path.Combine(Scratch, "packages");
            info.Environment["AWS_CONFIG_FILE"] = info.Environment["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(Scratch, EmptyAwsFile);
            info.Environment["EMULATOR"] = Emulator;
            info.Environment["BLOB_APP"] = Path.Combine(Scratch, BlobApp, $"{BlobApp}.dll");
            var log = Path.Combine(Output, $"{Path.GetFileName(AppHost)}-{Emulator}-{arguments[0]}.log");
            var result = await ProcessRunner.RunAsync(info, null, log, echo: false, timeout.Token).ConfigureAwait(false);
            return result.ExitCode == 0
                ? result.StandardOutput
                : throw new InvalidOperationException($"aspire {string.Join(' ', arguments)} exited with code {result.ExitCode}.{Environment.NewLine}{result.StandardOutput}{result.StandardError}");
        }
    }
}
