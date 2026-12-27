using System.Diagnostics;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Verifies Bicep compiler availability before local ARM deployment begins, matching Aspire's lookup order
/// (standalone <c>bicep</c> first, then an already-installed Azure CLI Bicep compiler) without silently
/// installing tools or invoking either compiler on disabled or non-Bicep paths.
/// </summary>
internal sealed class AzureBicepCompilerPreflight
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    private readonly Func<string, string?> _findExecutable;
    private readonly Func<string, CancellationToken, Task<bool>> _probeAzureCliBicepAsync;

    internal AzureBicepCompilerPreflight(TimeProvider clock)
        : this(FindExecutableOnPath, (azPath, cancellationToken) => ProbeAzureCliBicepWithoutInstallAsync(azPath, clock, cancellationToken))
    {
    }

    internal AzureBicepCompilerPreflight(
        Func<string, string?> findExecutable,
        Func<string, CancellationToken, Task<bool>> probeAzureCliBicepAsync)
    {
        _findExecutable = findExecutable;
        _probeAzureCliBicepAsync = probeAzureCliBicepAsync;
    }

    internal async Task EnsureCompilerAvailableAsync(string resourceName, string backendDisplayName, CancellationToken cancellationToken)
    {
        if (_findExecutable("bicep") is not null)
        {
            return;
        }

        if (_findExecutable("az") is not { } azPath)
        {
            throw new AzureDeploymentRejectedException(
                $"Cannot deploy '{resourceName}' on {backendDisplayName}: neither standalone 'bicep' nor 'az' was found on PATH; install standalone Bicep or an already-configured Azure CLI Bicep compiler");
        }

        if (!await _probeAzureCliBicepAsync(azPath, cancellationToken).ConfigureAwait(false))
        {
            throw new AzureDeploymentRejectedException(
                $"Cannot deploy '{resourceName}' on {backendDisplayName}: Azure CLI ('az') was found on PATH, but its Bicep compiler is not already installed; silent installation is disabled");
        }
    }

    internal static string? FindExecutableOnPath(string commandName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        return FindExecutableInSearchPath(commandName, pathEnv, OperatingSystem.IsWindows());
    }

    internal static string? FindExecutableInSearchPath(string commandName, string? pathEnv, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(commandName) || string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var extensions = isWindows
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [""];

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');

            if (string.IsNullOrEmpty(dir))
            {
                continue;
            }

            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(dir, commandName + extension);

                if (FileExistsAndIsExecutable(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool FileExistsAndIsExecutable(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            // The same rule as Aspire's, so that both find the same program:
            // https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Shared/PathLookupHelper.cs#L226-L252
            const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & executeBits) != UnixFileMode.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<bool> ProbeAzureCliBicepWithoutInstallAsync(string azPath, TimeProvider clock, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(azPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("bicep");
        startInfo.ArgumentList.Add("version");
        startInfo.Environment["AZURE_BICEP_CHECK_VERSION"] = "false";
        startInfo.Environment["AZURE_CORE_COLLECT_TELEMETRY"] = "no";

        using var process = Process.Start(startInfo);

        if (process is null)
        {
            return false;
        }

        using var limit = new CancellationTokenSource(ProbeTimeout, clock);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            return process.ExitCode == 0
                && !stderr.Contains("Installing Bicep", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            KillIfRunning(process);
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static void KillIfRunning(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }
    }
}
