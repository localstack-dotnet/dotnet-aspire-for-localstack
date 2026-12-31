using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Inventory;

public sealed class EmulatorInventoryRowsTests
{
    private const string Health = """{"services":{"dynamodb":"available","sns":"running","sqs":"running"}}""";
    private const string OneTopic = "<r><member><TopicArn>arn:aws:sns:us-east-1:000000000000:order-events</TopicArn></member></r>";

    [Test]
    [Timeout(60_000)]
    public async Task A_Service_That_Fails_Says_So_And_A_Service_That_Does_Not_Run_Is_Not_Asked(CancellationToken cancellationToken)
    {
        List<string> asked = [];
        await using var app = await StartAsync((path, body, _) =>
        {
            asked.Add(path + body);
            return (path, body) switch
            {
                ("/_localstack/health", _) => Answer(Health),
                (_, ['A', ..]) => Answer(OneTopic),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            };
        }, cancellationToken);
        using var rows = Rows(app);

        await rows.RefreshAsync(Emulator(app), cancellationToken);

        await Assert.That(Shown(app)).IsEquivalentTo(
        [
            "localstack-sns: 1 topic in us-east-1: order-events",
            "localstack-sqs: Could not be listed: Response status code does not indicate success: 500 (Internal Server Error).",
        ], CollectionOrdering.Matching);
        await Assert.That(asked).IsEquivalentTo(["/_localstack/health", "/Action=ListTopics&Version=2010-03-31", "/AmazonSQS.ListQueues{}"], CollectionOrdering.Any);
    }

    [Test]
    [Timeout(60_000)]
    public async Task When_The_Emulator_Stops_Answering_The_Rows_Stay_And_The_Log_Says_Why_Once(CancellationToken cancellationToken)
    {
        var answers = true;
        await using var app = await StartAsync((path, _, _) => Answer((path, answers) switch
        {
            (_, false) => "<html>",
            ("/_localstack/health", _) => """{"services":{"sns":"running"}}""",
            _ => OneTopic,
        }), cancellationToken);
        using var rows = Rows(app);
        await rows.RefreshAsync(Emulator(app), cancellationToken);

        answers = false;
        await rows.RefreshAsync(Emulator(app), cancellationToken);
        await rows.RefreshAsync(Emulator(app), cancellationToken);

        await Assert.That(Shown(app)).IsEquivalentTo(["localstack-sns: 1 topic in us-east-1: order-events"], CollectionOrdering.Matching);
        var log = await AutoWireTestHost.ReadLogsAsync(app, Emulator(app));
        await Assert.That(log.Count(static line => line.Contains("does not show what is inside", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    [Timeout(60_000)]
    public async Task An_Answer_That_Nobody_Expects_Is_A_Failed_Listing(CancellationToken cancellationToken)
    {
        await using var app = await StartAsync(static (path, _, _) => Answer(path is "/_localstack/health" ? """{"services":{"sqs":"running"}}""" : """{"QueueUrls":[null]}"""), cancellationToken);
        using var rows = Rows(app);

        await rows.RefreshAsync(Emulator(app), cancellationToken);

        await Assert.That(Shown(app).Single()).StartsWith("localstack-sqs: Could not be listed: ");
    }

    [Test]
    [Timeout(60_000)]
    public async Task When_The_Emulator_Is_Stopped_Its_Rows_Say_So(CancellationToken cancellationToken)
    {
        await using var app = await StartAsync(static (path, _, _) => Answer(path is "/_localstack/health" ? """{"services":{"sns":"running"}}""" : OneTopic), cancellationToken);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        using var rows = Rows(app);
        await rows.RefreshAsync(Emulator(app), cancellationToken);

        await notifications.PublishUpdateAsync(Emulator(app), static snapshot => snapshot with { State = KnownResourceStates.Exited });
        await rows.RefreshAsync(Emulator(app), cancellationToken);

        await Assert.That(notifications.TryGetCurrentState("localstack-sns", out var row) ? row.Snapshot.State?.Text : null).IsEqualTo(KnownResourceStates.Exited);
    }

    [Test]
    [Timeout(60_000)]
    public async Task A_Listing_That_Never_Answers_Holds_No_Start_Back_And_Ends_With_The_AppHost(CancellationToken cancellationToken)
    {
        await using var app = await StartAsync(static (_, _, canceled) => new TaskCompletionSource<HttpResponseMessage>().Task.WaitAsync(canceled), cancellationToken);
        using var rows = Rows(app);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await rows.StartAsync(stopping.Token);
        var listing = rows.RefreshAsync(Emulator(app), stopping.Token);
        await Assert.That(listing.IsCompleted).IsFalse();
        await stopping.CancelAsync();

        await Assert.That(listing.WaitAsync(cancellationToken)).Throws<OperationCanceledException>();
        await rows.StopAsync(cancellationToken);
        await Assert.That(rows.ExecuteTask!.IsCompleted).IsTrue();
    }

    [Test]
    [Arguments("--Aspire:Hosting:LocalStack:ShowResources=false", true)]
    [Arguments("--Aspire:Hosting:LocalStack:Enabled=false", false)]
    [Arguments("--operation=publish", false)]
    public async Task Without_The_Setting_Only_The_Button_Stays_And_Without_An_Emulator_Nothing(string argument, bool hasButton)
    {
        var builder = TestApplicationBuilder.CreateBuilder([argument, "--step=publish", "--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);
        var emulator = builder.AddLocalStack().WithLegacyRuntime();
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(builder.Services.Any(static service => service.ImplementationType == typeof(EmulatorInventoryRows))).IsFalse();
        await Assert.That(app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<EmulatorServiceRow>()).IsEmpty();
        await Assert.That(emulator.Resource.Annotations.OfType<ResourceCommandAnnotation>().Any(static command => command.Name is EmulatorInventory.CommandName)).IsEqualTo(hasButton);
    }

    [Test]
    [Arguments("localstack", "localstack-sqs-2", "LocalStack-SQS")]
    [Arguments("localstack", "localstack-sqs-3", "localstack-sqs", "localstack-sqs-2")]
    [Arguments("a-long-name-that-ends-like-its-own-row-aaaaaaaaaaaaaaaaaaaaa-sqs", "a-long-name-that-ends-like-its-own-row-aaaaaaaaaaaaaaaaaaa-sqs-2")]
    public async Task Rows_Take_No_Name_From_The_User_And_Fit_Into_The_Limit_Of_Aspire(string emulatorName, string rowName, params string[] userNames)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack(emulatorName).WithLegacyRuntime();
        foreach (var name in userNames)
        {
            builder.AddContainer(name, "image");
        }

        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var rows = app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<EmulatorServiceRow>().ToArray();
        await Assert.That(rows.Single(static row => row.Service.Key is "sqs").Name).IsEqualTo(rowName);
        await Assert.That(rows.Max(static row => row.Name.Length)).IsLessThanOrEqualTo(64);
    }

    internal static Task<HttpResponseMessage> Answer(string text) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });

    /// <summary>A model whose emulator counts as healthy. Nothing runs.</summary>
    internal static async Task<DistributedApplication> StartAsync(Func<string, string, CancellationToken, Task<HttpResponseMessage>> answer, CancellationToken cancellationToken, IInteractionService? person = null)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();

        if (person is not null)
        {
            builder.Services.AddSingleton(person);
        }

        builder.AddLocalStack().WithLegacyRuntime();
        builder.Services.AddHttpClient(Constants.LocalStackHealthClientName).ConfigurePrimaryHttpMessageHandler(() => new AnswerHandler(answer));
        var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, Emulator(app));
        await app.Services.GetRequiredService<ResourceNotificationService>().PublishUpdateAsync(Emulator(app), static snapshot => snapshot with { State = KnownResourceStates.Running }).WaitAsync(cancellationToken);
        return app;
    }

    private static LocalStackResource Emulator(DistributedApplication app) => app.GetResource<LocalStackResource>("localstack");

    /// <summary>Aspire's own hosted services cannot be created in a unit test.</summary>
    private static EmulatorInventoryRows Rows(DistributedApplication app) => ActivatorUtilities.CreateInstance<EmulatorInventoryRows>(app.Services);

    private static string[] Shown(DistributedApplication app)
    {
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        return
        [
            .. app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<EmulatorServiceRow>()
                .Select(row => notifications.TryGetCurrentState(row.Name, out var current) ? current : null)
                .Where(static current => current is { Snapshot.IsHidden: false })
                .Select(static current => $"{current!.Resource.Name}: {current.Snapshot.Properties.Single(static property => property.Name == CustomResourceKnownProperties.Source).Value}"),
        ];
    }

    private sealed class AnswerHandler(Func<string, string, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await answer(
                request.RequestUri!.PathAndQuery + string.Concat(request.Headers.TryGetValues("X-Amz-Target", out var operation) ? operation : []),
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken), cancellationToken);
    }
}
