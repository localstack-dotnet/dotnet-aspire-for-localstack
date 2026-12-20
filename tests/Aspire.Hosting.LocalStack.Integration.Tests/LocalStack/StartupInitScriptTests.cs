using Amazon.Runtime;
using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class StartupInitScriptTests
{
    private const string Region = "eu-central-1";
    private const string ReadyInitDir = "/etc/localstack/init/ready.d";
    private const string ReadyInitPath = "/_localstack/init/ready";
    private const string HealthPath = "/_localstack/health";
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

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "startup-init-failed", cancellationToken);

        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        await notifications.WaitForResourceHealthyAsync(localStack.Resource.Name, cancellationToken);
        using var httpClient = app.CreateHttpClient(localStack.Resource.Name, "http");
        var initReady = await WaitForReadyStageCompletedAsync(httpClient, cancellationToken);
        var healthResponse = await httpClient.GetAsync(new Uri(HealthPath, UriKind.Relative), cancellationToken);
        var healthBody = await healthResponse.Content.ReadAsStringAsync(cancellationToken);

        var scripts = ReadReadyScripts(initReady);
        var completed = initReady["completed"]?.GetValue<bool>() ?? false;
        var allSucceeded = completed && scripts.Count > 0 && scripts.All(script => string.Equals(script.State, "SUCCESSFUL", StringComparison.OrdinalIgnoreCase));

        await TestContext.Current!.OutputWriter.WriteLineAsync(
            $"[{runtime.Profile}] failed-ready-stage init={initReady.ToJsonString()} healthStatus={(int)healthResponse.StatusCode} health={healthBody}".AsMemory(),
            cancellationToken);

        await Assert.That(completed).IsTrue();
        await Assert.That(scripts.Single(script => script.Name == PassScriptName).State).IsEqualTo("SUCCESSFUL");
        await Assert.That(scripts.Single(script => script.Name == FailScriptName).State).IsEqualTo("ERROR");
        await Assert.That(allSucceeded).IsFalse();
        await AssertVerifiedEmailIdentityAsync(app.GetEndpoint(localStack.Resource.Name, "http"), EmailIdentity, cancellationToken);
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
                await File.WriteAllTextAsync(scriptPath, scriptContents, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(scriptPath, ExecutableMode);
                }

                localStack.WithBindMount(scriptPath, $"{ReadyInitDir}/{PassScriptName}", isReadOnly: true);
            }

            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
                : "/bin/sh";
            // Record /_localstack/init/ready from the dependent itself the moment Aspire allows it to start.
            const string dependentCommand = "curl --disable --silent --max-time 5 \"$AWS_ENDPOINT_URL/_localstack/init/ready\" || echo 'curl-failed'";
            var dependent = builder.AddExecutable("dependent", shell, directory.FullName, "-c", dependentCommand)
                .WaitFor(localStack);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await runtime.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, scenarioGroup, cancellationToken);

            using var observerClient = app.CreateHttpClient(localStack.Resource.Name, "http");
            var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
            var (firstHealthyAt, initAtFirstHealthy) = await WaitForFirstHealthyAndObserveInitAsync(notifications, observerClient, localStack.Resource.Name, cancellationToken);

            var dependentResult = await notifications.WaitForResourceAsync(dependent.Resource.Name,
                update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
                cancellationToken);
            var dependentExitedAt = DateTimeOffset.UtcNow;
            await Assert.That(dependentResult.Snapshot.ExitCode).IsEqualTo(0);

            var initAtDependentStart = await ReadAllLogsAsync(app, dependent.Resource, cancellationToken);
            var completedInit = await WaitForReadyStageCompletedAsync(observerClient, cancellationToken);
            var completedAt = DateTimeOffset.UtcNow;
            var scripts = ReadReadyScripts(completedInit);

            var mode = useContainerFiles ? "WithContainerFiles" : "WithBindMount";
            await TestContext.Current!.OutputWriter.WriteLineAsync(
                ($"[{runtime.Profile}] {mode}: firstHealthyAt={firstHealthyAt:O}, dependentExitedAt={dependentExitedAt:O}, initCompletedAt={completedAt:O}, "
                + $"initAtFirstHealthy={initAtFirstHealthy ?? "<unavailable>"}, initAtDependentStart={initAtDependentStart}, "
                + $"completedInit={completedInit.ToJsonString()}").AsMemory(),
                cancellationToken);

            await Assert.That(completedInit["completed"]?.GetValue<bool>()).IsTrue();
            await Assert.That(scripts.Single(script => script.Name == PassScriptName).State).IsEqualTo("SUCCESSFUL");
            await AssertVerifiedEmailIdentityAsync(app.GetEndpoint(localStack.Resource.Name, "http"), EmailIdentity, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string BuildVerifyEmailScript(string emailAddress, int delaySeconds)
    {
        var delay = delaySeconds > 0 ? $"sleep {delaySeconds.ToString(CultureInfo.InvariantCulture)}\n" : string.Empty;
        return $"#!/bin/sh\nset -eu\n{delay}awslocal --region {Region} ses verify-email-identity --email-address {emailAddress}\n";
    }

    private static async Task<(DateTimeOffset HealthyAt, string? InitJson)> WaitForFirstHealthyAndObserveInitAsync(
        ResourceNotificationService notifications, HttpClient httpClient, string resourceName, CancellationToken cancellationToken)
    {
        await notifications.WaitForResourceHealthyAsync(resourceName, cancellationToken);
        var healthyAt = DateTimeOffset.UtcNow;
        var initJson = await TryReadJsonStringAsync(httpClient, ReadyInitPath, cancellationToken);
        return (healthyAt, initJson);
    }

    private static async Task<string?> TryReadJsonStringAsync(HttpClient httpClient, string relativePath, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(new Uri(relativePath, UriKind.Relative), cancellationToken);
            return $"{(int)response.StatusCode}:{await response.Content.ReadAsStringAsync(cancellationToken)}";
        }
        catch (HttpRequestException ex)
        {
            return $"http-error:{ex.Message}";
        }
    }

    private static async Task<JsonNode> WaitForReadyStageCompletedAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        do
        {
            using var response = await httpClient.GetAsync(new Uri(ReadyInitPath, UriKind.Relative), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var node = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);
                if (node?["completed"]?.GetValue<bool>() == true)
                {
                    return node;
                }
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));

        throw new InvalidOperationException($"The {ReadyInitPath} endpoint did not report completion before cancellation.");
    }

    private static List<ReadyScriptStatus> ReadReadyScripts(JsonNode initReady)
    {
        var scripts = initReady["scripts"]?.AsArray()
            ?? throw new InvalidOperationException($"The {ReadyInitPath} response did not contain a 'scripts' array: {initReady.ToJsonString()}");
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

    private static async Task<string> ReadAllLogsAsync(DistributedApplication app, IResource resource, CancellationToken cancellationToken)
    {
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        List<string> lines = [];
        await foreach (var batch in logs.GetAllAsync(resource).WithCancellation(cancellationToken))
        {
            lines.AddRange(batch.Select(static line => line.Content));
        }

        return string.Join(" | ", lines);
    }

    private sealed record ReadyScriptStatus(string Name, string State);
}
