using Amazon;
using Aspire.Hosting.LocalStack.Container;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.USWest2);

var localstack = builder.AddLocalStack("localstack")
    .WithReference(awsConfig)
    .WithLifetime(ContainerLifetime.Session)
    .WithLogLevel(LocalStackLogLevel.Info);

if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
{
    localstack.WithLegacyRuntime();
}

// Route 1: LocalStack ready-stage init script copied with executable permissions.
// WithBindMount can be used instead on Linux/macOS when the host script is already executable.
// Note: LocalStack's default /_localstack/health endpoint returns HTTP 200 before ready.d finishes.
// Route 2: User-owned one-shot seeder workload with WaitForCompletion ordering.
// Guard on IsEnabled and IsRunMode so the seeder is absent when emulation is off and from publish output.
// A prebuilt container seeder uses WithReference(localstack) instead of WaitFor(localstack) so auto-wiring applies.
if (localstack.Resource.IsEnabled && builder.ExecutionContext.IsRunMode)
{
    var initScriptPath = Path.Combine(builder.AppHostDirectory, "init", "ready.d", "01-verify-email.sh");
    var initScript = (await File.ReadAllTextAsync(initScriptPath).ConfigureAwait(false)).Replace("\r\n", "\n", StringComparison.Ordinal);
    localstack.WithContainerFiles("/etc/localstack/init/ready.d",
    [
        new ContainerFile
        {
            Name = "01-verify-email.sh",
            Contents = initScript,
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                   UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                   UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
        },
    ]);

    var seeder = builder.AddDotnetProject("ses-seeder", "../LocalStack.StartupInit.Seeder/LocalStack.StartupInit.Seeder.csproj")
        .WithArgs("seeder@example.com")
        .WaitFor(localstack);

    builder.AddDotnetProject("ses-consumer", "../LocalStack.StartupInit.Seeder/LocalStack.StartupInit.Seeder.csproj")
        .WithArgs("--check", "seeder@example.com")
        .WaitForCompletion(seeder);
}

await builder.Build().RunAsync().ConfigureAwait(false);
