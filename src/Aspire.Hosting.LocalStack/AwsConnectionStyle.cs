namespace Aspire.Hosting.LocalStack;

/// <summary>The one set of settings that points an auto-wired workload at the AWS cloud emulator.</summary>
public enum AwsConnectionStyle
{
    /// <summary>
    /// The <c>LocalStack__*</c> settings that LocalStack.Client reads, plus the emulator's credentials and region.
    /// The default for .NET projects.
    /// </summary>
    LocalStackClient,

    /// <summary>
    /// The standard AWS SDK endpoint, credential and region settings, with LocalStack.Client switched off.
    /// The default for every other workload.
    /// </summary>
    AwsSdk,

    /// <summary>
    /// The emulator's credentials and region without an endpoint, so the workload reaches neither the emulator nor the
    /// real cloud with an identity the AppHost provides.
    /// </summary>
    Contained,
}
