using Amazon;
using LocalStack.Provisioning.CDK.AppHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

var builder = DistributedApplication.CreateBuilder(args);

// Set up a configuration for the AWS .NET SDK
var awsConfig = builder.AddAWSSDKConfig().WithProfile("default").WithRegion(RegionEndpoint.USWest2);

// The emulator's declaration is the only part that depends on the vendor. Playground:Emulator selects it.
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "localstack":
        var localstack = builder
            .AddLocalStack("localstack")
            .WithReference(awsConfig)
            .WithEnvironment("DEBUG", "1")
            .WithLogLevel(LogLevel.Debug);
        if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
        {
            localstack.WithLegacyRuntime();
        }

        break;
    case "floci":
        builder.AddFlociForAws("floci")
            .WithReference(awsConfig)
            .WithLogLevel(LogLevel.Debug);
        break;
    case var unknown:
        throw new InvalidOperationException($"Playground:Emulator is '{unknown}'. Use 'localstack' or 'floci'.");
}

// The emulator's declaration above auto-wires this CDK stack and adds the CDK bootstrap stack it needs.
var customStack = builder
    .AddAWSCDKStack("custom", scope => new CustomStack(scope, "Aspire-custom"))
    .WithReference(awsConfig);

// Add outputs for all the resources to make them available to the frontend
customStack.AddOutput("BucketName", stack => stack.Bucket.BucketName);
customStack.AddOutput("ChatTopicArn", stack => stack.ChatTopic.TopicArn);
customStack.AddOutput("ChatMessagesQueueUrl", stack => stack.ChatMessagesQueue.QueueUrl);
customStack.AddOutput("ChatMessagesTableName", stack => stack.ChatMessagesTable.TableName);

customStack.WithTag("aws-repo", "integrations-on-dotnet-aspire-for-aws");

// Reference all outputs from the custom stack (similar to CloudFormation approach).
// A project that reads stack outputs receives the LocalStack.Client settings for the emulator.
// Add specific environment variables matching CloudFormation AppHost pattern.
builder.AddDotnetProject("Frontend", "../LocalStack.Provisioning.Frontend/LocalStack.Provisioning.Frontend.csproj")
    .WithExternalHttpEndpoints()
    .WithReference(customStack)
    .WithEnvironment("ChatTopicArnEnv", customStack.GetOutput("ChatTopicArn"))
    .WithEnvironment("ChatMessagesQueueUrlEnv", customStack.GetOutput("ChatMessagesQueueUrl"));

await builder.Build().RunAsync().ConfigureAwait(false);
