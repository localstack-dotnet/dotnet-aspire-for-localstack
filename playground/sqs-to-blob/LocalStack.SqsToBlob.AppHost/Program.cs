using Amazon;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.USWest2);

// The declarations of the two emulators are the only lines that depend on a vendor.
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "localstack":
        var localstack = builder.AddLocalStack("localstack").WithReference(awsConfig);

        if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
        {
            localstack.WithLegacyRuntime();
        }

        break;
    case "floci":
        builder.AddFlociForAws("floci").WithReference(awsConfig);
        break;
    case var unknown:
        throw new InvalidOperationException($"Playground:Emulator is '{unknown}'. Use 'localstack' or 'floci'.");
}

switch (builder.Configuration["Playground:AzureEmulator"]?.ToLowerInvariant())
{
    case null or "floci":
        builder.AddFlociForAzure("floci-azure");
        break;
    case "localstack":
        // LocalStack starts a container of its own for each Storage account.
        builder.AddLocalStackForAzure("localstack-azure").WithBindMount("/var/run/docker.sock", "/var/run/docker.sock");
        break;
    case var unknown:
        throw new InvalidOperationException($"Playground:AzureEmulator is '{unknown}'. Use 'floci' or 'localstack'.");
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
