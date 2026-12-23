#pragma warning disable // SPIKE: throwaway code, not for merging.
var builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<IResource> emulator = builder.Configuration["InventorySpike:Emulator"] == "localstack"
    ? builder.AddLocalStack("localstack").WithLegacyRuntime()
    : builder.AddFlociForAws("floci").WithEnvironment("FLOCI_AUTH_VALIDATE_SIGNATURES", builder.Configuration["InventorySpike:Validate"] ?? "false");

builder.AddDotnetProject("shop", "../InventorySpike.App/InventorySpike.App.csproj")
    .WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:9") // Nothing may leave the machine.
    .WaitFor(emulator)
    .WithHttpCommand("/more", "Create one more queue and a secret");

await builder.Build().RunAsync();
