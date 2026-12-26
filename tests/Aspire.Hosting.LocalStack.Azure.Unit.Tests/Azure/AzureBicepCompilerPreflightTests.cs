using System.Reflection;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureBicepCompilerPreflightTests
{
    [Test]
    public async Task CompilerPreflight_Skips_NonExecutable_Bicep_On_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("Unix execute bits determine whether the Bicep shim is runnable.");
            return;
        }

        var tempDir = Directory.CreateTempSubdirectory("az-compiler-path-");
        try
        {
            var executableDir = tempDir.CreateSubdirectory("bin");
            var nonExecutable = Path.Combine(tempDir.FullName, "bicep");
            var executable = Path.Combine(executableDir.FullName, "bicep");
            await File.WriteAllTextAsync(nonExecutable, "#!/bin/sh\nexit 0\n");
            await File.WriteAllTextAsync(executable, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(nonExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.GroupExecute);
            var searchPath = $"{tempDir.FullName}{Path.PathSeparator}{executableDir.FullName}";

            await Assert.That(AzureBicepCompilerPreflight.FindExecutableInSearchPath("bicep", searchPath, isWindows: false)).IsEqualTo(executable);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    [NotInParallel]
    public async Task CompilerPreflight_Leaves_Proxy_Environment_To_The_Caller()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("This process-boundary test uses a Unix az shim.");
            return;
        }

        const string callerProxy = "http://127.0.0.1:10";
        const string callerNoProxy = "localhost,127.0.0.1";
        var tempDir = Directory.CreateTempSubdirectory("az-compiler-proxy-");
        try
        {
            var az = Path.Combine(tempDir.FullName, "az");
            var marker = Path.Combine(tempDir.FullName, "proxy-check");
            await File.WriteAllTextAsync(az, $"""
                #!/bin/sh
                if [ "$HTTP_PROXY" = "{callerProxy}" ] && [ "$HTTPS_PROXY" = "{callerProxy}" ] &&
                   [ "$http_proxy" = "{callerProxy}" ] && [ "$https_proxy" = "{callerProxy}" ] &&
                   [ "$NO_PROXY" = "{callerNoProxy}" ] && [ "$no_proxy" = "{callerNoProxy}" ]; then
                    echo preserved
                else
                    echo overwritten
                fi > "{marker}"
                """);
            File.SetUnixFileMode(az, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            await RunWithProbeProxyAsync(callerProxy, callerNoProxy, () =>
                CreatePreflightWithSearchPath(tempDir.FullName)
                    .EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));

            var written = await File.ReadAllTextAsync(marker);
            await Assert.That(written.Trim()).IsEqualTo("preserved");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments(null)]
    [Arguments("/usr/bin/az")]
    public async Task CompilerPreflight_Takes_Standalone_Bicep_Without_Calling_Az(string? az)
    {
        var azProbes = 0;
        var preflight = new AzureBicepCompilerPreflight(
            command => command is "bicep" ? "/opt/bicep/bicep" : az,
            (_, _) =>
            {
                Interlocked.Increment(ref azProbes);
                return Task.FromResult(true);
            });

        await preflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);

        await Assert.That(azProbes).IsEqualTo(0);
    }

    [Test]
    [NotInParallel]
    public async Task CompilerPreflight_Already_Usable_AzureCli_Alone_Succeeds_And_Unusable_AzureCli_Fails_Without_Silent_Install()
    {
        var tempDir = Directory.CreateTempSubdirectory("az-compiler-cli-");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // On Windows, exercise the injected probe contract directly.
                var usablePreflight = new AzureBicepCompilerPreflight(
                    cmd => string.Equals(cmd, "az", StringComparison.Ordinal) ? @"C:\tools\az.cmd" : null,
                    (_, _) => Task.FromResult(true));
                await usablePreflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);

                var unusablePreflight = new AzureBicepCompilerPreflight(
                    cmd => string.Equals(cmd, "az", StringComparison.Ordinal) ? @"C:\tools\az.cmd" : null,
                    (_, _) => Task.FromResult(false));
                await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
                    unusablePreflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));
                return;
            }

            const string discardProxy = "http://127.0.0.1:9";
            const string checkProbe = $"""
                #!/bin/sh
                [ "$#" -eq 2 ] && [ "$1" = bicep ] && [ "$2" = version ] &&
                [ "$AZURE_BICEP_CHECK_VERSION" = false ] && [ "$HTTPS_PROXY" = "{discardProxy}" ] || exit 2
                """;

            var usableBinDir = Path.Combine(tempDir.FullName, "usable-bin");
            Directory.CreateDirectory(usableBinDir);
            var usableAzBin = Path.Combine(usableBinDir, "az");
            await File.WriteAllTextAsync(usableAzBin, $"{checkProbe}\necho 'Bicep CLI version'\n");
            File.SetUnixFileMode(usableAzBin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var preflightWithUsableAz = CreatePreflightWithSearchPath(usableBinDir);
            await RunWithProbeProxyAsync(discardProxy, string.Empty, () =>
                preflightWithUsableAz.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));

            // Reject an installation attempt even when the CLI would otherwise report success.
            var unusableBinDir = Path.Combine(tempDir.FullName, "unusable-bin");
            Directory.CreateDirectory(unusableBinDir);
            var unusableAzBin = Path.Combine(unusableBinDir, "az");
            var invoked = Path.Combine(tempDir.FullName, "version-invoked");
            await File.WriteAllTextAsync(unusableAzBin,
                $"{checkProbe}\necho version > \"{invoked}\"\necho 'Installing Bicep CLI...' >&2\nexit 0\n");
            File.SetUnixFileMode(unusableAzBin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var preflightWithUnusableAz = CreatePreflightWithSearchPath(unusableBinDir);
            AzureDeploymentRejectedException? err = null;
            await RunWithProbeProxyAsync(discardProxy, string.Empty, async () =>
                err = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
                    preflightWithUnusableAz.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None)));
            await Assert.That(err!.Message).Contains("storage").And.Contains("Floci Azure").And.Contains("silent installation is disabled");
            var arguments = await File.ReadAllTextAsync(invoked);
            await Assert.That(arguments).IsEqualTo("version\n");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task CompilerPreflight_Neither_Available_Rejects_Before_Deployment()
    {
        var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));

        var ex = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            preflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));

        await Assert.That(ex!.Message)
            .Contains("storage")
            .And.Contains("Floci Azure")
            .And.Contains("neither standalone 'bicep' nor 'az'");
    }

    [Test]
    [NotInParallel(TestLocks.ProcessPath)]
    public async Task CompilerPreflight_Invalid_Template_Fails_With_Standalone_Bicep_And_Never_Retries_With_Az()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("The invalid-template fixture uses Unix executable shims for bicep and az.");
            return;
        }

        var tempDir = Directory.CreateTempSubdirectory("az-compiler-invalid-");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            var binDir = Path.Combine(tempDir.FullName, "bin");
            Directory.CreateDirectory(binDir);
            var bicepCalledMarker = Path.Combine(tempDir.FullName, "bicep.called");
            var azCalledMarker = Path.Combine(tempDir.FullName, "az.called");

            var fakeBicep = Path.Combine(binDir, "bicep");
            await File.WriteAllTextAsync(
                fakeBicep,
                $"#!/bin/sh\necho invoked > \"{bicepCalledMarker}\"\necho 'Error BCP007: invalid template syntax' >&2\nexit 1\n");
            File.SetUnixFileMode(fakeBicep, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var fakeAz = Path.Combine(binDir, "az");
            await File.WriteAllTextAsync(
                fakeAz,
                $"#!/bin/sh\necho invoked > \"{azCalledMarker}\"\necho '{{}}'\nexit 0\n");
            File.SetUnixFileMode(fakeAz, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var invalidBicepFile = Path.Combine(tempDir.FullName, "invalid.bicep");
            await File.WriteAllTextAsync(invalidBicepFile, "resource broken 'Invalid/Type@2020-01-01' = {");

            Environment.SetEnvironmentVariable("PATH", $"{binDir}:{previousPath}");

            // Exercise Aspire's actual stock BicepCliCompiler through DI to prove it never retries with `az`.
            var builder = AzureTestApplicationBuilder.CreateRunBuilder();
            builder.AddAzureStorage("storage");
            builder.AddFlociForAzure("floci-az");
            await using var app = builder.Build();

            var compilerInterface = typeof(ITokenCredentialProvider).Assembly
                .GetType("Aspire.Hosting.Azure.Provisioning.Internal.IBicepCompiler", throwOnError: true)!;
            var compiler = app.Services.GetRequiredService(compilerInterface);
            var compileMethod = compilerInterface.GetMethod("CompileBicepToArmAsync")!;

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                var task = (Task<string>)compileMethod.Invoke(compiler, [invalidBicepFile, CancellationToken.None])!;
                await task;
            });

            await Assert.That(ex!.Message).Contains("Failed to compile bicep file");
            await Assert.That(File.Exists(bicepCalledMarker)).IsTrue();
            await Assert.That(File.Exists(azCalledMarker)).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task CompilerPreflight_Is_Not_Asked_For_A_Resource_Without_Bicep()
    {
        var preflightCalls = 0;
        var preflight = new AzureBicepCompilerPreflight(
            _ =>
            {
                Interlocked.Increment(ref preflightCalls);
                return null;
            },
            (_, _) =>
            {
                Interlocked.Increment(ref preflightCalls);
                return Task.FromResult(false);
            });

        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var container = builder.AddContainer("redis", "redis:7");
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        using var observer = new AzureProvisioningObserver(floci.Resource, preflight);
        await observer.OnBeforeResourceStartedAsync(
            new BeforeResourceStartedEvent(container.Resource, app.Services),
            CancellationToken.None);

        await Assert.That(preflightCalls).IsEqualTo(0);
    }

    private static AzureBicepCompilerPreflight CreatePreflightWithSearchPath(string searchPath)
    {
        var probeMethod = typeof(AzureBicepCompilerPreflight)
            .GetMethod("ProbeAzureCliBicepWithoutInstallAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        return new AzureBicepCompilerPreflight(
            cmd => AzureBicepCompilerPreflight.FindExecutableInSearchPath(cmd, searchPath, OperatingSystem.IsWindows()),
            (azPath, ct) => (Task<bool>)probeMethod.Invoke(null, [azPath, TimeProvider.System, ct])!);
    }

    private static async Task RunWithProbeProxyAsync(string proxy, string noProxy, Func<Task> probe)
    {
        (string Name, string Value)[] settings =
        [
            ("HTTP_PROXY", proxy), ("HTTPS_PROXY", proxy), ("http_proxy", proxy), ("https_proxy", proxy),
            ("NO_PROXY", noProxy), ("no_proxy", noProxy),
        ];
        var previous = settings.Select(setting => (setting.Name, Value: Environment.GetEnvironmentVariable(setting.Name))).ToArray();
        try
        {
            foreach (var (name, value) in settings)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            await probe();
        }
        finally
        {
            foreach (var (name, value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}
