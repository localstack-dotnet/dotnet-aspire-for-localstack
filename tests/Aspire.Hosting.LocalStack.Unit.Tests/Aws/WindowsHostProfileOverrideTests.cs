using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>
/// Lives in the unit suite, which also runs on Windows, because the LocalStack integration suite runs only where Linux
/// containers are available. The AppHost never starts the emulator, so the check needs no container runtime.
/// </summary>
public sealed class WindowsHostProfileOverrideTests
{
    [Test]
    [Timeout(120_000)]
    public async Task Host_Process_Overrides_A_Mixed_Case_Native_Profile_On_Windows(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("This scenario verifies Windows process inheritance.");
        }

        await ProfileOverrideCheck.RunAsync(alias: null, cancellationToken, nativeProfileKey: "aWs_PrOfIlE");
    }
}
