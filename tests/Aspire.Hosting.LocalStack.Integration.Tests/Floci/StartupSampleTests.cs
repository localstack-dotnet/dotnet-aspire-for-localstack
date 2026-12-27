namespace Aspire.Hosting.LocalStack.Integration.Tests.Floci;

[NotInParallel(TestLocks.Emulators)]
public sealed class StartupSampleTests
{
    /// <summary>Runs the startup-init sample. Its script and its one-time program each create an email identity on Floci.</summary>
    [Test]
    [Timeout(300_000)]
    public async Task Script_And_One_Time_Program_Create_Data_Before_The_Apps_Start(CancellationToken cancellationToken)
    {
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.LocalStack_StartupInit_AppHost>(
            ["Playground:Emulator=floci", "DcpPublisher:EnableDashboard=false"], cancellationToken);
        var floci = builder.CreateResourceBuilder<FlociAwsResource>("floci");
        // The sample checks what its program created. This app checks what its script created.
        builder.AddExecutable("script-check", "dotnet", ".", TestPaths.Get("ProbeAssemblyPath"), "--check-ses-identity", "init-script@example.com").WaitFor(floci);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        foreach (var name in new[] { "script-check", "ses-seeder", "ses-consumer" })
        {
            var ended = await app.ResourceNotifications.WaitForResourceAsync(name,
                static update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text, StringComparer.Ordinal), cancellationToken);
            await Assert.That(ended.Snapshot.ExitCode).IsEqualTo(0).Because(name);
        }
    }
}
