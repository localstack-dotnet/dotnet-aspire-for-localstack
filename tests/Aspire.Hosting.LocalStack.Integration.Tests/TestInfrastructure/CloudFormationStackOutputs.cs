namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Represents CloudFormation stack outputs.
/// </summary>
public sealed class CloudFormationStackOutputs(ResourceEvent resourceEvent)
{
    public string? GetOutput(string outputName) => LocalStackTestHelpers.GetCloudFormationOutput(resourceEvent, outputName);
}
