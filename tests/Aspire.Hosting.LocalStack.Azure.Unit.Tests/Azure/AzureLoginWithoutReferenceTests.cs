using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

[NotInParallel]
public sealed class AzureLoginWithoutReferenceTests
{
    private const string InheritedKey = "AZURE_PASSWORD";

    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task A_Program_Without_A_Reference_Loses_The_Login_Of_The_Machine_And_Nothing_Else(string backend)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        AddEmulator(builder, backend);
        var program = builder.AddExecutable("program", "not-run", ".").WithEnvironment("AZURE_CLIENT_ID", "for-the-login-of-users");
        var container = builder.AddContainer("container", "unused-image");

        var (variables, log) = await EvaluateAsync(builder, program.Resource);

        await Assert.That(variables["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("EnvironmentCredential");
        await Assert.That(variables[InheritedKey]).IsEqualTo(string.Empty);
        await Assert.That(variables["AZURE_CLIENT_ID"]).IsEqualTo("for-the-login-of-users");
        await Assert.That(variables.Keys.Where(static key => Environment.GetEnvironmentVariable(key) is null))
            .IsEquivalentTo(["AZURE_TOKEN_CREDENTIALS", "AZURE_CLIENT_ID", InheritedKey], CollectionOrdering.Any);
        await Assert.That(log).HasSingleItem();
        await Assert.That(log[0]).Contains("'program'").And.Contains("AZURE_TOKEN_CREDENTIALS");
        var inContainer = await EvaluateAsync(builder: null, container.Resource);
        await Assert.That(inContainer.Variables).IsEmpty();
    }

    [Test]
    public async Task A_Credential_That_The_AppHost_Selects_Is_The_Way_Out()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        AddEmulator(builder, "floci");
        var program = builder.AddExecutable("program", "not-run", ".").WithEnvironment("AZURE_TOKEN_CREDENTIALS", "AzureCliCredential");

        var (variables, log) = await EvaluateAsync(builder, program.Resource);

        await Assert.That(variables["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("AzureCliCredential");
        await Assert.That(log).IsEmpty();
    }

    private static void AddEmulator(IDistributedApplicationBuilder builder, string backend)
    {
        if (backend == "localstack")
        {
            builder.AddLocalStackForAzure("emulator");
        }
        else
        {
            builder.AddFlociForAzure("emulator");
        }
    }

    /// <summary>Starts the checks before the orchestrator when it gets a builder, and evaluates the program in a shell with an Azure login.</summary>
    private static async Task<Evaluation> EvaluateAsync(IDistributedApplicationBuilder? builder, IResource resource)
    {
        var previous = Environment.GetEnvironmentVariable(InheritedKey);
        Environment.SetEnvironmentVariable(InheritedKey, "of-the-shell");
        try
        {
            if (builder is not null)
            {
                await using var app = builder.Build();
                await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
                await app.Services.GetRequiredService<AzurePreOrchestratorGuard>().StartAsync(CancellationToken.None);
            }

            using var logs = new ResourceLoggerService();
            var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), resource) { Logger = logs.GetLogger(resource) };
            foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            {
                await callback.Callback(context);
            }

            logs.Complete(resource);
            var lines = new List<string>();
            await foreach (var batch in logs.WatchAsync(resource))
            {
                lines.AddRange(batch.Select(static line => line.Content));
            }

            return new Evaluation(context.EnvironmentVariables, lines);
        }
        finally
        {
            Environment.SetEnvironmentVariable(InheritedKey, previous);
        }
    }

    private sealed record Evaluation(Dictionary<string, object> Variables, List<string> Log);
}
