using Aspire.Hosting.AWS.Lambda;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsProfileEnvironmentTests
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
    [Arguments("aws_bearer_token_bedrock", true, "")]
    [Arguments("aws_bearer_token_bedrock", false, null)]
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

    /// <summary>An AWS SDK can take a real identity from each of these although the keys of the emulator are set, or an end of those keys from the last one.</summary>
    [Test]
    [Arguments("AWS_BEARER_TOKEN_BEDROCK", "project", null)]
    [Arguments("AWS_BEARER_TOKEN_BEDROCK", "executable", AwsConnectionStyle.Contained)]
    [Arguments("AWS_BEARER_TOKEN_BEDROCK", "lambda-tool", null)]
    [Arguments("AWS_BEARER_TOKEN_BEDROCK", "sqs-poller", null)]
    [Arguments("AWS_BEARER_TOKEN_CODECATALYST", "executable", null)]
    [Arguments("AWS_SECURITY_TOKEN", "executable", null)]
    [Arguments("AWS_WEB_IDENTITY_TOKEN_FILE", "executable", null)]
    [Arguments("AWS_CONTAINER_CREDENTIALS_FULL_URI", "executable", null)]
    [Arguments("AWS_CONTAINER_CREDENTIALS_RELATIVE_URI", "executable", null)]
    [Arguments("AWS_CREDENTIAL_EXPIRATION", "executable", null)]
    public async Task An_Identity_In_The_Shell_Reaches_No_Host_Process(string key, string kind, AwsConnectionStyle? style)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(() => [key]));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var resource = AddHostProcess(builder, kind);

        if (style is { } selected)
        {
            builder.CreateResourceBuilder((IResourceWithEnvironment)resource).WithAwsConnectionStyle(selected);
        }

        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var variables = await AutoWireTestHost.EvaluateAsync(builder, resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables[key]).IsEmpty();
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

    /// <summary>The programs of an AppHost share the files, and the value of a parameter can take minutes.</summary>
    [Test]
    public async Task A_File_That_Changes_While_A_Value_Is_Awaited_Is_Written_Again()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        // A key of its own gives the test a file of its own.
        var localStack = builder.AddLocalStack("localstack", options => options.WithCredentials("late-change-id", "synthetic-key")).WithLegacyRuntime();
        var changed = string.Empty;
        var address = new AwaitedAddress(async () =>
        {
            await File.AppendAllTextAsync(changed, "[real]\n");
            return localStack.Resource.PrimaryEndpoint.Url;
        });
        var executable = builder.AddExecutable("worker", "not-run", ".")
            .WithEnvironment(context => context.EnvironmentVariables[AwsSdkSettings.EndpointUrl] = address);
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);
        var files = await EmulatorAwsFiles.WriteAsync(new EnvironmentCallbackContext(builder.ExecutionContext, executable.Resource), localStack.Resource.Identity);
        changed = files.Credentials;

        var variables = await AutoWireTestHost.EvaluateAsync(builder, executable.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["AWS_SHARED_CREDENTIALS_FILE"])
            .IsEqualTo("[default]\naws_access_key_id = late-change-id\naws_secret_access_key = synthetic-key\n");
    }

    private static IResource AddHostProcess(IDistributedApplicationBuilder builder, string kind) => kind switch
    {
        "project" => builder.AddResource(new ProjectResource(kind)).Resource,
        "javascript" => builder.AddNodeApp(kind, AppContext.BaseDirectory, "app.js").Resource,
        "executable" => builder.AddExecutable(kind, "not-run", ".").Resource,
        "lambda-tool" => builder.AddResource(new LambdaEmulatorResource(kind)).Resource,
        "api-gateway-tool" => builder.AddResource(new APIGatewayEmulatorResource(kind, APIGatewayType.HttpV2)).Resource,
        "sqs-poller" => builder.AddResource(TestResourceFactory.CreateExecutableResourceByTypeName(AwsUpstreamTypes.SqsEventSourceResource, kind)).Resource,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private sealed class AwaitedAddress(Func<Task<string>> read) : IValueProvider
    {
        public async ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default) => await read();
    }
}
