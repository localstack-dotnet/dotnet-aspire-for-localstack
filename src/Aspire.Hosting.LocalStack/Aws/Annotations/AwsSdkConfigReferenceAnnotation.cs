using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;

namespace Aspire.Hosting.LocalStack.Aws.Annotations;

internal sealed record AwsSdkConfigReferenceAnnotation(IAWSSDKConfig Config) : IResourceAnnotation;
