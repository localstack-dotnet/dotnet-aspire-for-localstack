using Aspire.Hosting.AWS.Lambda;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>No connection style keeps credentials of the workload, so the message must not offer one.</summary>
public sealed class AwsCredentialConflictTests
{
    [Test]
    [Arguments("AWS_ACCESS_KEY_ID", "AKIAUSERSYNTHETIC0001", AwsConnectionStyle.AwsSdk)]
    [Arguments("AWS_SECRET_ACCESS_KEY", "user-synthetic-secret", AwsConnectionStyle.AwsSdk)]
    [Arguments("AWS_SESSION_TOKEN", "user-synthetic-session", AwsConnectionStyle.LocalStackClient)]
    [Arguments("AWS_ACCESS_KEY_ID", "AKIAUSERSYNTHETIC0001", AwsConnectionStyle.Contained)]
    [Arguments("AWS_BEARER_TOKEN_BEDROCK", "user-synthetic-token", AwsConnectionStyle.Contained)]
    [Arguments("AWS_WEB_IDENTITY_TOKEN_FILE", "/synthetic/token", AwsConnectionStyle.AwsSdk)]
    public async Task Conflicting_User_Credentials_Fail_In_Every_Style(string key, string value, AwsConnectionStyle style)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();

        await AssertOnlyRemovalIsOfferedAsync(builder, builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style), key, value);
    }

    [Test]
    public async Task Conflicting_User_Credentials_Fail_On_An_Aws_Local_Tool()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();

        await AssertOnlyRemovalIsOfferedAsync(
            builder, builder.AddResource(new LambdaEmulatorResource("lambda-tool")), "AWS_ACCESS_KEY_ID", "AKIAUSERSYNTHETIC0001");
    }

    private static async Task AssertOnlyRemovalIsOfferedAsync<T>(
        IDistributedApplicationBuilder builder, IResourceBuilder<T> workload, string key, string value)
        where T : IResourceWithEnvironment
    {
        workload.WithEnvironment(key, value);
        await using var app = await AutoWiredAppHost.StartAsync(builder, AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null));

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, workload.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains($"'{workload.Resource.Name}'").And.Contains($"'{key}'")
            .And.EndsWith(" Remove the setting.").And.DoesNotContain(value);
    }
}
