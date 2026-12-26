using Aspire.Hosting.Eventing;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class EmulatorDetailsTests
{
    [Test]
    [Timeout(10_000)]
    [Arguments("""{"version":"2026.11.1:49cd90b5","is_license_activated":true}""", "Version=2026.11.1:49cd90b5, Activated=Yes")]
    [Arguments("""{"version":"4.14.0:3d5a0c70e","is_license_activated":false}""", "Version=4.14.0:3d5a0c70e, Activated=No")]
    [Arguments("""{"version":"2.5.0"}""", "Version=2.5.0")]
    [Arguments("""{"edition":"pro"}""", "")]
    [Arguments("<html>no answer</html>", "")]
    [Arguments(null, "")]
    public async Task A_Ready_Emulator_Shows_What_It_Is_Even_When_It_Does_Not_Describe_Itself(
        string? answer, string fromTheEmulator, CancellationToken cancellationToken)
    {
        await using var app = await BuildAsync(_ => Task.FromResult(answer is null
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) }));

        await PublishReadyAsync(app, cancellationToken);
        var shown = await app.Services.GetRequiredService<ResourceNotificationService>().WaitForResourceAsync(
            "localstack", static update => update.Snapshot.Properties.Any(static property => property.Name.StartsWith("emulator.", StringComparison.Ordinal)), cancellationToken);

        await Assert.That(shown.Snapshot.ResourceTypeDisplayName).IsEqualTo("LocalStack for AWS");
        var details = shown.Snapshot.Properties.Where(static property => property.Name.StartsWith("emulator.", StringComparison.Ordinal))
            .Select(static property => $"{property.DisplayName}={property.Value}");
        string[] known = ["Address for containers=http://localstack-alias:4566", "Required services=sqs, s3"];
        await Assert.That(string.Join(", ", details)).IsEqualTo(string.Join(", ", [.. known, .. fromTheEmulator.Length == 0 ? [] : new[] { fromTheEmulator }]));
    }

    /// <summary>Aspire starts the apps that wait for the emulator only when every handler of this event has returned.</summary>
    [Test]
    [Timeout(10_000)]
    public async Task An_Emulator_That_Does_Not_Answer_Holds_No_App_Back(CancellationToken cancellationToken)
    {
        await using var app = await BuildAsync(static async canceled =>
        {
            var never = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            return await never.Task.WaitAsync(canceled);
        });

        await PublishReadyAsync(app, cancellationToken).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
    }

    private static async Task<DistributedApplication> BuildAsync(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.AddLocalStack().WithLegacyRuntime().WithEagerServices(AwsEmulatorService.Sqs, AwsEmulatorService.S3);
        builder.Services.AddHttpClient(Constants.LocalStackHealthClientName).ConfigurePrimaryHttpMessageHandler(() => new AnswerHandler(answer));
        var app = builder.Build();
        await AutoWireTestHost.AllocateEndpointsAsync(app, Emulator(app));
        return app;
    }

    private static Task PublishReadyAsync(DistributedApplication app, CancellationToken cancellationToken) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new ResourceReadyEvent(Emulator(app), app.Services), cancellationToken);

    private static LocalStackResource Emulator(DistributedApplication app) =>
        app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<LocalStackResource>().Single();

    private sealed class AnswerHandler(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(cancellationToken);
    }
}
