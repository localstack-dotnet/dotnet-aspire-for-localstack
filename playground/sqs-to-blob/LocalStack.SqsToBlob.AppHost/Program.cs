using Amazon;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.USWest2);

// The declarations of the two emulators are the only lines that depend on a vendor.
if (string.Equals(builder.Configuration["Playground:Emulator"], "floci", StringComparison.OrdinalIgnoreCase))
{
    builder.AddFlociForAws("floci").WithReference(awsConfig);
}
else
{
    var localstack = builder.AddLocalStack("localstack").WithReference(awsConfig);
    if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
    {
        localstack.WithLegacyRuntime();
    }
}

if (string.Equals(builder.Configuration["Playground:AzureEmulator"], "localstack", StringComparison.OrdinalIgnoreCase))
{
    // LocalStack starts a container of its own for each Storage account.
    builder.AddLocalStackForAzure("localstack-azure").WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
}
else
{
    builder.AddFlociForAzure("floci-azure");
}

// From here on, everything is the same with real AWS and real Azure.
var queue = builder.AddAWSCloudFormationTemplate("queue", "queue.template").WithReference(awsConfig);
var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");

builder.AddDotnetProject("archiver", "../LocalStack.SqsToBlob.Archiver/LocalStack.SqsToBlob.Archiver.csproj")
    .WithReference(queue)
    .WithReference(blobs)
    .WithHttpEndpoint()
    .WithHttpCommand("/messages", "Send a message", commandName: "send-message");

await builder.Build().RunAsync().ConfigureAwait(false);
