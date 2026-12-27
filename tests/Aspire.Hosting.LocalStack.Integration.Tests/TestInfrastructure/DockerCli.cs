using System.Collections.Concurrent;
using System.ComponentModel;
using DockerProcess = System.Diagnostics.Process;
using DockerStart = System.Diagnostics.ProcessStartInfo;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The Docker commands around a test. A cleanup accepts that something is gone already, and reports every other failure.</summary>
internal static class DockerCli
{
    private const string FailedRemovals = "failed removals";

    /// <summary>
    /// Asks for Docker before the fixture of a class starts. Each test would otherwise wait for its own time limit. The tests of the test infrastructure can run without it.
    /// </summary>
    [BeforeEvery(Class)]
    public static async Task CheckDockerAsync(ClassHookContext context, CancellationToken cancellationToken)
    {
        if (context.ClassType.Namespace!.EndsWith(".TestInfrastructure", StringComparison.Ordinal))
        {
            return;
        }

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

    /// <summary>Removes each container whose name contains this text. An empty text would match every container of the machine.</summary>
    internal static Task RemoveContainersAsync(string namePart)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(namePart);
        return RemoveAsync(async token =>
        {
            var ids = await RunAsync(["ps", "--all", "--quiet", "--filter", $"name={namePart}"], token);
            await Task.WhenAll(ids.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(id => RunAsync(["rm", "--force", "--volumes", id], token)));
        });
    }

    /// <summary>With <c>--force</c>, Docker calls a thing that is gone already a success.</summary>
    private static Task RemoveAsync(params string[] arguments) => RemoveAsync(token => RunAsync(arguments, token));

    private static async Task RemoveAsync(Func<CancellationToken, Task> remove)
    {
        using var cleanup = HangGuard.After(TimeSpan.FromSeconds(30));
        try
        {
            await remove(cleanup.Token);
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            TestContext.Current!.StateBag.GetOrAdd(FailedRemovals, static _ => new ConcurrentQueue<Exception>()).Enqueue(failure);
        }
    }

    /// <summary>A removal stands in a <c>finally</c>, where its error would hide the one of the test and end the removals after it. Here both show.</summary>
    [AfterEvery(Test)]
    public static void ReportFailedRemovals(TestContext context)
    {
        if (context.StateBag.TryGetValue<ConcurrentQueue<Exception>>(FailedRemovals, out var failures))
        {
            throw new AggregateException("Docker did not remove everything that this test started.", failures);
        }
    }

    internal static async Task<string> RunAsync(string[] arguments, CancellationToken cancellationToken)
    {
        using var docker = DockerProcess.Start(new DockerStart("docker", arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new InvalidOperationException("Could not start Docker.");
        try
        {
            var output = docker.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = docker.StandardError.ReadToEndAsync(cancellationToken);
            await docker.WaitForExitAsync(cancellationToken);
            var answer = await output;
            var reason = await error;

            if (docker.ExitCode != 0)
            {
                throw new InvalidOperationException($"'docker {arguments[0]}' failed with exit code {docker.ExitCode}: {reason.Trim()}");
            }

            return answer.Trim();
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
