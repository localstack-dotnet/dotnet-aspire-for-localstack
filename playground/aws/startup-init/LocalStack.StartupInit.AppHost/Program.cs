using Amazon;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

var builder = DistributedApplication.CreateBuilder(args);

var awsConfig = builder.AddAWSSDKConfig().WithRegion(RegionEndpoint.USWest2);

// The emulator's declaration is the only part that depends on the vendor. Playground:Emulator selects it.
IResourceBuilder<ContainerResource> emulator;
bool isEnabled;
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "localstack":
        var localstack = builder.AddLocalStack("localstack")
            .WithReference(awsConfig)
            .WithLifetime(ContainerLifetime.Session)
            .WithLogLevel(LogLevel.Information);

        if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
        {
            localstack.WithLegacyRuntime();
        }

        (emulator, isEnabled) = (localstack, localstack.Resource.IsEnabled);
        break;
    case "floci":
        var floci = builder.AddFlociForAws("floci")
            .WithReference(awsConfig)
            .WithLogLevel(LogLevel.Information);

        if (floci.Resource.IsEnabled)
        {
            // The script of route 1 calls the AWS CLI. Of the two images of each Floci version, only this one has it.
            floci.WithImageTag($"{floci.Resource.Annotations.OfType<ContainerImageAnnotation>().Last().Tag}-compat");
        }

        (emulator, isEnabled) = (floci, floci.Resource.IsEnabled);
        break;
    case var unknown:
        throw new InvalidOperationException($"Playground:Emulator is '{unknown}'. Use 'localstack' or 'floci'.");
}

// Route 1: ready-stage init script copied with executable permissions.
// WithBindMount can be used instead on Linux/macOS when the host script is already executable.
// WaitFor(emulator) also waits for the ready-stage scripts to finish successfully. Floci reads the same folder as LocalStack.
// Route 2: User-owned one-shot seeder workload with WaitForCompletion ordering.
// Guard on IsEnabled and IsRunMode so the seeder is absent when emulation is off and from publish output.
// A prebuilt container seeder uses WithReference(emulator) instead of WaitFor(emulator) so auto-wiring applies.
if (isEnabled && builder.ExecutionContext.IsRunMode)
{
    var initScriptPath = Path.Combine(builder.AppHostDirectory, "init", "ready.d", "01-verify-email.sh");
    var initScriptFile = await File.ReadAllTextAsync(initScriptPath).ConfigureAwait(false);
    var initScript = initScriptFile.Replace("\r\n", "\n", StringComparison.Ordinal);
    emulator.WithContainerFiles("/etc/localstack/init/ready.d",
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
        .WaitFor(emulator);

    builder.AddDotnetProject("ses-consumer", "../LocalStack.StartupInit.Seeder/LocalStack.StartupInit.Seeder.csproj")
        .WithArgs("--check", "seeder@example.com")
        .WaitForCompletion(seeder);
}

await builder.Build().RunAsync().ConfigureAwait(false);
