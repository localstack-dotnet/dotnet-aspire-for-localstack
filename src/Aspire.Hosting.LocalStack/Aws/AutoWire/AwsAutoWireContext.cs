using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <param name="Builder">The AppHost builder.</param>
/// <param name="Emulator">The enabled AWS cloud emulator.</param>
/// <param name="Profiles">Masks AppHost profile selections for host processes and pollers.</param>
/// <param name="Logs">Writes one line per auto-wired workload to that workload's own log.</param>
internal sealed record AwsAutoWireContext(
    IDistributedApplicationBuilder Builder, IAwsEmulatorBackend Emulator, AwsProfileEnvironment Profiles, ResourceLoggerService? Logs = null);
