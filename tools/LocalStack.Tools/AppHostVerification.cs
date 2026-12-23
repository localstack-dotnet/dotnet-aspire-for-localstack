using System.Text.Json.Nodes;

namespace LocalStack.Tools;

/// <summary>Runs one TypeScript and one Go AppHost with the packed package, as the Aspire CLI runs them for a consumer.</summary>
internal static class AppHostVerification
{
    private const string Fixtures = "tests/compatibility/AppHosts";
    private const string Template = "queue.yaml";
    private const string EmptyAwsFile = "empty-aws";
    private const string App = "app";

    internal static async Task<int> RunAsync(string root, string outputPath, CancellationToken cancellationToken)
    {
        var project = Path.Combine(root, ToolApp.HostingProject);
        var metadata = await PackageVerification.ReadProjectMetadataAsync(project, cancellationToken).ConfigureAwait(false);
        var version = $"{metadata.VersionPrefix}-apphost.0";
        var output = ToolApp.NewOutput(outputPath);
        var scratch = Directory.CreateTempSubdirectory("localstack-apphosts-");
        try
        {
            var feed = Directory.CreateDirectory(Path.Combine(scratch.FullName, "feed")).FullName;
            await PackageVerification.PackAsync(root, project, feed, metadata.PackageId, version, output, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(scratch.FullName, EmptyAwsFile), string.Empty, cancellationToken).ConfigureAwait(false);
            await ConsumerVerification.WriteCandidateSourcesAsync(scratch.FullName, feed, cancellationToken).ConfigureAwait(false);
            foreach (var (directory, language, file) in new[] { ("typescript", "typescript/nodejs", "apphost.mts"), ("go", "go", "apphost.go") })
            {
                var appHost = Path.Combine(scratch.FullName, directory);
                ProcessRunner.CopyDirectory(Path.Combine(root, Fixtures, directory), appHost);
                File.Copy(Path.Combine(root, Fixtures, Template), Path.Combine(appHost, Template));
                var config = new JsonObject
                {
                    ["appHost"] = new JsonObject { ["path"] = file, ["language"] = language },
                    ["sdk"] = new JsonObject { ["version"] = metadata.AspireVersion },
                    ["packages"] = new JsonObject { [metadata.PackageId] = version },
                };
                await File.WriteAllTextAsync(Path.Combine(appHost, "aspire.config.json"), config.ToJsonString(), cancellationToken).ConfigureAwait(false);
                foreach (var emulator in new[] { "localstack", "floci" })
                {
                    await VerifyAppAsync(new AspireCli(appHost, emulator, scratch.FullName, metadata.AspireVersion, output), cancellationToken).ConfigureAwait(false);
                    await Console.Out.WriteLineAsync($"The app of the {directory} AppHost reached {emulator}.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }

            return 0;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task VerifyAppAsync(AspireCli aspire, CancellationToken cancellationToken)
    {
        await aspire.ExecuteAsync(["start", "--isolated"], cancellationToken).ConfigureAwait(false);
        try
        {
            await aspire.ExecuteAsync(["wait", App, "--status", "down", "--timeout", "180"], cancellationToken).ConfigureAwait(false);
            var state = await aspire.ExecuteAsync(["describe", App, "--format", "json"], cancellationToken).ConfigureAwait(false);
            if (JsonNode.Parse(state)?["resources"]?[0]?["exitCode"]?.GetValue<int>() != 0)
            {
                var log = await aspire.ExecuteAsync(["logs", App], cancellationToken).ConfigureAwait(false);
                throw new InvalidDataException($"The app did not end with exit code 0:{Environment.NewLine}{log}");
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
            var log = Path.Combine(Output, $"{Path.GetFileName(AppHost)}-{Emulator}-{arguments[0]}.log");
            var result = await ProcessRunner.RunWithStreamsAsync(info, null, log, echo: false, timeout.Token).ConfigureAwait(false);
            return result.ExitCode == 0
                ? result.StandardOutput
                : throw new InvalidOperationException($"aspire {string.Join(' ', arguments)} exited with code {result.ExitCode}.{Environment.NewLine}{result.StandardOutput}{result.StandardError}");
        }
    }
}
