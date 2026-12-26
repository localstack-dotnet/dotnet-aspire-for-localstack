using System.ComponentModel;
using System.IO.Abstractions;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml;
using LocalStack.Tools.Catalog;
using LocalStack.Tools.Clones;
using LocalStack.Tools.RepositoryChecks;
using Testably.Abstractions;

namespace LocalStack.Tools;

/// <summary>
/// Repository tests, runtime evidence, and packed-consumer checks around standard .NET commands.
/// </summary>
public static class ToolApp
{
    /// <summary>The disk. The commands get it from here, and their tests give them a double.</summary>
    internal static readonly IFileSystem FileSystem = new RealFileSystem();

    internal const string Configuration = "Release";
    internal const string RuntimeProject = "tests/Aspire.Hosting.LocalStack.Integration.Tests/Aspire.Hosting.LocalStack.Integration.Tests.csproj";

    private static readonly TestSuite[] UnitSuites =
    [
        new("tests/Aspire.Hosting.LocalStack.Unit.Tests/Aspire.Hosting.LocalStack.Unit.Tests.csproj", "Unit tests - AWS", "testResults", []),
        new("tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests/Aspire.Hosting.LocalStack.Azure.Unit.Tests.csproj", "Unit tests - Azure", "testResults-azure", []),
    ];

    private const string AzureIntegrationProject =
        "tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests/Aspire.Hosting.LocalStack.Azure.Integration.Tests.csproj";

    /// <summary>The pass leaves out by category and chooses nothing by name, so a new test class without a category runs with every pull request.</summary>
    private static readonly TestSuite[] AzureFlociSuites =
        [new(AzureIntegrationProject, "Floci Azure integration tests", "testResults-azure-floci", ["--treenode-filter", "/*/*/*/*[Category!=LocalStackAzure]"])];

    private static readonly TestSuite[] AzureLocalStackSuites =
        [new(AzureIntegrationProject, "LocalStack Azure integration tests", "testResults-azure-localstack", ["--treenode-filter", "/*/*/*/*[Category=LocalStackAzure]"])];

    /// <summary>
    /// Runs the selected repository check, preserving diagnostics and nonzero failures.
    /// </summary>
    /// <param name="args">The command and its paths.</param>
    /// <returns>Zero only when the requested check completes successfully.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        // Ctrl+C, what `timeout` and a container that stops send, and Ctrl+Break on Windows. Without them, a run that is ended leaves its programs and folders.
        using var interrupted = PosixSignalRegistration.Create(PosixSignal.SIGINT, Cancel);
        using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Cancel);
        using var broken = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Cancel);
        try
        {
            var root = FindRoot();
            var exitCode = args switch
            {
                ["check-source"] => await CheckSourceAsync(root, cancellation.Token).ConfigureAwait(false),
                ["check-repository"] => await new RepositoryCheck(FileSystem).RunAsync(root, cancellation.Token).ConfigureAwait(false),
                ["check-catalog"] => await CheckCatalogAsync(root, cancellation.Token).ConfigureAwait(false),
                ["update-catalog", var tag] => await UpdateCatalogAsync(root, tag, null, cancellation.Token).ConfigureAwait(false),
                ["update-catalog", var tag, var expectedCommit] => await UpdateCatalogAsync(root, tag, expectedCommit, cancellation.Token).ConfigureAwait(false),
                ["check-cdk-template"] => await CheckCdkTemplateAsync(root, cancellation.Token).ConfigureAwait(false),
                ["check-export", var output] => await new ExportContractVerification(FileSystem).RunAsync(root, output, cancellation.Token).ConfigureAwait(false),
                ["check-apphosts", var output] => await new AppHostVerification(FileSystem).RunAsync(root, output, cancellation.Token).ConfigureAwait(false),
                ["check-image-drift"] => await CheckImageDriftAsync(cancellation.Token).ConfigureAwait(false),
                ["package-version", var gitRef, var defaultBranch, var run, var output] =>
                    await new PackageBuildVersion(FileSystem).WriteAsync(root, gitRef, defaultBranch, run, output, cancellation.Token).ConfigureAwait(false),
                ["pack", var package, var version, var output] => await new PackageVerification(FileSystem).PackSelectedAsync(root, package, version, output, cancellation.Token).ConfigureAwait(false),
                ["run-runtime", var runtime, var output] => await RunRuntimeAsync(root, runtime, output, null, cancellation.Token).ConfigureAwait(false),
                ["run-runtime", var runtime, var output, var framework] => await RunRuntimeAsync(root, runtime, output, framework, cancellation.Token).ConfigureAwait(false),
                ["validate-runtime", var current, var legacy] => await ValidatePairAsync(root, current, legacy, null, cancellation.Token).ConfigureAwait(false),
                ["validate-runtime", var current, var legacy, var framework] => await ValidatePairAsync(root, current, legacy, framework, cancellation.Token).ConfigureAwait(false),
                ["run-unit", var output] => await RunTestsAsync(root, "unit", UnitSuites, output, cancellation.Token).ConfigureAwait(false),
                ["run-azure-floci", var output] => await RunTestsAsync(root, "azure-floci", AzureFlociSuites, output, cancellation.Token).ConfigureAwait(false),
                ["run-azure-localstack", var output] => await RunTestsAsync(root, "azure-localstack", AzureLocalStackSuites, output, cancellation.Token).ConfigureAwait(false),
                ["verify-clones"] => await new CloneGate(FileSystem).RunAsync(root, updateBaseline: false, null, cancellation.Token).ConfigureAwait(false),
                ["verify-clones", "--update-baseline"] => await new CloneGate(FileSystem).RunAsync(root, updateBaseline: true, null, cancellation.Token).ConfigureAwait(false),
                ["verify-clones", var reports] => await new CloneGate(FileSystem).RunAsync(root, updateBaseline: false, reports, cancellation.Token).ConfigureAwait(false),
                ["verify-consumer", var packages, var output] => await new ConsumerVerification(FileSystem).RunAsync(root, packages, output, cancellation.Token).ConfigureAwait(false),
                ["verify-test-roster", var pass, var results] => await new TestRoster(FileSystem).VerifyAsync(root, pass, results, cancellation.Token).ConfigureAwait(false),
                _ => throw new ArgumentException("""
                    Usage:
                      check-source
                      check-repository
                      check-catalog
                      update-catalog <tag> [<expected-commit>]
                      check-cdk-template
                      check-export <output>
                      check-apphosts <output>
                      check-image-drift
                      package-version <git-ref> <default-branch> <run-number> <output-file>
                      pack <all|aws|azure> <version> <output>
                      run-runtime <current|legacy> <output-root> [<framework>]
                      validate-runtime <current-dir> <legacy-dir> [<framework>]
                      run-unit <results-root>
                      run-azure-floci <results-root>
                      run-azure-localstack <results-root>
                      verify-clones [--update-baseline | <report-dir>]
                      verify-consumer <package-dir> <output>
                      verify-test-roster <pass> <results-root>
                    """, nameof(args)),
            };
            cancellation.Token.ThrowIfCancellationRequested();
            return exitCode;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Check cancelled; retained scratch directories are not acceptance evidence.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception error) when (IsCheckFailure(error))
        {
            var secret = args is ["run-runtime", "current", ..] ? Environment.GetEnvironmentVariable("LOCALSTACK_AUTH_TOKEN") : null;
            await Console.Error.WriteLineAsync(ReportRedaction.Mask(error.Message, secret)).ConfigureAwait(false);
            return 1;
        }

        void Cancel(PosixSignalContext signal)
        {
            signal.Cancel = true;
            cancellation.CancelAfter(TimeSpan.Zero);
        }
    }

    private static async Task<int> CheckCdkTemplateAsync(string root, CancellationToken cancellationToken)
    {
        var version = await new CdkTemplateVerification(FileSystem).VerifyAsync(root, cancellationToken).ConfigureAwait(false);
        await Console.Out.WriteLineAsync($"The embedded bootstrap template matches aws-cdk {version}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> CheckImageDriftAsync(CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        return await DockerHubReleaseDrift.CheckAsync(client, Console.Out, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> CheckCatalogAsync(string root, CancellationToken cancellationToken)
    {
        var exitCode = await new CatalogTool(FileSystem).CheckAsync(root, cancellationToken).ConfigureAwait(false);
        await Console.Out.WriteLineAsync("Verified catalog pin, Floci visibility inputs, and generated service files offline.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    private static async Task<int> UpdateCatalogAsync(string root, string tag, string? expectedCommit, CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true };
        using var client = new HttpClient(handler);
        CatalogTool.ConfigureDefaultHttpClient(client);
        var exitCode = await new CatalogTool(FileSystem).UpdateAsync(root, tag, client, cancellationToken, expectedCommit).ConfigureAwait(false);
        await Console.Out.WriteLineAsync($"Updated catalog pin and generated service files to {tag}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return exitCode;
    }

    private static async Task<int> CheckSourceAsync(string root, CancellationToken cancellationToken)
    {
        // Slopwatch 0.5.0 ignores failOn, exclude and excludePatterns in config. Remove this wrapper
        // once upstream reads both the failure threshold and path exclusions from config.
        // https://github.com/Aaronontheweb/dotnet-slopwatch/blob/9827bcf940c555f16298980b7b2af9d205f9ece0/src/Slopwatch/Configuration/SlopwatchConfig.cs
        var info = ProcessRunner.Create("dotnet", root,
            ["slopwatch", "analyze", "--fail-on", "warning", "--exclude", "external/**,artifacts/**,**/bin/**,**/obj/**,**/node_modules/**"]);
        var result = await ProcessRunner.RunAsync(info, null, null, echo: true, cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            return result.ExitCode;
        }

        return await CheckCatalogAsync(root, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsCheckFailure(Exception error) =>
        error is IOException or InvalidDataException or InvalidOperationException or ArgumentException
            or JsonException or XmlException or Win32Exception or TimeoutException;

    internal static string FindRoot()
    {
        var directory = FileSystem.DirectoryInfo.New(FileSystem.Directory.GetCurrentDirectory());
        while (!FileSystem.File.Exists(Path.Combine(directory.FullName, "LocalStack.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Run this tool inside the LocalStack repository.");
        }

        return directory.FullName;
    }

    internal static async Task<string> GitAsync(string root, params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync(ProcessRunner.Create("git", root, arguments), null, null, echo: false, CancellationToken.None).ConfigureAwait(false);
        return result.ExitCode == 0 ? result.Output.Trim() : throw new InvalidOperationException(result.Output);
    }

    internal static string NewOutput(IFileSystem fileSystem, string path)
    {
        var output = Path.GetFullPath(path);

        if (fileSystem.Directory.Exists(output) && fileSystem.Directory.EnumerateFileSystemEntries(output).Any())
        {
            throw new IOException("The output directory is not empty; existing evidence was not changed.");
        }

        fileSystem.Directory.CreateDirectory(output);
        return output;
    }

    internal static async Task<string> ReadProjectPropertyAsync(string project, string property, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(project);
        var info = ProcessRunner.Create("dotnet", Path.GetDirectoryName(path)!,
        [
            "msbuild", path, "-nologo", "-verbosity:quiet", $"-p:Configuration={Configuration}", $"-getProperty:{property}",
        ]);
        var result = await ProcessRunner.RunAsync(info, null, null, echo: false, cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not evaluate {property} for {project}.{Environment.NewLine}{result.Output}");
        }

        return result.Output.Trim();
    }

    private static async Task<string[]> ReadFrameworksAsync(string project, CancellationToken cancellationToken)
    {
        var frameworks = await ReadProjectPropertyAsync(project, "TargetFrameworks", cancellationToken).ConfigureAwait(false);
        var selected = frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
        return selected is not [] ? selected : throw new InvalidDataException($"No target frameworks were evaluated for {project}.");
    }

    private static async Task<int> RunRuntimeAsync(string root, string runtime, string output, string? framework, CancellationToken cancellationToken)
    {
        var selected = await SelectRuntimeFrameworksAsync(root, framework, cancellationToken).ConfigureAwait(false);

        var secret = RuntimeRunner.GetActivationToken(runtime);
        await RuntimeRunner.PullImagesAsync(root, runtime, cancellationToken).ConfigureAwait(false);
        var results = framework is null ? NewOutput(FileSystem, output) : output;
        var status = 0;
        foreach (var target in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var directory = framework is null ? Path.Combine(results, target) : results;
                var result = await RuntimeRunner.RunAsync(root, runtime, directory, target, secret, cancellationToken).ConfigureAwait(false);

                if (result != 0)
                {
                    status = result;
                    await Console.Error.WriteLineAsync($"Runtime {runtime} ({target}) exited with code {result}.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (IsCheckFailure(error))
            {
                status = 1;
                await Console.Error.WriteLineAsync(ReportRedaction.Mask($"Runtime {runtime} ({target}): {error.Message}", secret).AsMemory(),
                    CancellationToken.None).ConfigureAwait(false);
            }
        }

        return status;
    }

    private static async Task<string[]> SelectRuntimeFrameworksAsync(string root, string? requested, CancellationToken cancellationToken)
    {
        var frameworks = await ReadFrameworksAsync(Path.Combine(root, RuntimeProject), cancellationToken).ConfigureAwait(false);

        if (requested is null)
        {
            return frameworks;
        }

        return frameworks.Contains(requested, StringComparer.Ordinal) ? [requested]
            : throw new ArgumentException($"Unknown runtime target framework '{requested}'. Configured frameworks: {string.Join(", ", frameworks)}.", nameof(requested));
    }

    private static async Task<int> ValidatePairAsync(string root, string current, string legacy, string? requested, CancellationToken cancellationToken)
    {
        var frameworks = await SelectRuntimeFrameworksAsync(root, requested, cancellationToken).ConfigureAwait(false);
        var (manifest, images) = await RuntimeEvidence.ReadInputsAsync(root).ConfigureAwait(false);
        var revision = await GitAsync(root, "rev-parse", "HEAD").ConfigureAwait(false);
        RuntimeEvidence.RequireDirectory(current);
        RuntimeEvidence.RequireDirectory(legacy);
        var status = 0;
        foreach (var framework in frameworks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var count = await RuntimeEvidence.ValidatePairAsync(requested is null ? Path.Combine(current, framework) : current,
                    requested is null ? Path.Combine(legacy, framework) : legacy,
                    revision, manifest, images, framework).ConfigureAwait(false);
                await Console.Out.WriteLineAsync($"Accepted both clean {framework} runtime runs: {count} matching tests per runtime.".AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (IsCheckFailure(error))
            {
                status = 1;
                await Console.Error.WriteLineAsync($"Runtime evidence ({framework}): {error.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
        }

        return status;
    }

    private static async Task<int> RunTestsAsync(string root, string pass, TestSuite[] suites, string output, CancellationToken cancellationToken)
    {
        var results = NewOutput(FileSystem, output);
        var secret = suites == AzureLocalStackSuites ? RuntimeRunner.GetActivationToken("current") : null;
        foreach (var suite in suites)
        {
            var frameworks = await ReadFrameworksAsync(Path.Combine(root, suite.Project), cancellationToken).ConfigureAwait(false);
            foreach (var framework in frameworks)
            {
                await Console.Out.WriteLineAsync($"{suite.Label} ({framework})".AsMemory(), cancellationToken).ConfigureAwait(false);
                var info = ProcessRunner.Create("dotnet", root,
                [
                    "test", "--project", suite.Project, "--configuration", Configuration, "--framework", framework, "--no-build",
                    "--report-trx", "--report-trx-filename", $"{suite.ReportPrefix}-{framework}.trx", "--results-directory", results,
                    "--", .. suite.Filter, "--timeout", "10m", "--minimum-expected-tests", "1", .. HangArguments("3m"),
                ]);

                if (secret is not null)
                {
                    info.Environment["LOCALSTACK_AUTH_TOKEN"] = secret;
                }

                var result = await ProcessRunner.RunAsync(info, secret, null, echo: true, cancellationToken).ConfigureAwait(false);

                if (result.ExitCode != 0)
                {
                    return result.ExitCode;
                }
            }
        }

        return await new TestRoster(FileSystem).VerifyAsync(root, pass, results, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A test host in which no test finished for this long is taken as hung: a second process names the tests still running and
    /// ends the host. The time is longer than any test may take and shorter than the session limit, which names no test.
    /// It writes no dump, because every dump type holds the environment, which carries CI credentials, and CI uploads the results.
    /// </summary>
    internal static string[] HangArguments(string timeout) => ["--hangdump", "--hangdump-timeout", timeout, "--hangdump-type", "None"];

    private sealed record TestSuite(string Project, string Label, string ReportPrefix, string[] Filter);
}
