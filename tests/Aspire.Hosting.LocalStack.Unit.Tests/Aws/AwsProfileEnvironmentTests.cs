namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsProfileEnvironmentTests
{
    [Test]
    [Arguments("AWS_PROFILE", false, "AWS_PROFILE")]
    [Arguments("aws_profile", true, "aws_profile")]
    [Arguments("aws_profile", false, null)]
    [Arguments("AWS_DEFAULT_PROFILE", false, null)]
    public async Task Host_Process_Empties_Only_The_Profile_It_Would_Inherit(string inheritedKey, bool ignoresNativeKeyCase, string? emptiedKey)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => [inheritedKey], ignoresNativeKeyCase));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment(AwsSdkSettings.Profile, "synthetic-profile");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        var profileKeys = variables.Where(static variable => variable.Key.EndsWith("_PROFILE", StringComparison.OrdinalIgnoreCase)
            && !variable.Key.Contains("__", StringComparison.Ordinal)).ToArray();
        await Assert.That(profileKeys.Select(static variable => variable.Key)).IsEquivalentTo(emptiedKey is null ? [] : new[] { emptiedKey });
        await Assert.That(profileKeys.All(static variable => variable.Value.Length == 0)).IsTrue();
    }
}
