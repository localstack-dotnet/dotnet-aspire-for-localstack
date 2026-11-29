using System.Diagnostics;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.Runtime;
using InvalidOperationException = System.InvalidOperationException;

namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

[NotInParallel("IntegrationTests")]
public class PersistentLifetimeTests
{
    [Test]
    [Timeout(240_000)]
    public async Task Persistent_Emulator_Keeps_Its_Host_Port_Across_Two_AppHost_Runs(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("localstack-restart-");
        var name = "restart-" + Guid.NewGuid().ToString("N");
        try
        {
            var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cancellationToken);
            var secrets = Path.Combine(directory.FullName, "secrets.json");
            var first = await RunAppHostAsync(runtime, name, secrets, createStack: true, cancellationToken);
            await Assert.That(first.Port).IsNotEqualTo(4566);
            await Assert.That(File.Exists(secrets)).IsTrue();
            var persistedPort = await ReadPersistedPortAsync(secrets, name, cancellationToken);
            await Assert.That(persistedPort).IsEqualTo(first.Port);

            var second = await RunAppHostAsync(runtime, name, secrets, createStack: false, cancellationToken);

            await Assert.That(second.Port).IsEqualTo(first.Port);
            await Assert.That(second.ContainerId).IsEqualTo(first.ContainerId);
            await Assert.That(second.StackId).IsEqualTo(first.StackId);
        }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var id = await DockerAsync(["ps", "-aq", "--filter", $"name=^/{name}$"], cleanup.Token);
                if (id.Length > 0)
                {
                    await DockerAsync(["rm", "--force", "--volumes", id], cleanup.Token);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }

    private static async Task<(int Port, string ContainerId, string StackId)> RunAppHostAsync(RuntimeTestConfiguration runtime,
        string name, string secrets, bool createStack, CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
                [.. runtime.CreateAppHostArguments(), $"ASPIRE_SECRETS_FILE={secrets}"], cancellationToken);
        builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
        var localStack = runtime.ConfigureContainer(builder.AddLocalStack(name,
                options => options.WithEnabled(true).WithRegion("us-east-1").WithCredentials("test", "test")))
            .WithContainerName(name).WithLifetime(ContainerLifetime.Persistent);
        if (createStack)
        {
            await runtime.WriteImageReceiptAsync(localStack.Resource, "persistent-restart", runtime.OutputDirectory, cancellationToken);
        }

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(name, cancellationToken);
        var id = healthy.Snapshot.Properties.Single(property => property.Name == "container.id").Value as string
            ?? throw new InvalidOperationException("The healthy emulator did not have a container ID.");
        var endpoint = app.GetEndpoint(name, "http");
        using var client = new AmazonCloudFormationClient(new BasicAWSCredentials("test", "test"), new AmazonCloudFormationConfig
        {
            ServiceURL = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", endpoint.Port).Uri.AbsoluteUri,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
        var stackId = await ReadStackAsync(client, name, createStack, cancellationToken);
        return (endpoint.Port, id, stackId);
    }

    private static async Task<string> ReadStackAsync(AmazonCloudFormationClient client, string name, bool createStack,
        CancellationToken cancellationToken)
    {
        if (createStack)
        {
            var response = await client.CreateStackAsync(new CreateStackRequest
            {
                StackName = name,
                TemplateBody = """{"Resources":{"Marker":{"Type":"AWS::SQS::Queue"}}}""",
            }, cancellationToken);
            return response.StackId ?? throw new InvalidOperationException("Stack creation returned no ID.");
        }

        var observed = await client.DescribeStacksAsync(new DescribeStacksRequest { StackName = name }, cancellationToken);
        var stack = observed.Stacks.Single();
        await Assert.That(stack.StackName).IsEqualTo(name);
        await Assert.That(stack.StackStatus.Value).IsEqualTo("CREATE_COMPLETE");
        return stack.StackId ?? throw new InvalidOperationException("The existing stack did not have an ID.");
    }

    private static async Task<int> ReadPersistedPortAsync(string secrets, string name, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(secrets);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return int.Parse(document.RootElement.GetProperty($"Resources:{name}:http:port").GetString()!, CultureInfo.InvariantCulture);
    }

    private static async Task<string> DockerAsync(string[] args, CancellationToken cancellationToken)
    {
        var command = new ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            command.ArgumentList.Add(arg);
        }
        using var docker = Process.Start(command) ?? throw new InvalidOperationException("Could not start Docker.");
        try
        {
            var output = docker.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = docker.StandardError.ReadToEndAsync(cancellationToken);
            await docker.WaitForExitAsync(cancellationToken);
            await error;
            if (docker.ExitCode != 0)
            {
                throw new InvalidOperationException($"Docker cleanup command '{args[0]}' failed with exit code {docker.ExitCode}.");
            }
            return (await output).Trim();
        }
        finally
        {
            if (!docker.HasExited)
            {
                docker.Kill();
                await docker.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
