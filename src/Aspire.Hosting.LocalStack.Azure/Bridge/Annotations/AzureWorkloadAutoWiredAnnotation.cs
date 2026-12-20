using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

/// <summary>
/// Marks a workload whose Azure emulator identity callbacks and/or sentinel have been attached.
/// </summary>
internal sealed class AzureWorkloadAutoWiredAnnotation(IAzureEmulatorBackend emulator) : IResourceAnnotation
{
    internal IAzureEmulatorBackend Emulator { get; } = emulator;
}
