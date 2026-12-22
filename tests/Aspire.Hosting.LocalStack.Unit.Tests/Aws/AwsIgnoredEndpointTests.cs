namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary><c>AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true</c> makes an AWS SDK drop every configured endpoint and call real AWS.</summary>
public class AwsIgnoredEndpointTests
{
    [Test]
    [Arguments(AwsConnectionStyle.LocalStackClient, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "Aws_Ignore_Configured_Endpoint_Urls", true)]
    public async Task Style_With_The_Emulator_Endpoint_Rejects_The_Setting(AwsConnectionStyle style, string key, bool ignoresNativeKeyCase)
    {
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateWorkerAsync(style, key, ignoresNativeKeyCase));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains($"'{key}'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)");
    }

    [Test]
    public async Task Contained_Style_Keeps_The_Choice_Of_The_Workload()
    {
        var variables = await EvaluateWorkerAsync(AwsConnectionStyle.Contained, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", ignoresNativeKeyCase: false);

        await Assert.That(variables["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"]).IsEqualTo("true");
    }

    private static async Task<IReadOnlyDictionary<string, string>> EvaluateWorkerAsync(AwsConnectionStyle style, string key, bool ignoresNativeKeyCase)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var worker = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style).WithEnvironment(key, "true");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);
        return await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
    }
}
