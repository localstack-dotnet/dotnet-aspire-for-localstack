using System.Globalization;
using TUnit.Assertions.Exceptions;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

public sealed class CdkBootstrapChildDiagnosticsTests
{
    internal const string Command = "--verify-cdk-bootstrap-diagnostics";
    private const string UntrustedText = "synthetic-bootstrap-child-output";

    [Test]
    [Arguments(11, "BeforeStartTimeout")]
    [Arguments(127, "UnexpectedChildExit")]
    public async Task Parent_Reports_Only_Known_Child_Diagnostics(int exitCode, string expectedLabel)
    {
        var start = CdkBootstrapProvisioningProcess.CreateStartInfo(Command);
        start.ArgumentList.Add(exitCode.ToString(CultureInfo.InvariantCulture));

        var error = await Assert.ThrowsAsync<AssertionException>(
            () => CdkBootstrapProvisioningProcess.AssertSuccessfulExitAsync(start, failBootstrap: false));

        await Assert.That(error!.Message.Contains(UntrustedText, StringComparison.Ordinal))
            .IsFalse().Because("Only known child diagnostics are reported.");
        await Assert.That(error.Message.Contains(expectedLabel, StringComparison.Ordinal))
            .IsTrue().Because("The child exit is reported with a known label.");
    }

    internal static async Task<int> EmitUntrustedOutputAsync(int exitCode)
    {
        await Console.Out.WriteLineAsync(UntrustedText);
        await Console.Error.WriteLineAsync(UntrustedText);
        return exitCode;
    }
}
