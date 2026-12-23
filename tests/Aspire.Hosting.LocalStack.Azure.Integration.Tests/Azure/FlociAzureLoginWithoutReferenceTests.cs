using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

[NotInParallel("IntegrationTests")]
public class FlociAzureLoginWithoutReferenceTests
{
    /// <summary>The program uses DefaultAzureCredential and finds an <c>az</c> command. Without our settings it starts that command for a real token.</summary>
    [Test]
    public async Task A_Program_Without_A_Reference_Does_Not_Start_The_Azure_Command_Line()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("azure-login-");
        try
        {
            var azWasStarted = Path.Combine(directory.FullName, "az-started");
            var path = await AzureDockerProcess.CreateDecoyAzCliDirectoryAsync(directory.FullName, azWasStarted, ct);
            await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Azure_Integration_AppHost>(
                new DistributedApplicationTestingBuilderOptions { EnableDashboard = false }, [], ct);
            builder.AddFlociForAzure("floci-azure");
            var workload = Path.Combine(AzureDockerProcess.LocateWorkloadOutputDirectory(), "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll");
            var program = builder.AddExecutable("program", "dotnet", directory.FullName, workload)
                .WithEnvironment("ConnectionStrings__blobs", "https://127.0.0.1:1/account")
                .WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1")
                .WithEnvironment("PATH", string.Join(Path.PathSeparator, path, Environment.GetEnvironmentVariable("PATH")));

            await using var app = await builder.BuildAsync(ct);
            await app.StartAsync(ct);
            var ended = await app.ResourceNotifications.WaitForResourceAsync(program.Resource.Name, static update => update.Snapshot.ExitCode is not null, ct);

            await Assert.That(ended.Snapshot.ExitCode).IsNotEqualTo(0);
            await Assert.That(File.Exists(azWasStarted)).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
