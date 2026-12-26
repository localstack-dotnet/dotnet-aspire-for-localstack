using System.Globalization;
using Aspire.Hosting.LocalStack.Unit.Tests;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

return args switch
{
    [CdkBootstrapProvisioningProcess.Command, var directory, var status, var changeSet, var failBootstrap] =>
        await CdkBootstrapProvisioningProcess.RunInChildAsync(directory, status.Length == 0 ? null : status, changeSet, bool.Parse(failBootstrap)),
    [CdkBootstrapProvisioningProcess.WarmJsiiPackageCacheCommand] => CdkBootstrapProvisioningProcess.LoadCdkPackagesInChild(),
    [CdkBootstrapChildDiagnosticsTests.Command, var exitCode] =>
        await CdkBootstrapChildDiagnosticsTests.EmitUntrustedOutputAsync(int.Parse(exitCode, CultureInfo.InvariantCulture)),
    [CdkBootstrapChildEnvironmentTests.Command] => CdkBootstrapChildEnvironmentTests.VerifyProvisioningChildEnvironment(),
    [AwsProfileCheckTests.Command, var emulator] => await AwsProfileCheckTests.StartInChildAsync(emulator),
    [EmulatorAwsFilesTests.Command, var root, var self, var other] => await EmulatorAwsFilesTests.WriteInChildAsync(root, self, other),
    _ => await MicrosoftTestingPlatformApplication.RunAsync(args),
};
