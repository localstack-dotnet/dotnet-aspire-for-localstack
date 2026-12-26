using System.Diagnostics;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal static class DockerCli
{
    /// <summary>Removes the container with exactly this name, and its anonymous volumes, if it exists.</summary>
    internal static async Task RemoveContainerAsync(string name)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var id = await RunAsync(["ps", "-aq", "--filter", $"name=^/{name}$"], cleanup.Token);

        if (id.Length > 0)
        {
            await RunAsync(["rm", "--force", "--volumes", id], cleanup.Token);
        }
    }

    private static async Task<string> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var command = new ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            command.ArgumentList.Add(arg);
        }
        using var docker = Process.Start(command) ?? throw new InvalidOperationException("Could not start Docker.");
        try
        {
            var output = docker.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = docker.StandardError.ReadToEndAsync(cancellationToken);
            await docker.WaitForExitAsync(cancellationToken);
            var answer = await output;
            await error;

            if (docker.ExitCode != 0)
            {
                throw new InvalidOperationException($"Docker cleanup command '{args[0]}' failed with exit code {docker.ExitCode}.");
            }

            return answer.Trim();
        }
        finally
        {
            if (!docker.HasExited)
            {
                docker.Kill();
                await docker.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
