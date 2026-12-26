using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Floci;
using Aspire.Hosting.LocalStack.LocalStack;

namespace LocalStack.Tools;

internal static class RuntimeRunner
{
    /// <summary>
    /// Upper bound for one profile's test session. It only stops a hung run; each test keeps its own
    /// limit. The suite runs one test at a time, and the licensed current image runs it markedly slower
    /// than legacy, so keep this well above the current profile's measured session length.
    /// </summary>
    internal static readonly TimeSpan SessionLimit = TimeSpan.FromMinutes(45);

    /// <summary>
    /// Upper bound for one profile's integration test step: the test session plus its build. A step that
    /// blocks in native code (for example a keychain prompt nobody can answer) ignores the test platform's
    /// own timeout, so the runner stops the whole process tree instead.
    /// </summary>
    internal static readonly TimeSpan StepLimit = SessionLimit + TimeSpan.FromMinutes(15);

    internal static string SessionLimitArgument =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)SessionLimit.TotalMinutes}m");

    /// <summary>Stops before the tests when the registry refuses an emulator. Each test would otherwise wait for its own time limit.</summary>
    internal static async Task PullImagesAsync(string root, string runtime, CancellationToken cancellationToken)
    {
        var tag = runtime is "legacy" ? LocalStackContainerImageTags.LegacyTag : LocalStackContainerImageTags.Tag;
        string[] images =
        [
            $"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{tag}",
            $"{FlociAwsContainerImageTags.Registry}/{FlociAwsContainerImageTags.Image}:{FlociAwsContainerImageTags.Tag}",
        ];
        foreach (var image in images)
        {
            var local = await DockerAsync("image", "inspect", image).ConfigureAwait(false);

            if (local.ExitCode == 0)
            {
                continue;
            }

            var pull = await DockerAsync("pull", "--quiet", image).ConfigureAwait(false);

            if (pull.ExitCode != 0)
            {
                var answer = pull.Output;
                // A registry can answer with a whole web page.
                throw new InvalidOperationException($"The image {image} could not be pulled; no tests ran.{Environment.NewLine}{answer[..Math.Min(answer.Length, 500)]}");
            }
        }

        Task<ProcessResult> DockerAsync(params string[] arguments) =>
            ProcessRunner.RunAsync(ProcessRunner.Create("docker", root, arguments), null, null, echo: false, cancellationToken);
    }

    internal static Task<int> RunAsync(string root, string runtime, string outputPath, string framework, string? secret, CancellationToken cancellationToken) =>
        RunAsync(root, runtime, outputPath, framework, secret,
            Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY"),
            (info, token) => ProcessRunner.RunAsync(info, secret,
                Path.Combine(info.Environment["LOCALSTACK_TEST_RESULTS_DIRECTORY"]!, "test.log"), echo: true, token),
            args => ToolApp.GitAsync(root, args), StepLimit, startInfo: null, cancellationToken);

    internal static async Task<int> RunAsync(string root, string runtime, string outputPath, string framework,
        string? secret, string? summaryDestination,
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> execute,
        Func<string[], Task<string>> git, TimeSpan stepLimit, ProcessStartInfo? startInfo, CancellationToken cancellationToken)
    {
        var configuration = RuntimeEvidence.GetConfiguration(framework);
        var output = ToolApp.NewOutput(ToolApp.FileSystem, outputPath);
        var (manifest, images) = await RuntimeEvidence.ReadInputsAsync(root).ConfigureAwait(false);
        var scratch = Directory.CreateTempSubdirectory("localstack-runtime-");
        var reports = Path.Combine(scratch.FullName, "results");
        Directory.CreateDirectory(reports);
        // The test platform's IPC pipes are Unix domain sockets, whose paths may not exceed 103 bytes;
        // its longest pipe name, MONITORTOHOST_ plus 32 hex digits, is 46 bytes. macOS gives each user a
        // 49-byte private temp path, so the pipes get an unprefixed private directory of 7 bytes: 102 in all.
        var pipes = Directory.CreateTempSubdirectory();
        var credentials = Path.Combine(scratch.FullName, "empty-aws");
        await File.WriteAllTextAsync(credentials, string.Empty, cancellationToken).ConfigureAwait(false);
        var revision = await git(["rev-parse", "HEAD"]).ConfigureAwait(false);
        var changes = await git(["status", "--porcelain", "--untracked-files=all"]).ConfigureAwait(false);
        var clean = string.IsNullOrEmpty(changes);
        var executionId = Guid.NewGuid().ToString();
        var summary = Path.Combine(scratch.FullName, "summary.md");
        var record = new JsonObject
        {
            ["schema_version"] = 2,
            ["runtime_id"] = runtime,
            ["revision"] = revision,
            ["source_clean"] = clean,
            ["configuration"] = configuration,
            ["status"] = "incomplete",
            ["execution_id"] = executionId,
            ["artifact_sha256"] = new JsonObject(),
        };
        await WriteRecordAsync().ConfigureAwait(false);
        await Console.Out.WriteLineAsync($"Runtime {runtime} ({framework}) started PID={Environment.ProcessId}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        var info = CreateCommand(root, runtime, framework, reports, pipes.FullName, credentials, secret, manifest["scenarios"]!.AsArray().Count, startInfo);
        info.Environment["GITHUB_STEP_SUMMARY"] = summary;
        info.Environment["LOCALSTACK_TEST_EXECUTION_ID"] = executionId;
        var completed = false;
        var failed = false;
        string? summaryFailure;
        var exitCode = -1;
        try
        {
            var tests = await ExecuteWithinLimitAsync(execute, info, stepLimit, cancellationToken).ConfigureAwait(false);
            exitCode = tests.ExitCode;
            await ProcessReportsAsync(reports, output, secret, runtime, manifest, images, record, git, clean, revision, exitCode).ConfigureAwait(false);
            completed = true;
        }
        catch (Exception)
        {
            failed = true;
            record["status"] = "failed";
            throw;
        }
        finally
        {
            summaryFailure = await ReportRedaction.RedactSummaryAsync(summary, summaryDestination, secret).ConfigureAwait(false);
            completed &= summaryFailure is null;

            if (summaryFailure is not null)
            {
                record["status"] = "failed";
                await Console.Error.WriteLineAsync(summaryFailure.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }

            await DeletePipeDirectoryAsync(pipes).ConfigureAwait(false);
            await FinalizeAsync(output, scratch, record, completed, failed, cancellationToken).ConfigureAwait(false);
        }

        if (summaryFailure is not null)
        {
            throw new InvalidDataException(summaryFailure);
        }

        return exitCode;

        Task WriteRecordAsync() => File.WriteAllTextAsync(Path.Combine(output, "profile-run.json"), record.ToJsonString(), CancellationToken.None);
    }

    private static async Task DeletePipeDirectoryAsync(DirectoryInfo pipes)
    {
        try
        {
            pipes.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The directory holds only the test platform's sockets, never evidence, so a leftover
            // is reported without failing the run.
            await Console.Error.WriteLineAsync($"Test platform pipe directory retained: {pipes.FullName} ({exception.Message})").ConfigureAwait(false);
        }
    }

    private static async Task<ProcessResult> ExecuteWithinLimitAsync(
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> execute,
        ProcessStartInfo info, TimeSpan stepLimit, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(stepLimit);
        try
        {
            return await execute(info, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The integration test step exceeded its {stepLimit:c} limit; its process tree was stopped and no acceptance evidence was produced.",
                exception);
        }
    }

    private static async Task ProcessReportsAsync(string reports, string output, string? secret,
        string runtime, JsonNode manifest, JsonNode images, JsonObject record, Func<string[], Task<string>> git,
        bool clean, string revision, int exitCode)
    {
        await ReportRedaction.RedactDirectoryAsync(reports, secret).ConfigureAwait(false);
        var hashes = record["artifact_sha256"]!.AsObject();
        foreach (var path in Directory.EnumerateFiles(reports, "*-image-*.json", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(reports, "runtime.trx", SearchOption.TopDirectoryOnly)))
        {
            var content = await File.ReadAllBytesAsync(path, CancellationToken.None).ConfigureAwait(false);
            hashes[Path.GetRelativePath(reports, path).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(content));
        }

        ProcessRunner.CopyDirectory(reports, output);

        if (exitCode == 0)
        {
            await RuntimeEvidence.ValidateResultsAsync(reports, runtime, manifest, images, record).ConfigureAwait(false);
        }

        var changesAfterTests = await git(["status", "--porcelain", "--untracked-files=all"]).ConfigureAwait(false);
        var revisionAfterTests = await git(["rev-parse", "HEAD"]).ConfigureAwait(false);
        record["source_clean"] = clean && string.IsNullOrEmpty(changesAfterTests) && revision == revisionAfterTests;
        record["status"] = exitCode == 0 ? "passed" : "failed";
    }

    private static async Task FinalizeAsync(string output, DirectoryInfo scratch, JsonObject record,
        bool completed, bool failed, CancellationToken cancellationToken)
    {
        Exception? cleanupFailure = null;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                record["status"] = "cancelled";
            }

            if (completed)
            {
                try
                {
                    scratch.Delete(recursive: true);
                }
                catch (IOException)
                {
                    record["status"] = "failed";
                    cleanupFailure = new IOException("Runtime scratch cleanup failed.");
                }
                catch (UnauthorizedAccessException)
                {
                    record["status"] = "failed";
                    cleanupFailure = new IOException("Runtime scratch cleanup failed.");
                }
            }

            await File.WriteAllTextAsync(Path.Combine(output, "profile-run.json"), record.ToJsonString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) when (failed)
        {
            await Console.Error.WriteLineAsync("Runtime execution record finalization failed.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (!completed || cleanupFailure is not null)
            {
                await Console.Error.WriteLineAsync($"Incomplete check scratch retained: {scratch.FullName}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (cleanupFailure is not null)
        {
            throw cleanupFailure;
        }
    }

    internal static string? GetActivationToken(string runtime)
    {
        if (runtime is not ("current" or "legacy"))
        {
            throw new ArgumentException("Runtime must be current or legacy.", nameof(runtime));
        }

        var secret = runtime == "current" ? Environment.GetEnvironmentVariable("LOCALSTACK_AUTH_TOKEN") : null;

        if (runtime == "current" && string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException("Current runtime credentials are missing; no tests ran.");
        }

        // Legacy/unit jobs retain their native automatic upload. An authenticated job must
        // publish only after masking; an already configured immediate uploader cannot do that.
        if (secret is not null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ACTIONS_RUNTIME_TOKEN")))
        {
            throw new InvalidOperationException("Immediate HTML upload is configured before credential masking. No authenticated test or upload was started.");
        }

        return secret;
    }

    private static ProcessStartInfo CreateCommand(string root, string runtime, string framework, string reports,
        string pipes, string credentials, string? secret, int minimumTests, ProcessStartInfo? startInfo)
    {
        var info = ProcessRunner.Create("dotnet", root,
        [
            "test", "--project", ToolApp.RuntimeProject, "--configuration", ToolApp.Configuration, "--framework", framework,
            "--report-trx", "--report-trx-filename", "runtime.trx", "--results-directory", reports,
            "--", "--maximum-parallel-tests", "1", "--minimum-expected-tests",
            minimumTests.ToString(CultureInfo.InvariantCulture), "--timeout", SessionLimitArgument,
            .. ToolApp.HangArguments("15m"),
        ], startInfo);
        info.Environment["LOCALSTACK_TEST_RUNTIME"] = runtime;
        info.Environment["LOCALSTACK_TEST_RESULTS_DIRECTORY"] = reports;
        info.Environment["AWS_ACCESS_KEY_ID"] = "test";
        info.Environment["AWS_SECRET_ACCESS_KEY"] = "test";
        info.Environment["AWS_REGION"] = "us-east-1";
        info.Environment["AWS_DEFAULT_REGION"] = "us-east-1";
        info.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
        info.Environment["AWS_SHARED_CREDENTIALS_FILE"] = credentials;
        info.Environment["AWS_CONFIG_FILE"] = credentials;
        info.Environment["TESTINGPLATFORM_PIPE_DIRECTORY"] = pipes;

        // Keep process temp outside runner-owned scratch. The detached DCP process owns
        // its session directory and may still use or remove it after its managed host stops.
        if (secret is not null)
        {
            info.Environment["LOCALSTACK_AUTH_TOKEN"] = secret;
        }

        return info;
    }
}
