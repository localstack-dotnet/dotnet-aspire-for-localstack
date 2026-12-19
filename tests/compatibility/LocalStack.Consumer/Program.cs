using System.Security.Cryptography;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack;

if (args.Length != 1)
{
    return 2;
}

var loadedAssembly = typeof(LocalStackResource).Assembly.Location;
var loadedHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(loadedAssembly)));
if (!string.Equals(loadedHash, args[0], StringComparison.OrdinalIgnoreCase))
{
    return 3;
}

var builder = DistributedApplication.CreateBuilder([]);

// Disabled by configuration: the entry point still returns a builder.
builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "false";
var disabled = builder.AddLocalStack("disabled");
if (disabled is null || disabled.Resource.IsEnabled)
{
    return 4;
}

var parameter = builder.AddParameter("activation", () => "synthetic-consumer-probe", secret: true);
var enabled = builder.AddLocalStack("enabled", options => options.WithEnabled(true))
    .WithLegacyRuntime()
    .WithAuthToken(parameter)
    .WithDockerSocket();
enabled.WithEagerServices(LocalStackServices.Sqs);
if (!enabled.Resource.IsEnabled)
{
    return 5;
}

var worker = builder.AddExecutable("worker", "worker", ".");
if (!ReferenceEquals(worker.WithReference(enabled), worker) || !ReferenceEquals(worker.WithReference(disabled), worker))
{
    return 6;
}

await using var app = builder.Build();
Console.WriteLine("ABI_OK");
return 0;
