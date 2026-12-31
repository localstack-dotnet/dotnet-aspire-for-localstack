namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

[NotInParallel(TestLocks.Emulators)]
public sealed class HostProfileOverrideTests
{
    [Test]
    [Timeout(120_000)]
    public Task Host_Process_Overrides_Both_Ambient_Profile_Selections(CancellationToken cancellationToken) =>
        ProfileOverrideCheck.RunAsync(alias: null, cancellationToken);

    [Test]
    [Arguments("AWS__PROFILE")]
    [Arguments("aws:Profile")]
    [Arguments("AWS__AWSProfileName")]
    [Timeout(120_000)]
    public Task Host_Process_Overrides_An_Ambient_Profile_Alias(string alias, CancellationToken cancellationToken) =>
        ProfileOverrideCheck.RunAsync(alias, cancellationToken);
}
