using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

/// <summary>
/// Marks an eligible Azure resource as adopted by the selected Azure cloud emulator backend.
/// </summary>
internal sealed class AzureAdoptedResourceAnnotation(IAzureEmulatorBackend emulator) : IResourceAnnotation
{
    internal IAzureEmulatorBackend Emulator { get; } = emulator;
}
