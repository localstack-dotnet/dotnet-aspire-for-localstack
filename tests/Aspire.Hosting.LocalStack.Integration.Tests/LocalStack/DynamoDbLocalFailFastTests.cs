namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

/// <summary>
/// Guards the DynamoDB Local fail-fast: UseLocalStack() must reject AddAWSDynamoDBLocal
/// because DynamoDB Local and LocalStack's DynamoDB are competing backends and combining
/// them would split DynamoDB state. The test defines its own resources in the integration test AppHost.
/// </summary>
public class DynamoDbLocalFailFastTests
{
    [Test]
    public async Task UseLocalStack_Should_Fail_Fast_When_DynamoDb_Local_Is_Registered(CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        var runtime = await RuntimeTestConfiguration.ForCurrentProcessAsync(cts.Token);

        await using var builder = await runtime.CreateTestAppHostAsync(cts.Token);

        var localStack = builder.AddLocalStack("localstack", awsConfig: null,
            configureContainer: container => runtime.ConfigureContainer(container));
        await runtime.WriteImageReceiptAsync(localStack!.Resource, "fail-fast", runtime.OutputDirectory, cts.Token);
        builder.UseLocalStack(localStack);
        builder.AddAWSDynamoDBLocal("dynamodb-local");

        await using var app = await builder.BuildAsync(cts.Token);

        await Assert.That(async () => await app.StartAsync(cts.Token)).ThrowsExactly<DistributedApplicationException>();
    }
}
