using static Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk.CdkBootstrapProvisioningProcess;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

public sealed class CdkBootstrapChildEnvironmentTests
{
    internal const string Command = "--verify-cdk-bootstrap-child-environment";
    private const string SyntheticKey = "LOCALSTACK_TEST_SYNTHETIC_PARENT_VARIABLE";
    private const string SyntheticValue = "synthetic-parent-value";

    [Test]
    public async Task Provisioning_Child_Does_Not_Inherit_An_Unrelated_Parent_Variable()
    {
        // The isolated parent owns the variable, so this test host's environment never changes.
        var parent = CreateStartInfo(Command);
        parent.Environment[SyntheticKey] = SyntheticValue;

        await AssertSuccessfulExitAsync(parent, failBootstrap: false);
    }

    internal static int VerifyProvisioningChildEnvironment()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(SyntheticKey), SyntheticValue, StringComparison.Ordinal))
        {
            return (int)ChildResult.SyntheticParentVariableMissing;
        }

        return CreateStartInfo(CdkBootstrapProvisioningProcess.Command).Environment.ContainsKey(SyntheticKey)
            ? (int)ChildResult.SyntheticParentVariableInherited
            : (int)ChildResult.Success;
    }
}
