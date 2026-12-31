using Amazon;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class AddLocalStackTests
{
    [Test]
    public async Task AddLocalStack_Returns_A_Builder_When_Disabled_And_Adds_No_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = " ";
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = "";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = " ";

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack).IsNotNull();
        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(builder.Resources.OfType<LocalStackResource>()).IsEmpty();
        await Assert.That(localStack.Resource.Annotations).IsEmpty();
        await using var app = builder.Build();
        var healthChecks = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        await Assert.That(healthChecks.Registrations.Select(static registration => registration.Name))
            .DoesNotContain("localstack_health_localstack");
    }

    [Test]
    public async Task AddLocalStack_Is_Enabled_By_Default()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        await Assert.That(localStack.Resource.Name).IsEqualTo("localstack");
        await Assert.That(builder.Resources).Contains(localStack.Resource);
    }

    [Test]
    public async Task Explicit_Region_Beats_The_Referenced_AwsSdkConfig()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);

        var localStack = builder.AddLocalStack(configure: options => options.WithRegion("eu-north-1")).WithReference(awsConfig);

        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("eu-north-1");
    }

    [Test]
    public async Task Referenced_AwsSdkConfig_Supplies_The_Region_When_None_Is_Set()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.APSouth1);

        var localStack = builder.AddLocalStack().WithReference(awsConfig);

        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("ap-south-1");
    }

    [Test]
    public async Task Session_Token_Is_Optional()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var localStack = builder.AddLocalStack();

        await Assert.That(localStack.Resource.Identity.SessionToken).IsNull();
    }

    [Test]
    [Arguments("", "valid-secret", "AccessKeyId")]
    [Arguments("valid-access", " ", "SecretAccessKey")]
    [Arguments(" ", "", "AccessKeyId, SecretAccessKey")]
    public async Task Enabled_With_Blank_Credentials_Throws_Naming_Properties_Not_Values(
        string accessKey, string secretKey, string invalidProperties)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = accessKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = secretKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "private-token-probe";

        var exception = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains(invalidProperties);
        await Assert.That(exception.Message).DoesNotContain("valid-access");
        await Assert.That(exception.Message).DoesNotContain("valid-secret");
        await Assert.That(exception.Message).DoesNotContain("private-token-probe");
    }

    [Test]
    [Arguments("Region")]
    [Arguments("SessionToken")]
    public async Task Enabled_Options_Reject_Blank_Explicit_Values(string property)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration[$"Aspire:Hosting:LocalStack:{property}"] = " ";
        var exception = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(exception!.Message).Contains(property);
    }

    [Test]
    [Arguments("Region")]
    [Arguments("SessionToken")]
    public async Task Blank_Region_Or_Session_Token_Does_Not_Expose_Valid_Credentials(string property)
    {
        const string accessKey = "synthetic-valid-access";
        const string secretKey = "synthetic-valid-secret";
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = accessKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = secretKey;
        builder.Configuration[$"Aspire:Hosting:LocalStack:{property}"] = " ";

        var error = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).DoesNotContain(accessKey).And.DoesNotContain(secretKey);
        await Assert.That(error.Message).IsEqualTo(
            $"LocalStack hosting configuration is enabled but the following properties are missing, empty or invalid: {property}.");
    }

    [Test]
    public async Task Blank_Region_Access_Key_And_Session_Token_Are_Aggregated()
    {
        const string secretKey = "synthetic-valid-secret";
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = "";
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = " ";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = secretKey;
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "\t";

        var error = await Assert.That(() => builder.AddLocalStack()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).IsEqualTo(
            "LocalStack hosting configuration is enabled but the following properties are missing, empty or invalid: Region, AccessKeyId, SessionToken.");
        await Assert.That(error.Message).DoesNotContain("SecretAccessKey").And.DoesNotContain(secretKey);
    }

    [Test]
    public async Task Legacy_Section_Is_Ignored_With_A_Warning_Naming_The_Canonical_Key()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["LocalStack:UseLocalStack"] = "false";
        builder.Configuration["LocalStack:Session:RegionName"] = "sa-east-1";
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        var logger = Substitute.For<ILogger<DistributedApplication>>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        builder.Services.AddSingleton(logger);

        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        builder.AddLocalStack("second-localstack", options => options.WithEnabled(false));
        await using var app = builder.Build();
        await Assert.That(logger.ReceivedCalls().Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log))).IsEmpty();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        foreach (var subscriber in app.Services.GetServices<IDistributedApplicationEventingSubscriber>())
        {
            await subscriber.SubscribeAsync(eventing, builder.ExecutionContext, CancellationToken.None);
        }

        await eventing.PublishAsync(new BeforeStartEvent(app.Services, model));

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        await Assert.That(localStack.Resource.Identity.Region).IsEqualTo("us-east-1");
        var warnings = logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Warning)
            .Select(static call => call.GetArguments()[2]?.ToString())
            .ToArray();
        await Assert.That(warnings).HasSingleItem();
        await Assert.That(warnings[0]).Contains("Aspire:Hosting:LocalStack:Enabled");
        await Assert.That(warnings[0]).Contains("UPGRADING.md");
        await Assert.That(warnings[0]).DoesNotContain("sa-east-1");
    }

    [Test]
    public async Task Legacy_Section_Is_Also_Reported_In_The_Log_Of_The_Emulator()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        await new LocalStackLegacyConfigurationWarning().SubscribeAsync(builder.Eventing, builder.ExecutionContext, CancellationToken.None);
        await using var app = builder.Build();

        await builder.Eventing.PublishAsync(new BeforeResourceStartedEvent(localStack.Resource, app.Services));

        var log = await AutoWireTestHost.ReadLogsAsync(app, localStack.Resource);
        await Assert.That(string.Join('\n', log)).Contains("'LocalStack' AppHost configuration section is ignored");
    }

    [Test]
    public async Task Configure_Runs_After_The_Canonical_Section()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        AddCanonicalLocalStackConfiguration(builder, enabled: true, region: "eu-west-1");
        var callbackObservedCanonicalValues = false;

        var result = builder.AddLocalStack(
            "localstack",
            configure: options =>
            {
                callbackObservedCanonicalValues = options is
                {
                    Enabled: true,
                    Region: "eu-west-1",
                    AccessKeyId: "canonical-key",
                    SecretAccessKey: "canonical-secret",
                    SessionToken: "canonical-token",
                };

                options.Region = "eu-central-1";
            });

        await Assert.That(result).IsNotNull();
        await Assert.That(callbackObservedCanonicalValues).IsTrue();
        await Assert.That(result.Resource.Identity.Region).IsEqualTo("eu-central-1");
    }

    [Test]
    public async Task Configure_Can_Enable_A_Disabled_Section_And_Override_Credentials()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        AddCanonicalLocalStackConfiguration(builder, enabled: false, region: "eu-west-1");

        var localStack = builder.AddLocalStack(configure: options =>
            options.WithEnabled(true).WithCredentials("override-key", "override-secret", "override-token"));

        await Assert.That(localStack.Resource.IsEnabled).IsTrue();
        var identity = localStack.Resource.Identity;
        await Assert.That(identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(identity.AccessKeyId).IsEqualTo("override-key");
        await Assert.That(identity.SecretAccessKey).IsEqualTo("override-secret");
        await Assert.That(identity.SessionToken).IsEqualTo("override-token");
    }

    [Test]
    public async Task AddLocalStack_Should_Create_LocalStack_Resource_When_UseLocalStack_Is_True()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack("localstack", options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource).IsNotNull();
        await Assert.That(result.Resource).IsTypeOf<LocalStackResource>();
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Default_Name_When_Not_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        var result = builder.AddLocalStack(configure: options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource.Name).IsEqualTo("localstack");
    }

    [Test]
    public async Task AddLocalStack_Should_Use_Custom_Name_When_Specified()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        const string customName = "my-localstack";

        var result = builder.AddLocalStack(customName, options => options.WithEnabled(true));

        await Assert.That(result).IsNotNull();
        await Assert.That(result.Resource.Name).IsEqualTo(customName);
    }

    [Test]
    public async Task Native_Container_Settings_Apply_To_The_Added_Resource()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var result = builder.AddLocalStack("localstack", options => options.WithEnabled(true))
            .WithEnvironment("DEBUG", "1").WithLogLevel(LogLevel.Debug);

        await Assert.That(result).IsNotNull();
        var env = await EvaluateContainerEnvironment(result);
        await Assert.That(env["DEBUG"]).IsEqualTo("1");
        await Assert.That(env["LS_LOG"]).IsEqualTo("debug");
    }

    [Test]
    public async Task AddLocalStack_Should_Throw_ArgumentNullException_When_Builder_Is_Null()
    {
        IDistributedApplicationBuilder builder = null!;

        await Assert.That(() => builder.AddLocalStack("localstack", options => options.WithEnabled(true))).ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task AddLocalStack_Should_Throw_ArgumentException_When_Name_Is_Invalid(string invalidName)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);

        await Assert.That(() => builder.AddLocalStack(invalidName, options => options.WithEnabled(true))).ThrowsExactly<ArgumentException>();
    }

    private static void AddCanonicalLocalStackConfiguration(
        IDistributedApplicationBuilder builder,
        bool enabled,
        string region)
    {
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = enabled.ToString();
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = region;
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = "canonical-key";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = "canonical-secret";
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "canonical-token";
    }

    private static async Task<IDictionary<string, object>> EvaluateContainerEnvironment(IResourceBuilder<LocalStackResource> builder)
    {
        var context = new EnvironmentCallbackContext(builder.ApplicationBuilder.ExecutionContext, builder.Resource);
        foreach (var annotation in builder.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }
}
