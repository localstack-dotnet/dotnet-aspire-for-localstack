using System.Globalization;
using Aspire.Hosting.LocalStack.Unit.Tests;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

if (args is [CdkBootstrapProvisioningProcess.Command, var directory, var status, var changeSet, var failBootstrap])
{
    return await CdkBootstrapProvisioningProcess.RunInChildAsync(
        directory, status.Length == 0 ? null : status, changeSet, bool.Parse(failBootstrap));
}

if (args is [CdkBootstrapProvisioningProcess.WarmJsiiPackageCacheCommand])
{
    return CdkBootstrapProvisioningProcess.LoadCdkPackagesInChild();
}

if (args is [CdkBootstrapChildDiagnosticsTests.Command, var exitCode])
{
    return await CdkBootstrapChildDiagnosticsTests.EmitUntrustedOutputAsync(int.Parse(exitCode, CultureInfo.InvariantCulture));
}

if (args is [CdkBootstrapChildEnvironmentTests.Command])
{
    return CdkBootstrapChildEnvironmentTests.VerifyProvisioningChildEnvironment();
}

return await MicrosoftTestingPlatformApplication.RunAsync(args);
