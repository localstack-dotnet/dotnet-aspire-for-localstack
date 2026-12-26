namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>
/// Settings that make an AWS SDK drop the emulator's <c>AWS_ENDPOINT_URL</c>: <c>AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true</c>,
/// and the endpoint settings that <c>GetAWSOptions</c> reads from .NET configuration.
/// </summary>
public sealed class AwsIgnoredEndpointTests
{
    [Test]
    [Arguments(AwsConnectionStyle.LocalStackClient, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", false)]
    [Arguments(AwsConnectionStyle.AwsSdk, "Aws_Ignore_Configured_Endpoint_Urls", true)]
    [Arguments(AwsConnectionStyle.AwsSdk, "AWS__IgnoreConfiguredEndpointUrls", false)]
    [Arguments(AwsConnectionStyle.LocalStackClient, "aws:ignoreConfiguredEndpointUrls", false)]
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

    [Test]
    [Arguments(AwsConnectionStyle.AwsSdk, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS")]
    [Arguments(AwsConnectionStyle.Contained, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS")]
    [Arguments(AwsConnectionStyle.Contained, "AWS__IgnoreConfiguredEndpointUrls")]
    public async Task Setting_Without_A_Value_Does_Not_Let_An_Inherited_One_Through(AwsConnectionStyle style, string key)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => [key]));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var worker = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style)
            .WithEnvironment(key, builder.AddParameter("unset").AsOptional());
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables[key]).IsEqualTo("false");
    }

    [Test]
    [Arguments(AwsConnectionStyle.AwsSdk, null, "false")]
    [Arguments(AwsConnectionStyle.Contained, null, "false")]
    [Arguments(AwsConnectionStyle.Contained, "true", "true")]
    public async Task Inherited_Configuration_Setting_Follows_The_Choice_Of_The_Workload(AwsConnectionStyle style, string? choice, string expected)
    {
        const string inheritedKey = "AWS__IgnoreConfiguredEndpointUrls";
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [inheritedKey]));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var worker = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(style)
            .WithEnvironment("aws:ignoreConfiguredEndpointUrls", choice);
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables[inheritedKey]).IsEqualTo(expected);
    }

    [Test]
    [Arguments("AWS__ServiceURL")]
    [Arguments("aws:serviceUrl")]
    public async Task Configuration_Endpoint_At_Real_Aws_Is_Rejected(string key)
    {
        const string realEndpoint = "https://sqs.eu-central-1.amazonaws.com";
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var worker = builder.AddExecutable("worker", "not-run", ".").WithEnvironment(key, realEndpoint);
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            AutoWireTestHost.EvaluateAsync(builder, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork));

        await Assert.That(error!.Message).Contains("'worker'").And.Contains($"'{key}'").And.DoesNotContain(realEndpoint);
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
