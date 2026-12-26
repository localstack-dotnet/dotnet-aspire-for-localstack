using System.Net.Http.Headers;
using Aspire.Hosting.Azure;
using Aspire.Hosting.Testing;
using NSubstitute;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

[NotInParallel("IntegrationTests")]
public sealed class FlociAzureCommandsTests
{
    [Test]
    public async Task The_Commands_Work_With_What_Is_Inside()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var builder = await FlociAzureGoAppTests.CreateAppHostAsync(timeout.Token);
        var emulator = builder.AddFlociForAzure("azure");
        await UseTheCommandsAsync(builder, emulator.Resource, builder.AddAzureStorage("storage").Resource, takesAnyName: true, timeout.Token);
    }

    internal static async Task UseTheCommandsAsync(IDistributedApplicationTestingBuilder builder, IAzureEmulatorBackend emulator, AzureStorageResource storage, bool takesAnyName, CancellationToken ct)
    {
        var person = Substitute.For<IInteractionService>();
        person.IsAvailable.Returns(true);
        person.PromptConfirmationAsync(default!, default!, default, ct).ReturnsForAnyArgs(InteractionResult.Ok(false), InteractionResult.Ok(true));
        builder.Services.AddSingleton(person);
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceAsync(storage.Name, KnownResourceStates.Running, ct);
        var account = storage.Outputs["name"]!.ToString()!;
        var (queue, container) = ($"{account}/orders", $"{account}/uploads");

        await AssertSucceedsAsync("azure", "create-queue", ("account", account), ("name", "orders"));
        await AssertSucceedsAsync("azure-queues", "send-message", ("queue", queue), ("message", "<for Functions> ğüşİ"));
        await AssertSucceedsAsync("azure-queues", "send-message", ("queue", queue), ("message", "<as it is> ğüşİ"), ("base64", "false"));
        await AssertHoldsBothAsync();
        await AssertHoldsBothAsync();

        var declined = await RunAsync("azure-queues", "empty-queue", ("queue", queue));
        await Assert.That(declined.Canceled).IsTrue();
        await AssertHoldsBothAsync();
        await AssertSucceedsAsync("azure-queues", "empty-queue", ("queue", queue));

        // An unescaped name would end at the '#', and the request would delete the queue 'orders'.
        var created = await RunAsync("azure", "create-queue", ("account", account), ("name", "orders#1"));
        await Assert.That(created.Success).IsEqualTo(takesAnyName);
        var emptied = await RunAsync("azure-queues", "empty-queue", ("queue", $"{queue}#1"));
        await Assert.That(emptied.Success).IsEqualTo(takesAnyName);
        var left = await RunAsync("azure-queues", "look-at-messages", ("queue", queue));
        await Assert.That(left.Data?.Value).StartsWith($"{queue} holds 0 messages.");

        await AssertSucceedsAsync("azure", "create-container", ("account", account), ("name", "uploads"));
        await AssertSucceedsAsync("azure-blobs", "upload", ("container", container), ("text", "hello"), ("name", "notes/to do.txt"));
        var uploaded = await ReadBlobAsync("uploads/notes/to%20do.txt");
        await Assert.That(uploaded).IsEqualTo("hello");

        // Refused by the package. A refusal of the emulator has another message.
        var refused = await RunAsync("azure", "create-queue", ("account", "another"), ("name", "orders"));
        await Assert.That(refused.Success).IsFalse();
        await Assert.That(refused.Message).DoesNotContain("The emulator");

        async Task AssertSucceedsAsync(string resource, string command, params (string Name, string Value)[] arguments)
        {
            var result = await RunAsync(resource, command, arguments);
            await Assert.That(result.Success).IsTrue().Because(command);
        }

        async Task AssertHoldsBothAsync()
        {
            var looked = await RunAsync("azure-queues", "look-at-messages", ("queue", queue));
            await Assert.That(looked.Data?.Value).StartsWith($"{queue} holds 2 messages.").And.Contains($"decoded from Base64{Environment.NewLine}<for Functions> ğüşİ").And.Contains("<as it is> ğüşİ");
        }

        Task<ExecuteCommandResult> RunAsync(string resource, string command, params (string Name, string Value)[] arguments) =>
            app.Services.GetRequiredService<ResourceCommandService>().ExecuteCommandAsync(resource, command,
                new InteractionInputCollection([.. arguments.Select(static argument => new InteractionInput { Name = argument.Name, InputType = InputType.Text, Value = argument.Value })]), ct);

        async Task<string> ReadBlobAsync(string path)
        {
            using var client = await emulator.ConnectAsync(app.Services.GetRequiredService<IHttpClientFactory>(), ct);
            var (address, token) = await AzureInventory.FindServiceAsync(client, emulator, account, "blob", ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{address}/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("x-ms-version", AdoptedStorageChildHealthCheck.StorageApiVersion);
            using var answer = await client.SendAsync(request, ct);
            return await answer.Content.ReadAsStringAsync(ct);
        }
    }
}
