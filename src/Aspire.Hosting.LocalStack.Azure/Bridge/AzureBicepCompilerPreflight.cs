using System.Diagnostics;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

internal enum AzureBicepCompilerKind
{
    StandaloneBicep,
    AzureCliBicep,
}

internal readonly record struct AzureBicepCompilerChoice(AzureBicepCompilerKind Kind, string ExecutablePath);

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

    internal AzureBicepCompilerPreflight()
        : this(FindExecutableOnPath, ProbeAzureCliBicepWithoutInstallAsync)
    {
    }

    internal AzureBicepCompilerPreflight(
        Func<string, string?> findExecutable,
        Func<string, CancellationToken, Task<bool>> probeAzureCliBicepAsync)
    {
        ArgumentNullException.ThrowIfNull(findExecutable);
        ArgumentNullException.ThrowIfNull(probeAzureCliBicepAsync);

        _findExecutable = findExecutable;
        _probeAzureCliBicepAsync = probeAzureCliBicepAsync;
    }

    internal async Task<AzureBicepCompilerChoice> EnsureCompilerAvailableAsync(
        string resourceName,
        string backendDisplayName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendDisplayName);

        var bicepPath = _findExecutable("bicep");
        if (!string.IsNullOrWhiteSpace(bicepPath))
        {
            return new AzureBicepCompilerChoice(AzureBicepCompilerKind.StandaloneBicep, bicepPath);
        }

        var azPath = _findExecutable("az");
        if (string.IsNullOrWhiteSpace(azPath))
        {
            throw new AzureBicepCompilerUnavailableException(
                resourceName,
                backendDisplayName,
                "neither standalone 'bicep' nor 'az' was found on PATH; install standalone Bicep or an already-configured Azure CLI Bicep compiler");
        }

        var azHasUsableBicep = await _probeAzureCliBicepAsync(azPath, cancellationToken).ConfigureAwait(false);
        if (!azHasUsableBicep)
        {
            throw new AzureBicepCompilerUnavailableException(
                resourceName,
                backendDisplayName,
                "Azure CLI ('az') was found on PATH, but its Bicep compiler is not already installed; silent installation is disabled");
        }

        return new AzureBicepCompilerChoice(AzureBicepCompilerKind.AzureCliBicep, azPath);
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
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static async Task<bool> ProbeAzureCliBicepWithoutInstallAsync(string azPath, CancellationToken cancellationToken)
    {
        // Route any accidental auto-download attempt to a non-listening loopback discard port so
        // probing whether Azure CLI already has Bicep installed can never silently download tools.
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
        startInfo.Environment["HTTP_PROXY"] = "http://127.0.0.1:9";
        startInfo.Environment["HTTPS_PROXY"] = "http://127.0.0.1:9";
        startInfo.Environment["http_proxy"] = "http://127.0.0.1:9";
        startInfo.Environment["https_proxy"] = "http://127.0.0.1:9";
        startInfo.Environment["NO_PROXY"] = string.Empty;
        startInfo.Environment["no_proxy"] = string.Empty;

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ProbeTimeout);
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
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _ = TryKillProcess(process);
            return false;
        }
        catch (OperationCanceledException)
        {
            _ = TryKillProcess(process);
            throw;
        }
    }

    private static bool TryKillProcess(Process process)
    {
        if (process.HasExited)
        {
            return false;
        }

        try
        {
            process.Kill(entireProcessTree: true);
            return true;
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            return false;
        }
    }
}
