using Amazon.S3;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>An endpoint setting under a name in lower case, which a program on Windows reads like the usual one.</summary>
public sealed class AwsEndpointKeyCaseTests
{
    private const string LowerCaseKey = "aws_endpoint_url_s3";
    private const string UserEndpoint = "http://localhost:4566";

    [Test]
    public async Task Client_Style_Rejects_A_Different_Endpoint_In_Lower_Case_On_Windows()
    {
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateAsync(ignoresNativeKeyCase: true, isContainer: false));

        await Assert.That(error!.Message).Contains("'consumer'").And.Contains($"'{LowerCaseKey}'")
            .And.Contains("WithAwsConnectionStyle(AwsConnectionStyle.Contained)").And.DoesNotContain(UserEndpoint);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, true)]
    public async Task Client_Style_Keeps_An_Endpoint_In_Lower_Case_On_A_Unix_Host_Or_In_A_Container(bool ignoresNativeKeyCase, bool isContainer)
    {
        var variables = await EvaluateAsync(ignoresNativeKeyCase, isContainer);

        await Assert.That(variables[LowerCaseKey]).IsEqualTo(UserEndpoint);
    }

    /// <summary>The reason for the rejection: only there does the setting reach the AWS SDK.</summary>
    [Test]
    [NotInParallel]
    public async Task Aws_Sdk_Reads_An_Endpoint_In_Lower_Case_On_Windows_Only()
    {
        Environment.SetEnvironmentVariable(LowerCaseKey, UserEndpoint);
        try
        {
            await Assert.That(new AmazonS3Config().ServiceURL?.TrimEnd('/')).IsEqualTo(OperatingSystem.IsWindows() ? UserEndpoint : null);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LowerCaseKey, null);
        }
    }

    private static async Task<IReadOnlyDictionary<string, string>> EvaluateAsync(bool ignoresNativeKeyCase, bool isContainer)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.Services.AddSingleton(new AwsProfileEnvironment(static () => [], ignoresNativeKeyCase));
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        IResource consumer = isContainer
            ? builder.AddContainer("consumer", "unused-test-image").WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient)
                .WithEnvironment(LowerCaseKey, UserEndpoint).Resource
            : builder.AddResource(new ProjectResource("consumer")).WithEnvironment(LowerCaseKey, UserEndpoint).Resource;
        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);
        return await AutoWireTestHost.EvaluateAsync(
            builder, consumer, isContainer ? KnownNetworkIdentifiers.DefaultAspireContainerNetwork : KnownNetworkIdentifiers.LocalhostNetwork);
    }
}
