using System.Text;
using Amazon.Runtime;
using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;
using Aspire.Hosting.LocalStack.Internal;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel(TestLocks.Emulators)]
public sealed class StartupInitScriptTests
{
    private const string Region = "eu-central-1";
    private const string ReadyInitDir = "/etc/localstack/init/ready.d";
    private const string PassScriptName = "01-verify-email.sh";
    private const string FailScriptName = "02-fail.sh";
    private const string EmailIdentity = "no-reply@example.com";

    private const UnixFileMode ExecutableMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    [Test]
    [Timeout(300_000)]
    public async Task Ready_Stage_Script_Runs_Before_Dependents_Start(CancellationToken cancellationToken)
    {
        await VerifyReadyScriptAsync(useContainerFiles: false, "startup-init-bind-mount", cancellationToken);
        await VerifyReadyScriptAsync(useContainerFiles: true, "startup-init-container-files", cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    public async Task Failed_Ready_Script_Is_Observable(CancellationToken cancellationToken)
    {
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
        await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
        var passScript = BuildVerifyEmailScript(EmailIdentity, delaySeconds: 0);
        var failScript = "#!/bin/sh\necho 'intentional ready-stage failure' >&2\nexit 42\n";

        var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
                options => options.WithEnabled(true).WithRegion(Region).WithCredentials("test", "test")))
            .WithContainerFiles(ReadyInitDir,
            [
                new ContainerFile { Name = PassScriptName, Contents = passScript, Mode = ExecutableMode },
                new ContainerFile { Name = FailScriptName, Contents = failScript, Mode = ExecutableMode },
            ]);

        var dependent = builder.AddExecutable("dependent", ResolveShell(), AppContext.BaseDirectory, "-c", "echo dependent-ran")
            .WaitFor(localStack);

        await using var app = await builder.BuildAsync(cancellationToken);
        using var startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Aspire starts executables inside StartAsync. Observe the blocked dependency before awaiting startup.
        var startup = app.StartAsync(startupCancellation.Token);
        try
        {
            await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "startup-init-failed", cancellationToken);

            var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
            var healthEvent = await notifications.WaitForResourceAsync(localStack.Resource.Name,
                update => update.Snapshot.HealthReports.Any(report => IsFailedScriptReport(report) || report.Status == HealthStatus.Healthy),
                cancellationToken);
            await Assert.That(healthEvent.Snapshot.HealthReports).Contains(IsFailedScriptReport);
            var failingReport = healthEvent.Snapshot.HealthReports.Single(IsFailedScriptReport);
            var dependentSnapshot = notifications.TryGetCurrentState(dependent.Resource.Name, out var currentDependent)
                ? currentDependent.Snapshot
                : null;

            // The health event proves the endpoint is allocated even though AppHost startup is still pending.
            var endpoint = new Uri(localStack.GetEndpoint("http").Url);
            using var httpClient = new HttpClient { BaseAddress = endpoint };
            var initReady = await ReadJsonAsync(httpClient, cancellationToken);
            using var healthResponse = await httpClient.GetAsync(new Uri(Constants.LocalStackHealthPath, UriKind.Relative), cancellationToken);
            var healthBody = await healthResponse.Content.ReadAsStringAsync(cancellationToken);

            await TestContext.Current!.OutputWriter.WriteLineAsync(
                ($"[{runtime.Profile}] failed-ready-stage healthReport='{failingReport.Description}' dependentState={dependentSnapshot?.State?.Text} "
                + $"init={initReady.ToJsonString()} healthStatus={(int)healthResponse.StatusCode} health={healthBody}").AsMemory(),
                cancellationToken);

            await Assert.That(dependentSnapshot?.State?.Text).IsEqualTo(KnownResourceStates.Waiting);
            await Assert.That(dependentSnapshot?.ExitCode).IsNull();
            var scripts = ReadReadyScripts(initReady);
            await Assert.That(initReady["completed"]?.GetValue<bool>()).IsTrue();
            await Assert.That(scripts.Single(script => script.Name == PassScriptName).State).IsEqualTo("SUCCESSFUL");
            await Assert.That(scripts.Single(script => script.Name == FailScriptName).State).IsEqualTo("ERROR");
            await AssertVerifiedEmailIdentityAsync(endpoint, EmailIdentity, cancellationToken);
        }
        finally
        {
            await startupCancellation.CancelAsync();
            try
            {
                await startup;
            }
            catch (OperationCanceledException) when (startupCancellation.IsCancellationRequested)
            {
                await Assert.That(startup.Status).IsEqualTo(TaskStatus.Canceled);
            }
        }

        static bool IsFailedScriptReport(HealthReportSnapshot report) =>
            report.Status == HealthStatus.Unhealthy
            && report.Description?.Contains(FailScriptName, StringComparison.Ordinal) == true;
    }

    private static async Task VerifyReadyScriptAsync(bool useContainerFiles, string scenarioGroup, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("startup-init-");
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            var scriptContents = BuildVerifyEmailScript(EmailIdentity, delaySeconds: 5);

            var localStack = runtime.ConfigureContainer(builder.AddLocalStack("localstack",
                options => options.WithEnabled(true).WithRegion(Region).WithCredentials("test", "test")));

            if (useContainerFiles)
            {
                localStack.WithContainerFiles(ReadyInitDir,
                [
                    new ContainerFile { Name = PassScriptName, Contents = scriptContents, Mode = ExecutableMode },
                ]);
            }
            else
            {
                var scriptPath = Path.Combine(directory.FullName, PassScriptName);
                await File.WriteAllTextAsync(scriptPath, scriptContents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(scriptPath, ExecutableMode);
                }

                localStack.WithBindMount(scriptPath, $"{ReadyInitDir}/{PassScriptName}", isReadOnly: true);
            }

            // Observe init before launching the SDK read, so the slower SDK startup cannot hide early release.
            var dependentCommand = $$"""
                set -eu
                init=$(curl --disable --silent --max-time 5 "$AWS_ENDPOINT_URL{{Constants.LocalStackReadyInitPath}}")
                printf '%s\n' "$init"
                exec dotnet "$1" --check-ses-identity "$2"
                """;
            var dependent = builder.AddExecutable("dependent", ResolveShell(), directory.FullName,
                    "-c", dependentCommand, "--", TestPaths.Get("ProbeAssemblyPath"), EmailIdentity)
                .WaitFor(localStack);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, scenarioGroup, cancellationToken);

            var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
            var dependentResult = await notifications.WaitForResourceAsync(dependent.Resource.Name,
                update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
                cancellationToken);

            var dependentLines = await ReadLogLinesAsync(app, dependent.Resource, cancellationToken);
            var mode = useContainerFiles ? "WithContainerFiles" : "WithBindMount";
            await TestContext.Current!.OutputWriter.WriteLineAsync(
                $"[{runtime.Profile}] {mode}: dependent exit={dependentResult.Snapshot.ExitCode}; output={string.Join(" | ", dependentLines)}".AsMemory(),
                cancellationToken);

            var dependentInit = ParseInitJson(dependentLines.Single(line => line.Contains("\"completed\"", StringComparison.Ordinal)));
            await Assert.That(dependentInit["completed"]?.GetValue<bool>()).IsTrue();
            await Assert.That(ReadReadyScripts(dependentInit).Single(script => script.Name == PassScriptName).State).IsEqualTo("SUCCESSFUL");
            await Assert.That(dependentLines).Contains(line => line.EndsWith($" found:{EmailIdentity}", StringComparison.Ordinal));
            await Assert.That(dependentResult.Snapshot.ExitCode).IsEqualTo(0);
            await AssertVerifiedEmailIdentityAsync(app.GetEndpoint(localStack.Resource.Name, "http"), EmailIdentity, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string ResolveShell() =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
            : "/bin/sh";

    private static string BuildVerifyEmailScript(string emailAddress, int delaySeconds)
    {
        var delay = delaySeconds > 0 ? $"sleep {delaySeconds.ToString(CultureInfo.InvariantCulture)}\n" : string.Empty;
        return $"#!/bin/sh\nset -eu\n{delay}awslocal --region {Region} ses verify-email-identity --email-address {emailAddress}\n";
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(new Uri(Constants.LocalStackReadyInitPath, UriKind.Relative), cancellationToken);
        await Assert.That(response.IsSuccessStatusCode).IsTrue();
        return await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken)
            ?? throw new InvalidOperationException($"The {Constants.LocalStackReadyInitPath} endpoint returned an empty body.");
    }

    private static JsonNode ParseInitJson(string logLine)
    {
        var jsonStart = logLine.IndexOf('{', StringComparison.Ordinal);

        if (jsonStart < 0)
        {
            throw new InvalidOperationException($"Dependent log line did not contain JSON: {logLine}");
        }

        return JsonNode.Parse(logLine[jsonStart..])
            ?? throw new InvalidOperationException($"Dependent log line contained null JSON: {logLine}");
    }

    private static List<ReadyScriptStatus> ReadReadyScripts(JsonNode initReady)
    {
        var scripts = initReady["scripts"]?.AsArray()
            ?? throw new InvalidOperationException($"The {Constants.LocalStackReadyInitPath} response did not contain a 'scripts' array: {initReady.ToJsonString()}");
        return
        [
            .. scripts.Select(node => new ReadyScriptStatus(
                node?["name"]?.GetValue<string>() ?? string.Empty,
                node?["state"]?.GetValue<string>() ?? string.Empty)),
        ];
    }

    private static async Task AssertVerifiedEmailIdentityAsync(Uri endpoint, string expectedEmail, CancellationToken cancellationToken)
    {
        using var registration = EmulatorEgressGuard.Allow(endpoint);
        using var sesClient = new AmazonSimpleEmailServiceClient(
            new BasicAWSCredentials("test", "test"),
            new AmazonSimpleEmailServiceConfig
            {
                ServiceURL = endpoint.ToString(),
                AuthenticationRegion = Region,
                MaxErrorRetry = 0,
            });
        var response = await sesClient.ListIdentitiesAsync(
            new ListIdentitiesRequest { IdentityType = IdentityType.EmailAddress },
            cancellationToken);
        await Assert.That(response.Identities).Contains(expectedEmail);
    }

    private static async Task<List<string>> ReadLogLinesAsync(DistributedApplication app, IResource resource, CancellationToken cancellationToken)
    {
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        List<string> lines = [];
        await foreach (var batch in logs.GetAllAsync(resource).WithCancellation(cancellationToken))
        {
            lines.AddRange(batch.Select(static line => line.Content));
        }

        return lines;
    }

    private sealed record ReadyScriptStatus(string Name, string State);
}
