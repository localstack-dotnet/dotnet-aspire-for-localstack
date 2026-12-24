namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsProfileEnvironmentTests
{
    private const string OwnConfig = "[default]\nregion = eu-central-1\n";

    [Test]
    [Arguments("project")]
    [Arguments("javascript")]
    [Arguments("executable")]
    [Arguments("lambda-tool")]
    [Arguments("api-gateway-tool")]
    [Arguments("sqs-poller")]
    public async Task Every_Host_Process_Gets_The_Files_And_The_Profile_Of_The_Emulator(string kind)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: "synthetic-session");
        var resource = AddHostProcess(builder, kind);
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, KnownNetworkIdentifiers.LocalhostNetwork);

        var expected = AutoWireTestHost.HostIdentity("synthetic-session");
        foreach (var key in new[] { "AWS_CONFIG_FILE", "AWS_SHARED_CREDENTIALS_FILE", "AWS_PROFILE", "AWS_DEFAULT_PROFILE" })
        {
            await Assert.That(variables.GetValueOrDefault(key)).IsEqualTo(expected[key]).Because(key);
        }
    }

    [Test]
    [Arguments("aws_profile", true, "default")]
    [Arguments("aws_config_file", true, OwnConfig)]
    [Arguments("aws_profile", false, null)]
    public async Task Every_Inherited_Spelling_That_Is_The_Same_Name_Is_Replaced(string inheritedKey, bool ignoresNativeKeyCase, string? expected)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => [inheritedKey], ignoresNativeKeyCase));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables.GetValueOrDefault(inheritedKey)).IsEqualTo(expected);
    }

    [Test]
    public async Task A_Profile_In_The_Model_Is_Replaced()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(AwsSdkSettings.Profile, "synthetic-profile")
            .WithEnvironment(AwsSdkSettings.ProfileConfig, "synthetic-profile");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables[AwsSdkSettings.Profile]).IsEqualTo("default");
        await Assert.That(variables[AwsSdkSettings.ProfileConfig]).IsEmpty();
    }

    [Test]
    [Arguments("project", "AWS_CONFIG_FILE")]
    [Arguments("executable", "AWS_SHARED_CREDENTIALS_FILE")]
    [Arguments("lambda-tool", "AWS_CONFIG_FILE")]
    [Arguments("sqs-poller", "AWS_SHARED_CREDENTIALS_FILE")]
    public async Task A_File_Of_The_Developer_Stops_The_Program(string kind, string key)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var resource = AddHostProcess(builder, kind);
        builder.CreateResourceBuilder((IResourceWithEnvironment)resource).WithEnvironment(key, "/home/developer/.aws/file");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var error = await Assert.That(async () => await AutoWireTestHost.EvaluateAsync(builder, resource, KnownNetworkIdentifiers.LocalhostNetwork))
            .Throws<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains($"'{key}'").And.Contains("AwsConnectionStyle.Contained");
    }

    [Test]
    public async Task Contained_Keeps_The_Files_Of_The_Developer()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment("AWS_CONFIG_FILE", "/home/developer/.aws/config");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_CONFIG_FILE"]).IsEqualTo("/home/developer/.aws/config");
        await Assert.That(variables["AWS_SHARED_CREDENTIALS_FILE"]).StartsWith("[default]\naws_access_key_id = synthetic-id\n");
    }

    /// <summary>A real deployment would otherwise go to the region of the emulator, because the AWS tools prefer these settings over the profile.</summary>
    [Test]
    [Arguments("AWS_CONFIG_FILE", null, null)]
    [Arguments("AWS_SHARED_CREDENTIALS_FILE", "eu-west-3", "eu-west-3")]
    [Arguments("OTHER", "eu-west-3", "eu-central-1")]
    public async Task Contained_Leaves_The_Region_To_A_Program_With_Files_Of_The_Developer(string file, string? region, string? expected)
    {
        string[] keys = [AwsSdkSettings.Region, AwsSdkSettings.DefaultRegion, AwsSdkSettings.RegionConfig];
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var executable = builder.AddExecutable("worker", "not-run", ".").WithAwsConnectionStyle(AwsConnectionStyle.Contained)
            .WithEnvironment(file, "/home/developer/.aws/file");
        foreach (var key in keys.Where(_ => region is not null))
        {
            executable.WithEnvironment(key, region);
        }

        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        foreach (var key in keys)
        {
            await Assert.That(variables.GetValueOrDefault(key)).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task A_File_That_A_Program_Changed_Is_Written_Again()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        // A region of its own gives the test a file of its own.
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("sa-east-1")).WithLegacyRuntime();
        var executable = builder.AddExecutable("worker", "not-run", ".");
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);
        var files = await EmulatorAwsFiles.WriteAsync(new EnvironmentCallbackContext(builder.ExecutionContext, executable.Resource), localStack.Resource.Identity);
        await File.AppendAllTextAsync(files.Config, "output = text\n");

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_CONFIG_FILE"]).IsEqualTo("[default]\nregion = sa-east-1\n");
    }

    private static IResource AddHostProcess(IDistributedApplicationBuilder builder, string kind) => kind switch
    {
        "project" => builder.AddResource(new ProjectResource(kind)).Resource,
        "javascript" => builder.AddNodeApp(kind, AppContext.BaseDirectory, "app.js").Resource,
        "executable" => builder.AddExecutable(kind, "not-run", ".").Resource,
        "lambda-tool" => builder.AddResource(new AWS.Lambda.LambdaEmulatorResource(kind)).Resource,
        "api-gateway-tool" => builder.AddResource(new AWS.Lambda.APIGatewayEmulatorResource(kind, AWS.Lambda.APIGatewayType.HttpV2)).Resource,
        "sqs-poller" => builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(AwsUpstreamTypes.SqsEventSourceResource, kind)).Resource,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
