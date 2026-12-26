using System.Reflection;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

/// <summary>
/// Programs that are not written in .NET. They get no setting of their own, so each one shows what its SDK makes of the
/// settings that the package writes for every program of the AppHost.
/// </summary>
[NotInParallel(["IntegrationTests", "ambient-identity"])]
public sealed class OtherLanguageProgramTests
{
    private const string Region = "eu-central-1";
    private const string Download = "download";

    [Test]
    [Timeout(300_000)]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task Python_And_The_Aws_Cli_Reach_The_Emulator(string emulatorName, CancellationToken cancellationToken)
    {
        // boto3 and the AWS CLI stop at a profile with an empty name, so they need one that exists.
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);

        // boto3 reads only this region setting, so a value from the shell must not decide.
        const string regionKey = "AWS_DEFAULT_REGION";
        var previous = Environment.GetEnvironmentVariable(regionKey);
        Environment.SetEnvironmentVariable(regionKey, "ap-south-1");
        try
        {
            await RunAsync(emulatorName, (builder, emulator, directory) =>
            {
                CopyFiles(FixturePath("OtherLanguageFixturePath", "python-sdk"), directory);
                var install = AddProgram(builder, Download, "python3", directory,
                    "-m", "pip", "install", "--quiet", "--disable-pip-version-check", "--require-hashes", "--only-binary=:all:", "--target", "packages", "-r", "requirements.txt");
                var python = AddProgram(builder, "python", "python3", directory, "create_queue.py", "from-python", "test")
                    .WithEnvironment("PYTHONPATH", Path.Combine(directory, "packages"))
                    .WaitForCompletion(install).WaitFor(emulator);

                // The AWS CLI cannot check where it is about to send, and version 1 calls real AWS for SQS whatever AWS_ENDPOINT_URL
                // says (https://github.com/aws/aws-cli/issues/8737). The closed proxy stops that: real AWS is HTTPS, the emulator is not.
                var cli = AddProgram(builder, "aws-cli", "aws", directory, "sqs", "create-queue", "--queue-name", "from-aws-cli")
                    .WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1").WaitForCompletion(python);
                return [install.Resource, python.Resource, cli.Resource];
            }, ["from-python", "from-aws-cli"], cancellationToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable(regionKey, previous);
        }
    }

    [Test]
    [Timeout(300_000)]
    [Arguments(ProbeScenario.LocalStackName)]
    [Arguments(ProbeScenario.FlociName)]
    public async Task Python_App_Uses_The_Emulator_Beside_A_Profile_In_The_Shell(string emulatorName, CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        await RunAsync(emulatorName, AddPythonApp, ["from-python-app"], cancellationToken, scenarioGroup: "python-app");
    }

    [Test]
    [Timeout(300_000)]
    public async Task A_Program_That_Names_A_Profile_Of_The_Developer_Stops(CancellationToken cancellationToken)
    {
        // The profile exists in the files of the shell. With them, the program would take its key.
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        await RunAsync(ProbeScenario.FlociName, (builder, emulator, directory) =>
            [AddProgram(builder, "aws-cli", "aws", directory, "sqs", "list-queues", "--profile", AmbientIdentity.ProfileName)
                .WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1").WaitFor(emulator).Resource],
            [], cancellationToken, expectedError: $"The config profile ({AmbientIdentity.ProfileName}) could not be found");
    }

    [Test]
    [Timeout(300_000)]
    public async Task Go_App_Uses_The_Emulator_Beside_A_Profile_In_The_Shell(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        await RunAsync(ProbeScenario.FlociName, (builder, emulator, directory) =>
        {
            CopyFiles(FixturePath("OtherLanguageFixturePath", "go-sdk"), directory);
            var app = builder.AddGoApp("go-app", directory).WithAppArgs("from-go-app", "test").WaitFor(emulator);
            KeepActivationTokenAway(builder);
            return [app.Resource];
        }, ["from-go-app"], cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    public async Task JavaScript_Takes_No_Keys_From_A_Profile_In_The_Shell(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);
        await RunAsync(ProbeScenario.FlociName, (builder, emulator, directory) =>
        {
            CopyFiles(FixturePath("SqsJsSdkFixturePath"), directory);
            CopyFiles(FixturePath("OtherLanguageFixturePath", "js-sdk"), directory);
            var install = AddProgram(builder, Download, "npm", directory, "ci", "--ignore-scripts", "--no-audit", "--no-fund");

            // The JavaScript SDK prefers a selected profile over keys in the environment.
            var program = AddProgram(builder, "javascript", "node", directory, "create-queue.mjs", "from-javascript", "test")
                .WaitForCompletion(install).WaitFor(emulator);
            return [install.Resource, program.Resource];
        }, ["from-javascript"], cancellationToken);
    }

    [Test]
    [Timeout(300_000)]
    public async Task JavaScript_App_Takes_No_Keys_From_A_Profile_In_Its_Env_File(CancellationToken cancellationToken)
    {
        using var ambient = await AmbientIdentity.ApplyAsync(cancellationToken);

        // The profile exists on the machine, and only the app selects it.
        Environment.SetEnvironmentVariable("AWS_PROFILE", null);
        await RunAsync(ProbeScenario.FlociName, (builder, emulator, directory) =>
        {
            CopyFiles(FixturePath("SqsJsSdkFixturePath"), directory);
            CopyFiles(FixturePath("OtherLanguageFixturePath", "js-sdk"), directory);
            var app = builder.AddNodeApp("node-app", directory, "create-queue.mjs")
                .WithNpm(installCommand: "ci", installArgs: ["--ignore-scripts", "--no-audit", "--no-fund"])
                .WithArgs("from-node-app", "test").WaitFor(emulator);
            KeepActivationTokenAway(builder);
            return [app.Resource];
        }, ["from-node-app"], cancellationToken, envFile: $"AWS_PROFILE={AmbientIdentity.ProfileName}");
    }

    private static async Task RunAsync(string emulatorName,
        Func<IDistributedApplicationBuilder, IResourceBuilder<ContainerResource>, string, IReadOnlyList<ExecutableResource>> addPrograms,
        string[] expectedQueues, CancellationToken cancellationToken, string? envFile = null, string? expectedError = null,
        string scenarioGroup = "other-languages")
    {
        var directory = Directory.CreateTempSubdirectory("other-language-");
        try
        {
            if (envFile is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, ".env"), envFile, cancellationToken);
            }

            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            await using var builder = await runtime.CreateTestAppHostAsync(cancellationToken);
            var programs = addPrograms(builder, runtime.AddEmulator(builder, emulatorName, emulatorName, Region), directory.FullName);
            await using var app = await builder.BuildAsync(cancellationToken);
            await ProbeScenario.StartAndRecordImageAsync(app, scenarioGroup, cancellationToken);

            foreach (var program in programs)
            {
                var ended = await app.ResourceNotifications.WaitForResourceAsync(program.Name,
                    static update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text, StringComparer.Ordinal), cancellationToken);

                if (expectedError is not null)
                {
                    await AssertStoppedAsync(app, program, ended.Snapshot.ExitCode, expectedError, cancellationToken);
                    continue;
                }

                await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0).Because(program.Name == Download
                    ? "the packages of the test program have to be downloaded first. Python with pip or npm is missing on this machine, or the network or the package index does not answer. This is not the package under test"
                    : $"'{program.Name}' has to succeed, and its state is {ended.Snapshot.State?.Text}");
            }

            var endpoint = ProbeScenario.GetEmulatorEndpoint(app);
            using var egress = EmulatorEgressGuard.Allow(endpoint);
            using var sqs = LocalStackTestHelpers.CreateSqsClient(endpoint.ToString(), Region);
            var queues = await sqs.ListQueuesAsync(new ListQueuesRequest(), cancellationToken);
            await Assert.That(queues.QueueUrls.Select(static url => url.Split('/')[^1])).IsEquivalentTo(expectedQueues, CollectionOrdering.Any);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task AssertStoppedAsync(
        DistributedApplication app, ExecutableResource program, int? exitCode, string expectedError, CancellationToken cancellationToken)
    {
        await Assert.That(exitCode).IsNotNull().And.IsNotEqualTo(0);
        var log = app.Services.GetRequiredService<ResourceLoggerService>().GetAllAsync(program);
        var printed = await log.AnyAsync(batch => batch.Any(line => line.Content.Contains(expectedError, StringComparison.Ordinal)), cancellationToken);
        await Assert.That(printed).IsTrue().Because($"'{program.Name}' has to stop with \"{expectedError}\"");
    }

    /// <summary>Aspire creates the virtual environment and installs requirements.txt itself.</summary>
    private static IReadOnlyList<ExecutableResource> AddPythonApp(
        IDistributedApplicationBuilder builder, IResourceBuilder<ContainerResource> emulator, string directory)
    {
        CopyFiles(FixturePath("OtherLanguageFixturePath", "python-sdk"), directory);
        var app = builder.AddPythonApp("python-app", directory, "create_queue.py").WithArgs("from-python-app", "test").WaitFor(emulator);
        KeepActivationTokenAway(builder);
        return [app.Resource];
    }

    /// <summary>A program that runs once. It uses packages of third parties, so it does not inherit the activation token.</summary>
    private static IResourceBuilder<ExecutableResource> AddProgram(
        IDistributedApplicationBuilder builder, string name, string command, string directory, params string[] arguments) =>
        builder.AddExecutable(name, command, directory, arguments).WithEnvironment("LOCALSTACK_AUTH_TOKEN", string.Empty);

    /// <summary>The same for the programs that Aspire adds itself, such as an installer.</summary>
    private static void KeepActivationTokenAway(IDistributedApplicationBuilder builder)
    {
        foreach (var program in builder.Resources.OfType<ExecutableResource>().ToArray())
        {
            builder.CreateResourceBuilder(program).WithEnvironment("LOCALSTACK_AUTH_TOKEN", string.Empty);
        }
    }

    private static string FixturePath(string metadataKey, string folder = "") =>
        Path.Combine(typeof(OtherLanguageProgramTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == metadataKey).Value ?? throw new InvalidOperationException($"{metadataKey} is missing."), folder);

    private static void CopyFiles(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }
}
