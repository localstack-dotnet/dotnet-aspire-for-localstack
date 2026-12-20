using System.Globalization;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

[NotInParallel(["AwsSdkPipelineCustomizer", "AwsSdkCredentialsGenerators"])]
public class CloudFormationAutoWireRuleTests
{
    [Test]
    public async Task Every_Template_Stack_And_Imported_Stack_Is_AutoWired_Without_A_Call()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        IResource[] resources =
        [
            builder.AddAWSCloudFormationTemplate("first", "first.template").Resource,
            builder.AddAWSCloudFormationTemplate("second", "second.template").Resource,
            builder.AddResource(TestResourceFactory.CreateStackResource("cdk")).Resource,
            builder.AddAWSCloudFormationStack("imported", "existing-stack").Resource,
        ];
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        foreach (var resource in resources)
        {
            await Assert.That(resource.Annotations.OfType<AwsAutoWiredAnnotation>().Single().Emulator).IsSameReferenceAs(localStack.Resource);
            await resource.ShouldWaitFor(localStack.Resource);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Resources_Declared_In_Either_Order_Are_AutoWired(bool templateFirst)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var template = templateFirst ? builder.AddAWSCloudFormationTemplate("template", "template.json") : null;
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        template ??= builder.AddAWSCloudFormationTemplate("template", "template.json");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

        await Assert.That(template.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsTrue();
        await Assert.That(template.Resource.CloudFormationClient).IsNotNull();
    }

    [Test]
    public async Task Nothing_Is_AutoWired_When_Disabled()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddLocalStack("localstack", options => options.WithEnabled(false));
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        var stack = builder.AddResource(TestResourceFactory.CreateStackResource("cdk"));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        foreach (var resource in new IResource[] { template.Resource, stack.Resource })
        {
            await Assert.That(resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
            await Assert.That(resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        }

        await Assert.That(template.Resource.CloudFormationClient).IsNull();
        await Assert.That(app.HasResource<IResource>("CDKBootstrap")).IsFalse();
    }

    [Test]
    public async Task Publish_Mode_AutoWires_Nothing()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        builder.AddLocalStack("localstack");
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(template.Resource.HasAnnotationOfType<AwsAutoWiredAnnotation>()).IsFalse();
        await Assert.That(template.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task CloudFormation_Client_Targets_The_Host_Url_With_The_Identity_Region()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-central-1")).WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        var imported = builder.AddAWSCloudFormationStack("imported", "existing-stack");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await Assert.That(template.Resource.CloudFormationClient).IsNull();
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

        var expectedUrl = new Uri($"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}");
        foreach (var resource in new ICloudFormationResource[] { template.Resource, imported.Resource })
        {
            var config = resource.CloudFormationClient!.Config;
            await Assert.That(new Uri(config.ServiceURL)).IsEqualTo(expectedUrl);
            await Assert.That(config.AuthenticationRegion).IsEqualTo("eu-central-1");
            await Assert.That(config.ProxyHost).IsNull();
        }
    }

    [Test]
    public async Task Imported_CloudFormation_Client_Uses_Host_Port_While_Client_Container_Uses_Target_Port()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack", options => options.WithRegion("eu-central-1")).WithLegacyRuntime();
        var imported = builder.AddAWSCloudFormationStack("imported", "existing-stack");
        var container = builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);
        var variables = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);

        await Assert.That(imported.Resource.CloudFormationClient).IsNotNull();
        var config = imported.Resource.CloudFormationClient!.Config;
        await Assert.That(new Uri(config.ServiceURL))
            .IsEqualTo(new Uri($"http://{AutoWireTestHost.HostName}:{AutoWireTestHost.HostPort}"));
        await Assert.That(config.AuthenticationRegion).IsEqualTo("eu-central-1");
        await Assert.That(variables["LocalStack__Config__LocalStackHost"]).IsEqualTo(AutoWireTestHost.ContainerAlias);
        await Assert.That(variables["LocalStack__Config__EdgePort"]).IsEqualTo(AutoWireTestHost.ContainerPort.ToString(CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task Repeated_BeforeStart_AutoWires_Once()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var template = builder.AddAWSCloudFormationTemplate("template", "template.json");
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await Assert.That(template.Resource.Annotations.OfType<AwsAutoWiredAnnotation>()).HasSingleItem();
        await Assert.That(template.Resource.Annotations.OfType<WaitAnnotation>().Count(wait => wait.Resource == localStack.Resource)).IsEqualTo(1);
    }

    [Test]
    public async Task Cdk_Stack_Gets_A_Profileless_Region_Pinned_Config_And_The_Process_Hooks()
    {
        var previousGenerators = AWSConfigs.AWSCredentialsGenerators;
        CdkAssetUploadRedirect.Deregister();
        try
        {
            var builder = AwsBridgeTests.CreateRunBuilder();
            var awsConfig = builder.AddAWSSDKConfig().WithProfile("real-profile").WithRegion(RegionEndpoint.USWest2);
            var localStack = builder.AddLocalStack("localstack",
                options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key")).WithLegacyRuntime();
            var stack = builder.AddResource(TestResourceFactory.CreateStackResource("cdk"));
            stack.Resource.AWSSDKConfig = awsConfig;
            await using var app = builder.Build();

            await AwsBridgeTests.PublishBeforeStartAsync(app);
            await Assert.That(RedirectHandlers()).IsEqualTo(0);
            await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

            var config = stack.Resource.AWSSDKConfig;
            await Assert.That(config.Profile).IsNull();
            await Assert.That(config.Region).IsEqualTo(RegionEndpoint.EUCentral1);
            await Assert.That(config.SDKValidationEnabled).IsEqualTo(awsConfig.SDKValidationEnabled);
            var credentials = await AWSConfigs.AWSCredentialsGenerators![0]().GetCredentialsAsync();
            await Assert.That(credentials.AccessKey).IsEqualTo("synthetic-id");
            await Assert.That(RedirectHandlers()).IsEqualTo(1);
        }
        finally
        {
            AWSConfigs.AWSCredentialsGenerators = previousGenerators;
            CdkAssetUploadRedirect.Deregister();
        }
    }

    [Test]
    public async Task Cdk_Config_Falls_Back_To_The_Default_Emulator_Region()
    {
        var previousGenerators = AWSConfigs.AWSCredentialsGenerators;
        try
        {
            var builder = AwsBridgeTests.CreateRunBuilder();
            var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
            var stack = builder.AddResource(TestResourceFactory.CreateStackResource("cdk"));
            // NSubstitute auto-creates a non-null proxy unless explicitly cleared; model a stack with no SDK config.
            stack.Resource.AWSSDKConfig = null;
            await using var app = builder.Build();

            await AwsBridgeTests.PublishBeforeStartAsync(app);
            await AutoWireTestHost.AllocateEndpointsAsync(app, localStack.Resource);

            var config = stack.Resource.AWSSDKConfig;
            await Assert.That(config).IsNotNull();
            await Assert.That(config!.Region?.SystemName).IsEqualTo("us-east-1");
            await Assert.That(config.Profile).IsNull();
        }
        finally
        {
            AWSConfigs.AWSCredentialsGenerators = previousGenerators;
            CdkAssetUploadRedirect.Deregister();
        }
    }

    private static int RedirectHandlers()
    {
        using var client = new AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config { ServiceURL = "http://localhost:1" });
        return CdkAssetUploadRedirectTests.GetRuntimePipeline(client).EnumerateHandlers().Count(handler => handler is CdkAssetUploadEndpointRedirectHandler);
    }
}
