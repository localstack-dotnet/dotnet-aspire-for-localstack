using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

/// <summary>
/// Marks a workload that explicitly referenced an enabled Azure cloud emulator via <c>WithReference</c>.
/// </summary>
internal sealed class AzureCloudEmulatorReferenceAnnotation(IAzureEmulatorBackend emulator) : IResourceAnnotation
{
    internal IAzureEmulatorBackend Emulator { get; } = emulator;
}
