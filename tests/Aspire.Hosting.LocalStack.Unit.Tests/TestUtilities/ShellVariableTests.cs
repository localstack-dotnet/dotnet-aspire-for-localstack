namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

public sealed class ShellVariableTests
{
    [Test]
    [Arguments("AWS_PROFILE", true)]
    [Arguments("Azure__TenantId", true)]
    [Arguments("OTEL_EXPORTER_OTLP_ENDPOINT", true)]
    [Arguments("LOCALSTACK_HOST", true)]
    [Arguments("LOCALSTACK_AUTH_TOKEN", false)]
    [Arguments("LOCALSTACK_TEST_RUNTIME", false)]
    [Arguments("ARMOR", false)]
    public async Task A_Test_Host_Drops_The_Cloud_Settings_Of_Its_Shell_And_Keeps_What_The_Run_Chose(string name, bool dropped)
    {
        await Assert.That(ShellEnvironment.IsCloudSetting(name)).IsEqualTo(dropped);
    }
}
