using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.Annotations;

/// <summary>Marks a resource that the bridge auto-wired to the AWS cloud emulator, so a repeated sweep skips it.</summary>
internal sealed record AwsAutoWiredAnnotation(IResource Emulator) : IResourceAnnotation;
