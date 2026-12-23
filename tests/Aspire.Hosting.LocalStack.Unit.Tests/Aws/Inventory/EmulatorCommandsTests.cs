using Aspire.Hosting.LocalStack.Aws.Inventory;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Inventory;

public class EmulatorCommandsTests
{
    private const string Content = "never-in-a-log-7f3a";

    [Test]
    [Timeout(60_000)]
    public async Task Content_Goes_Into_The_Answer_And_Never_Into_A_Log(CancellationToken cancellationToken)
    {
        await using var app = await EmulatorInventoryRowsTests.StartAsync(static (path, body, _) => (path, body) switch
        {
            ("/_localstack/health", _) => EmulatorInventoryRowsTests.Answer("""{"services":{"sqs":"running"}}"""),
            (_, "{}") => EmulatorInventoryRowsTests.Answer("""{"QueueUrls":["http://localhost/000000000000/orders"]}"""),
            _ when body.Contains("MessageBody", StringComparison.Ordinal) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($"refused {Content}") }),
            _ => EmulatorInventoryRowsTests.Answer("""{"QueueUrl":"http://localhost/000000000000/orders"}"""),
        }, cancellationToken);

        var result = await RunAsync(app, "sqs", "send-message", cancellationToken, ("queue", "orders"), ("message", Content));

        await Assert.That(result.Success).IsFalse();
        await Assert.That(result.Message).IsEqualTo("The emulator refused it with status 400.");
        await Assert.That(result.Data!.Value).IsEqualTo($"refused {Content}");
        var logs = await AutoWireTestHost.ReadLogsAsync(app, Row(app, "sqs"));
        await Assert.That(logs).Contains(static line => line.Contains("status 400", StringComparison.Ordinal)).And.DoesNotContain(static line => line.Contains(Content, StringComparison.Ordinal));
    }

    [Test]
    [Timeout(60_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Long_Result_Is_Cut_And_A_Failed_Function_Is_A_Failed_Command(bool functionFails, CancellationToken cancellationToken)
    {
        await using var app = await EmulatorInventoryRowsTests.StartAsync((path, _, _) =>
        {
            if (!path.EndsWith("/invocations", StringComparison.Ordinal))
            {
                return EmulatorInventoryRowsTests.Answer(path is "/_localstack/health" ? """{"services":{"lambda":"running"}}""" : """{"Functions":[{"FunctionName":"resize","FunctionArn":"arn:aws:lambda:us-east-1:000000000000:function:resize"}]}""");
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 10_001)) };
            if (functionFails)
            {
                response.Headers.Add("X-Amz-Function-Error", "Unhandled");
            }

            return Task.FromResult(response);
        }, cancellationToken);

        var result = await RunAsync(app, "lambda", "invoke", cancellationToken, ("function", "resize"));

        await Assert.That(result.Success).IsEqualTo(!functionFails);
        await Assert.That(result.Data!.Value).IsEqualTo($"{new string('x', 10_000)}\n(cut here: 10000 of 10001 characters)");
    }

    private static EmulatorServiceRow Row(DistributedApplication app, string service) =>
        app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<EmulatorServiceRow>().Single(row => row.Service.Key == service);

    private static Task<ExecuteCommandResult> RunAsync(DistributedApplication app, string service, string command, CancellationToken cancellationToken, params (string Name, string Value)[] arguments) =>
        app.Services.GetRequiredService<ResourceCommandService>().ExecuteCommandAsync(Row(app, service), command,
            new InteractionInputCollection([.. arguments.Select(static argument => new InteractionInput { Name = argument.Name, InputType = InputType.Text, Value = argument.Value })]), cancellationToken);
}
