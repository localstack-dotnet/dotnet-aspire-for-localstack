using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

internal static class AzureDockerProcess
{
    internal const string ContainerDotnetRuntimeImage = "mcr.microsoft.com/dotnet/aspnet:10.0";

    /// <summary>
    /// The longest time an app needs to give up on an identity endpoint that nobody serves: the pauses of the identity SDK, and
    /// 30 seconds for the process. The SDK asks six times. Its pauses of 0.8, 1.6, 3.2, 6.4 and 12.8 seconds each vary by up to
    /// 20 percent, so they take 29.8 seconds at most. For a managed identity it overwrites the number of retries that an app
    /// sets, and no environment variable shortens the pauses.
    /// </summary>
    internal static readonly TimeSpan UnreachableIssuerLimit = TimeSpan.FromSeconds(29.8 + 30);

    internal static async Task<ProcessOutput> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in arguments)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        if (environmentVariables is not null)
        {
            foreach (var (key, value) in environmentVariables)
            {
                if (value is null)
                {
                    process.StartInfo.Environment.Remove(key);
                }
                else
                {
                    process.StartInfo.Environment[key] = value;
                }
            }
        }

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var cts = HangGuard.After(timeout ?? TimeSpan.FromSeconds(120), cancellationToken);

        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new ProcessOutput(process.ExitCode, stdout, stderr);
    }

    internal static async Task<int> GetMappedHostPortAsync(string containerId, int containerPort, CancellationToken cancellationToken)
    {
        var output = await DockerCli.RunAsync(["port", containerId, $"{containerPort}/tcp"], cancellationToken).ConfigureAwait(false);
        var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var portSegment = firstLine.Split(':')[^1];
        return int.Parse(portSegment, CultureInfo.InvariantCulture);
    }

    /// <summary>The workload of the same build as this test. Another configuration can hold an older one.</summary>
    internal static string WorkloadOutputDirectory { get; } = TestPaths.Get("WorkloadOutput");

    internal static async Task<string> CreateDecoyAzCliDirectoryAsync(string parentDirectory, string markerFilePath, CancellationToken cancellationToken)
    {
        var binDir = Path.Combine(parentDirectory, "decoy-bin");
        Directory.CreateDirectory(binDir);
        var azPath = Path.Combine(binDir, "az");
        var script = $"#!/usr/bin/env sh\necho invoked >> \"{markerFilePath}\"\nexit 99\n";
        await File.WriteAllTextAsync(azPath, script, cancellationToken).ConfigureAwait(false);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(azPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return binDir;
    }

    internal static async Task WaitUntilAsync(
        Func<CancellationToken, Task<bool>> predicate,
        TimeSpan interval,
        TimeSpan timeout,
        string description,
        CancellationToken cancellationToken)
    {
        using var deadline = HangGuard.After(timeout, cancellationToken);
        using var timer = new PeriodicTimer(interval);
        do
        {
            if (await predicate(deadline.Token).ConfigureAwait(false))
            {
                return;
            }
        }
        while (await timer.WaitForNextTickAsync(deadline.Token).ConfigureAwait(false));

        throw new TimeoutException($"Timed out waiting for {description}.");
    }
}
