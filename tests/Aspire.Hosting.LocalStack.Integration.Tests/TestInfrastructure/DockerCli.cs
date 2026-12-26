using System.ComponentModel;
using DockerProcess = System.Diagnostics.Process;
using DockerStart = System.Diagnostics.ProcessStartInfo;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Docker commands around a test. A cleanup accepts that something is gone already, and reports every other failure.</summary>
internal static class DockerCli
{
    /// <summary>Stops the session before the first test. Each test would otherwise wait for its own time limit.</summary>
    [Before(TestSession)]
    public static async Task CheckDockerAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(["version", "--format", "{{.Server.Version}}"], cancellationToken);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException($"These tests start containers, and no Docker engine answers. Start Docker and run them again. {exception.Message}", exception);
        }
    }

    /// <summary>Removes the container with exactly this name or ID, and its anonymous volumes, if it exists.</summary>
    internal static Task RemoveContainerAsync(string container) => RemoveAsync("rm", "--force", "--volumes", container);

    /// <summary>Removes the network with exactly this name, if it exists.</summary>
    internal static Task RemoveNetworkAsync(string network) => RemoveAsync("network", "rm", "--force", network);

    /// <summary>Removes the volume with exactly this name, if it exists.</summary>
    internal static Task RemoveVolumeAsync(string volume) => RemoveAsync("volume", "rm", "--force", volume);

    /// <summary>With <c>--force</c>, Docker calls a thing that is gone already a success.</summary>
    private static async Task RemoveAsync(params string[] arguments)
    {
        using var cleanup = HangGuard.After(TimeSpan.FromSeconds(30));
        await RunAsync(arguments, cleanup.Token);
    }

    private static async Task RunAsync(string[] arguments, CancellationToken cancellationToken)
    {
        using var docker = DockerProcess.Start(new DockerStart("docker", arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new InvalidOperationException("Could not start Docker.");
        try
        {
            var output = docker.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = docker.StandardError.ReadToEndAsync(cancellationToken);
            await docker.WaitForExitAsync(cancellationToken);
            await output;
            var reason = await error;

            if (docker.ExitCode != 0)
            {
                throw new InvalidOperationException($"'docker {string.Join(' ', arguments)}' failed with exit code {docker.ExitCode}: {reason.Trim()}");
            }
        }
        finally
        {
            if (!docker.HasExited)
            {
                docker.Kill(entireProcessTree: true);
                await docker.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
