using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.Annotations;

/// <summary>The connection style a workload selected for itself; it wins over the emulator option and the type default.</summary>
internal sealed record AwsConnectionStyleAnnotation(AwsConnectionStyle Style) : IResourceAnnotation;
