using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.Annotations;

/// <summary>Marks a workload that references a cloud emulator explicitly.</summary>
internal sealed record CloudEmulatorReferenceAnnotation(IResource Emulator) : IResourceAnnotation;
