using System.Diagnostics;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// The probe workload runs in a process of its own, where the test assembly's guard does not reach. This runs the built probe in
/// its one-shot mode, which sends a request to a host that is neither loopback nor an emulator, and needs no AppHost or Docker.
/// </summary>
public sealed class ProbeEgressGuardTests
{
    [Test]
    [Timeout(60_000)]
    public async Task Probe_Should_Stop_A_Request_To_A_Non_Emulator_Host_Before_Any_Network_Io(CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(TestPaths.Get("ProbeAssemblyPath"));
        start.ArgumentList.Add("--egress-guard-check");
        using var probe = Process.Start(start) ?? throw new InvalidOperationException("Could not start the probe.");

        var output = probe.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = probe.StandardError.ReadToEndAsync(cancellationToken);
        await probe.WaitForExitAsync(cancellationToken);

        var printed = await output;
        await Assert.That(printed).StartsWith("Blocked: Egress guard:");
        var errors = await error;
        await Assert.That(errors).IsEmpty();
        await Assert.That(probe.ExitCode).IsEqualTo(0);
    }
}
