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

    [Test]
    [Arguments("project", true)]
    [Arguments("javascript", true)]
    [Arguments("executable", false)]
    [Arguments("lambda-tool", false)]
    [Arguments("api-gateway-tool", false)]
    [Arguments("sqs-poller", false)]
    public async Task Only_A_Program_That_Reads_An_Empty_Profile_As_None_Always_Gets_It(string kind, bool getsIt)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        IResource resource = kind switch
        {
            "project" => builder.AddResource(new ProjectResource(kind)).Resource,
            "javascript" => builder.AddNodeApp(kind, AppContext.BaseDirectory, "app.js").Resource,
            "executable" => builder.AddExecutable(kind, "not-run", ".").Resource,
            "lambda-tool" => builder.AddResource(new AWS.Lambda.LambdaEmulatorResource(kind)).Resource,
            "api-gateway-tool" => builder.AddResource(new AWS.Lambda.APIGatewayEmulatorResource(kind, AWS.Lambda.APIGatewayType.HttpV2)).Resource,
            "sqs-poller" => builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(AwsUpstreamTypes.SqsEventSourceResource, kind)).Resource,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables.GetValueOrDefault("AWS_PROFILE")).IsEqualTo(getsIt ? string.Empty : null);
    }

    [Test]
    public async Task Host_Process_Gets_No_Profile_From_The_Model()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(AwsSdkSettings.Profile, "synthetic-profile")
            .WithEnvironment(AwsSdkSettings.ProfileConfig, "synthetic-profile");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).DoesNotContainKey(AwsSdkSettings.Profile);
        await Assert.That(variables[AwsSdkSettings.ProfileConfig]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task An_Empty_Profile_On_The_Resource_Stays()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithEnvironment(AwsSdkSettings.Profile, string.Empty);
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).ContainsKey(AwsSdkSettings.Profile);
        await Assert.That(variables[AwsSdkSettings.Profile]).IsEmpty();
    }

    [Test]
    public async Task Every_JavaScript_App_Of_Aspire_Has_The_Base_That_The_Package_Knows_By_Name()
    {
        await Assert.That(typeof(JavaScript.JavaScriptAppResource).FullName).IsEqualTo(AwsProfileEnvironment.JavaScriptAppResource);
        var others = typeof(JavaScript.JavaScriptAppResource).Assembly.GetExportedTypes()
            .Where(static type => type.Name.EndsWith("AppResource", StringComparison.Ordinal) && !typeof(JavaScript.JavaScriptAppResource).IsAssignableFrom(type));
        await Assert.That(others).IsEmpty();
    }
}
