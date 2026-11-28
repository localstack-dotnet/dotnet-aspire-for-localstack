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
var worker = builder.AddExecutable("worker", "worker", ".");
if (!ReferenceEquals(builder.UseLocalStack(null), builder)
    || builder.AddAWSCDKBootstrapCloudFormationTemplateForLocalStack(null) is not null
    || !ReferenceEquals(worker.WithReference((IResourceBuilder<ILocalStackResource>?)null), worker))
{
    return 4;
}

#if CANDIDATE_FLUENT
if (builder.AddLocalStack() is not null || builder.AddLocalStack("named") is not null)
{
    return 5;
}

builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = "true";
builder.Configuration["Aspire:Hosting:LocalStack:Region"] = "eu-central-1";
var containerCalled = false;
var twoArguments = builder.AddLocalStack("two-arguments", null);
var threeArguments = builder.AddLocalStack("three-arguments", null, null);
var positional = builder.AddLocalStack("positional", null, null, _ => containerCalled = true);
var allNull = builder.AddLocalStack("all-null", null, null, null);
if (twoArguments is null || threeArguments is null || positional is null || allNull is null || !containerCalled)
{
    return 6;
}

var parameter = builder.AddParameter("activation", () => "synthetic-consumer-probe", secret: true);
var container = new LocalStackContainerOptions();
if (!ReferenceEquals(container.WithLegacy().WithLegacy(false).WithAuthToken("synthetic").WithAuthToken(parameter), container))
{
    return 7;
}
if (builder.AddLocalStack("new-shape", awsConfig: null, hosting => hosting.WithEnabled(false),
        image => image.WithLegacy().WithAuthToken(parameter)) is not null)
{
    return 8;
}
#endif

await using var app = builder.Build();
Console.WriteLine("ABI_OK");
return 0;
