namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

internal sealed record ProcessOutput(int ExitCode, string StandardOutput, string StandardError);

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

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(120));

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

    internal static async Task<string> DockerAsync(
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAsync("docker", arguments, environmentVariables, timeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"docker command failed (exit {result.ExitCode}): {result.StandardError.Trim()} {result.StandardOutput.Trim()}");
        }

        return result.StandardOutput.Trim();
    }

    internal static async Task<int> GetMappedHostPortAsync(string containerId, int containerPort, CancellationToken cancellationToken)
    {
        var output = await DockerAsync(["port", containerId, $"{containerPort}/tcp"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var portSegment = firstLine.Split(':')[^1];
        return int.Parse(portSegment, CultureInfo.InvariantCulture);
    }

    internal static int ReserveEphemeralLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal static string LocateWorkloadOutputDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "LocalStack.slnx")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("Repository root containing LocalStack.slnx was not found.");
        }

        var outputDir = Path.Combine(
            directory.FullName,
            "tests",
            "Aspire.Hosting.LocalStack.Azure.Integration.Workload",
            "bin",
            "Release",
            "net10.0");

        if (!File.Exists(Path.Combine(outputDir, "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll")))
        {
            var debugDir = Path.Combine(
                directory.FullName,
                "tests",
                "Aspire.Hosting.LocalStack.Azure.Integration.Workload",
                "bin",
                "Debug",
                "net10.0");
            if (File.Exists(Path.Combine(debugDir, "Aspire.Hosting.LocalStack.Azure.Integration.Workload.dll")))
            {
                return debugDir;
            }

            throw new FileNotFoundException("Built Azure integration workload assembly was not found.", outputDir);
        }

        return outputDir;
    }

    internal static async Task<string> CreateDecoyAzCliDirectoryAsync(string parentDirectory, string markerFilePath, CancellationToken cancellationToken)
    {
        var binDir = Path.Combine(parentDirectory, "decoy-bin");
        Directory.CreateDirectory(binDir);
        var azPath = Path.Combine(binDir, "az");
        var script = $"#!/usr/bin/env sh\necho invoked >> \"{markerFilePath}\"\nexit 99\n";
        await File.WriteAllTextAsync(azPath, script, cancellationToken).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                azPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        return binDir;
    }

    internal static string CreateSelfSignedWrongCaPem()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=wrong-untrusted-ca", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return cert.ExportCertificatePem();
    }

    internal static async Task WaitUntilAsync(
        Func<CancellationToken, Task<bool>> predicate,
        TimeSpan interval,
        TimeSpan timeout,
        string description,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        if (await predicate(deadline.Token).ConfigureAwait(false))
        {
            return;
        }

        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(deadline.Token).ConfigureAwait(false))
        {
            if (await predicate(deadline.Token).ConfigureAwait(false))
            {
                return;
            }
        }

        throw new TimeoutException($"Timed out waiting for {description}.");
    }

    internal static async Task RemoveContainerQuietlyAsync(string? containerId)
    {
        if (string.IsNullOrWhiteSpace(containerId))
        {
            return;
        }

        _ = await RunAsync("docker", ["rm", "-f", "-v", containerId], timeout: TimeSpan.FromSeconds(30)).ConfigureAwait(false);
    }

    internal static async Task RemoveNetworkQuietlyAsync(string? networkName)
    {
        if (string.IsNullOrWhiteSpace(networkName))
        {
            return;
        }

        _ = await RunAsync("docker", ["network", "rm", networkName], timeout: TimeSpan.FromSeconds(30)).ConfigureAwait(false);
    }
}
