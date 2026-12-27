namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>
/// What only one test of a host may use at a time: the names for <c>[NotInParallel]</c>. A name with a typing error locks nothing.
/// The tests published in 13.6.0 keep their text, so they write the same names as text.
/// </summary>
internal static class TestLocks
{
    /// <summary>The machine that runs the emulators and the AppHosts.</summary>
    internal const string Emulators = "IntegrationTests";
    /// <summary>The variables and files that hold the AWS identity of the test host.</summary>
    internal const string AmbientIdentity = "ambient-identity";
    /// <summary>The Node.js process that runs the AWS CDK for the test host.</summary>
    internal const string Jsii = "Jsii";
    /// <summary>The list of pipeline customizers that every client of the AWS SDK gets.</summary>
    internal const string AwsSdkPipeline = "AwsSdkPipelineCustomizer";
    /// <summary>The list of credential sources that the AWS SDK asks.</summary>
    internal const string AwsSdkCredentials = "AwsSdkCredentialsGenerators";
    /// <summary>The exit code that the test host itself would end with.</summary>
    internal const string ProcessExitCode = "ProcessExitCode";
    /// <summary>The <c>PATH</c> of the test host.</summary>
    internal const string ProcessPath = "ProcessPath";
}
