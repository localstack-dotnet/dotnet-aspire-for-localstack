namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsRegionSettingsTests
{
    [Test]
    public async Task Every_Region_Setting_On_The_Resource_Gives_Way_To_The_Region_Of_The_Emulator()
    {
        string[] keys = ["AWS_REGION", "AWS_DEFAULT_REGION", "AWS__Region"];
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = AwsConnectionSettingsTests.AddEmulator(builder, sessionToken: null);
        var program = builder.AddExecutable("worker", "not-run", ".");
        var container = builder.AddContainer("consumer", "unused-test-image").WithReference(localStack);
        foreach (var key in keys)
        {
            program.WithEnvironment(key, "ap-south-1");
            container.WithEnvironment(key, "ap-south-1");
        }

        await using var app = await AutoWiredAppHost.StartAsync(builder, localStack);

        var inProgram = await AutoWireTestHost.EvaluateAsync(builder, program.Resource, KnownNetworkIdentifiers.LocalhostNetwork);
        var inContainer = await AutoWireTestHost.EvaluateAsync(builder, container.Resource, KnownNetworkIdentifiers.DefaultAspireContainerNetwork);
        foreach (var key in keys)
        {
            await Assert.That(inProgram[key]).IsEqualTo("eu-central-1").Because(key);
            await Assert.That(inContainer[key]).IsEqualTo("eu-central-1").Because(key);
        }
    }
}
