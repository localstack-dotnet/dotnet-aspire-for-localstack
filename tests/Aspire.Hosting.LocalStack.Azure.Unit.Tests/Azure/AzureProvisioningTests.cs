using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Aspire.Hosting.Pipelines;
using Azure;
using Azure.Core;
using Azure.ResourceManager;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureProvisioningTests
{
    [Test]
    public async Task Upstream_Aspire_ArmClientProvider_Seam_Contract_Matches_Pinned_Assembly()
    {
        var azureAssembly = typeof(ITokenCredentialProvider).Assembly;
        var contractType = azureAssembly.GetType(ArmTargetGuard.ArmClientProviderInterfaceName, throwOnError: false);
        var implType = azureAssembly.GetType(ArmTargetGuard.DefaultArmClientProviderTypeName, throwOnError: false);

        await Assert.That(contractType).IsNotNull();
        await Assert.That(implType).IsNotNull();
        await Assert.That(contractType!.IsAssignableFrom(implType)).IsTrue();

        var field = implType!.GetField(ArmTargetGuard.ArmClientOptionsFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        await Assert.That(field).IsNotNull();
        await Assert.That(field!.FieldType).IsEqualTo(typeof(ArmClientOptions));

        // Verify the UnsafeAccessor resolves the real singleton ArmClientOptions before any network call.
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddAzureStorage("storage");
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        var options = ArmTargetGuard.ResolveArmClientOptionsOrThrow(app.Services);
        await Assert.That(options).IsNotNull();
    }

    [Test]
    public async Task ArmTargetGuard_Rejects_Unset_Public_NonHttps_Or_Mismatched_Target_Before_Provisioning()
    {
        var expectedFloci = new Uri("https://127.0.0.1:45123");
        var expectedLocalStack = new Uri("https://azure.localhost.localstack.cloud:45124");

        // Unset Environment would fail open to public management.azure.com.
        var unsetOptions = new ArmClientOptions();
        var unsetEx = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(unsetOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });
        await Assert.That(unsetEx!.Message).Contains("Floci Azure").And.Contains("unset");

        // Public ARM environment must be rejected.
        var publicOptions = new ArmClientOptions { Environment = ArmEnvironment.AzurePublicCloud };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(publicOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Wrong local port must be rejected.
        var wrongPortOptions = new ArmClientOptions { Environment = new ArmEnvironment(new Uri("https://127.0.0.1:49999"), "https://127.0.0.1") };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(wrongPortOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Non-HTTPS endpoint must be rejected.
        var httpOptions = new ArmClientOptions { Environment = new ArmEnvironment(new Uri("http://127.0.0.1:45123"), "http://127.0.0.1") };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(httpOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Matching local HTTPS targets pass for both backends.
        var flociOptions = new ArmClientOptions { Environment = new ArmEnvironment(expectedFloci, "https://127.0.0.1") };
        ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(flociOptions, expectedFloci, "Floci Azure");

        var lsOptions = new ArmClientOptions { Environment = new ArmEnvironment(expectedLocalStack, "https://azure.localhost.localstack.cloud") };
        ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(lsOptions, expectedLocalStack, "LocalStack Azure");
    }

    [Test]
    public async Task FormatSanitizedCause_Q44_Reports_The_Package_Arm_Target_Rejection()
    {
        var expectedEndpoint = new Uri("https://127.0.0.1:45123");
        var options = new ArmClientOptions
        {
            Environment = new ArmEnvironment(new Uri("https://provider-canary.invalid"), "https://provider-canary.invalid"),
        };
        var failure = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(options, expectedEndpoint, "Floci Azure");
            return Task.CompletedTask;
        });

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", failure));

        await Assert.That(cause).IsEqualTo(
            "Floci Azure stopped provisioning because the resolved ARM target does not match the selected local emulator 'https://127.0.0.1:45123'");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FormatSanitizedCause_Q44_Reports_Seam_Drift_Without_Exception_Text(bool typeDrift)
    {
        Exception drift = typeDrift
            ? new TypeLoadException("provider-type-canary")
            : new MissingFieldException("provider-field-canary");

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", drift));

        await Assert.That(cause).IsEqualTo("Aspire ARM client seam '_options' is not usable; provisioning stopped");
    }

    [Test]
    [Arguments(typeof(DllNotFoundException))]
    [Arguments(typeof(EntryPointNotFoundException))]
    [Arguments(typeof(MissingMethodException))]
    public async Task FormatSanitizedCause_Q44_Does_Not_Report_Unrelated_Load_Failures_As_Seam_Drift(Type failureType)
    {
        var failure = (Exception)Activator.CreateInstance(failureType, "provider-load-canary")!;

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", failure));

        await Assert.That(cause).IsEqualTo("InvalidOperationException");
    }

    [Test]
    public async Task LocalDeploymentState_Isolates_Azure_Sections_In_Memory_And_Delegates_Parameters()
    {
        var inner = new RecordingDeploymentStateManager();
        var state = new LocalDeploymentState(inner);

        var azureSection = await state.AcquireSectionAsync("Azure");
        azureSection.Data["ResourceGroup"] = "rg-local";
        await state.SaveSectionAsync(azureSection);

        var deploySection = await state.AcquireSectionAsync("Azure:Deployments:storage");
        deploySection.Data["Checksum"] = "abc123";
        await state.SaveSectionAsync(deploySection);

        var paramSection = await state.AcquireSectionAsync("Parameters:db-password");
        paramSection.Data["Value"] = "persisted-param";
        await state.SaveSectionAsync(paramSection);

        // Inner manager must never see Azure or Azure:Deployments:* reads or writes (Q45).
        await Assert.That(inner.RecordedOperations)
            .IsEquivalentTo(["read:Parameters:db-password", "write:Parameters:db-password"]);

        // Re-reading Azure section returns cloned in-memory data with incremented version.
        var azureReload = await state.AcquireSectionAsync("Azure");
        await Assert.That(azureReload.Version).IsEqualTo(1);
        await Assert.That(azureReload.Data["ResourceGroup"]?.GetValue<string>()).IsEqualTo("rg-local");

        // Stale version fails optimistic concurrency check.
        var staleSection = new DeploymentStateSection("Azure", new JsonObject { ["ResourceGroup"] = "stale" }, version: 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => state.SaveSectionAsync(staleSection));

        // ClearAllStateAsync refuses to wipe persisted non-Azure sections.
        await Assert.ThrowsAsync<NotSupportedException>(() => state.ClearAllStateAsync());
    }

    [Test]
    public async Task CompilerPreflight_Q9_Skips_NonExecutable_Bicep_On_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("Unix execute bits determine whether the Bicep shim is runnable.");
            return;
        }

        var tempDir = Directory.CreateTempSubdirectory("az-q9-path-");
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

            var choice = await CreatePreflightWithSearchPath(searchPath)
                .EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);

            await Assert.That(choice.Kind).IsEqualTo(AzureBicepCompilerKind.StandaloneBicep);
            await Assert.That(choice.ExecutablePath).IsEqualTo(executable);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    [NotInParallel]
    public async Task CompilerPreflight_Q9_Leaves_Proxy_Environment_To_The_Caller()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("This process-boundary test uses a Unix az shim.");
            return;
        }

        const string callerProxy = "http://127.0.0.1:10";
        const string callerNoProxy = "localhost,127.0.0.1";
        var tempDir = Directory.CreateTempSubdirectory("az-q9-proxy-");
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

            var choice = await RunWithProbeProxyAsync(callerProxy, callerNoProxy, () =>
                CreatePreflightWithSearchPath(tempDir.FullName)
                    .EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));

            await Assert.That(choice.ExecutablePath).IsEqualTo(az);
            await Assert.That((await File.ReadAllTextAsync(marker)).Trim()).IsEqualTo("preserved");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments("floci")]
    [Arguments("localstack")]
    public async Task Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order(string backendKind)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        // Declare Azure Storage BEFORE emulator to verify declaration-order independence.
        builder.AddAzureStorage("storage-first");
        if (backendKind == "floci")
        {
            builder.AddFlociForAzure("floci-az");
        }
        else
        {
            builder.AddLocalStackForAzure("ls-az");
        }

        await using var app = builder.Build();
        var credentialProvider = app.Services.GetRequiredService<ITokenCredentialProvider>();
        var stateManager = app.Services.GetRequiredService<IDeploymentStateManager>();

        await Assert.That(credentialProvider).IsTypeOf<AzureSyntheticCredentialProvider>();
        await Assert.That(stateManager).IsTypeOf<LocalDeploymentState>();

        var expectedScope = backendKind == "floci"
            ? "https://127.0.0.1/.default"
            : "https://azure.localhost.localstack.cloud/.default";

        var armToken = await credentialProvider.TokenCredential.GetTokenAsync(new TokenRequestContext([expectedScope]), CancellationToken.None);
        var graphToken = await credentialProvider.TokenCredential.GetTokenAsync(
            new TokenRequestContext([AzureSyntheticCredentialProvider.GraphPrincipalScope]), CancellationToken.None);

        await Assert.That(armToken.Token.Split('.').Length).IsEqualTo(3);
        await Assert.That(graphToken.Token).IsEqualTo(armToken.Token);

        // Decode payload and verify GUID oid + idtyp=app.
        var payloadPart = graphToken.Token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payloadPart = payloadPart.PadRight(payloadPart.Length + ((4 - (payloadPart.Length % 4)) % 4), '=');
        using var payloadDoc = JsonDocument.Parse(Convert.FromBase64String(payloadPart));
        await Assert.That(Guid.TryParse(payloadDoc.RootElement.GetProperty("oid").GetString(), out _)).IsTrue();
        await Assert.That(payloadDoc.RootElement.GetProperty("idtyp").GetString()).IsEqualTo("app");

        // Public ARM scope must be rejected fail-closed.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await credentialProvider.TokenCredential.GetTokenAsync(
                new TokenRequestContext(["https://management.azure.com/.default"]), CancellationToken.None));
    }

    [Test]
    public async Task CompilerPreflight_Q9_Standalone_Only_Selects_Bicep_Without_Calling_Az()
    {
        var azProbes = 0;
        var preflight = new AzureBicepCompilerPreflight(
            cmd => string.Equals(cmd, "bicep", StringComparison.Ordinal) ? "/usr/local/bin/bicep" : null,
            (_, _) =>
            {
                Interlocked.Increment(ref azProbes);
                return Task.FromResult(true);
            });

        var choice = await preflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);

        await Assert.That(choice.Kind).IsEqualTo(AzureBicepCompilerKind.StandaloneBicep);
        await Assert.That(choice.ExecutablePath).IsEqualTo("/usr/local/bin/bicep");
        await Assert.That(azProbes).IsEqualTo(0);
    }

    [Test]
    public async Task CompilerPreflight_Q9_Both_Tools_Present_Prefers_Standalone_Bicep_Without_Calling_Az()
    {
        var azProbes = 0;
        var preflight = new AzureBicepCompilerPreflight(
            cmd => cmd switch
            {
                "bicep" => "/opt/bicep/bicep",
                "az" => "/usr/bin/az",
                _ => null,
            },
            (_, _) =>
            {
                Interlocked.Increment(ref azProbes);
                return Task.FromResult(true);
            });

        var choice = await preflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);

        await Assert.That(choice.Kind).IsEqualTo(AzureBicepCompilerKind.StandaloneBicep);
        await Assert.That(choice.ExecutablePath).IsEqualTo("/opt/bicep/bicep");
        await Assert.That(azProbes).IsEqualTo(0);
    }

    [Test]
    [NotInParallel]
    public async Task CompilerPreflight_Q9_Already_Usable_AzureCli_Alone_Succeeds_And_Unusable_AzureCli_Fails_Without_Silent_Install()
    {
        var tempDir = Directory.CreateTempSubdirectory("az-q9-cli-");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // On Windows, exercise the injected probe contract directly.
                var usablePreflight = new AzureBicepCompilerPreflight(
                    cmd => string.Equals(cmd, "az", StringComparison.Ordinal) ? @"C:\tools\az.cmd" : null,
                    (_, _) => Task.FromResult(true));
                var choice = await usablePreflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None);
                await Assert.That(choice.Kind).IsEqualTo(AzureBicepCompilerKind.AzureCliBicep);

                var unusablePreflight = new AzureBicepCompilerPreflight(
                    cmd => string.Equals(cmd, "az", StringComparison.Ordinal) ? @"C:\tools\az.cmd" : null,
                    (_, _) => Task.FromResult(false));
                await Assert.ThrowsAsync<AzureBicepCompilerUnavailableException>(() =>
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
            var usableChoice = await RunWithProbeProxyAsync(discardProxy, string.Empty, () =>
                preflightWithUsableAz.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));
            await Assert.That(usableChoice.Kind).IsEqualTo(AzureBicepCompilerKind.AzureCliBicep);
            await Assert.That(usableChoice.ExecutablePath).IsEqualTo(usableAzBin);

            // Reject an installation attempt even when the CLI would otherwise report success.
            var unusableBinDir = Path.Combine(tempDir.FullName, "unusable-bin");
            Directory.CreateDirectory(unusableBinDir);
            var unusableAzBin = Path.Combine(unusableBinDir, "az");
            var invoked = Path.Combine(tempDir.FullName, "version-invoked");
            await File.WriteAllTextAsync(unusableAzBin,
                $"{checkProbe}\necho version > \"{invoked}\"\necho 'Installing Bicep CLI...' >&2\nexit 0\n");
            File.SetUnixFileMode(unusableAzBin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var preflightWithUnusableAz = CreatePreflightWithSearchPath(unusableBinDir);
            var err = await RunWithProbeProxyAsync(discardProxy, string.Empty, async () =>
                await Assert.ThrowsAsync<AzureBicepCompilerUnavailableException>(() =>
                    preflightWithUnusableAz.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None)));
            await Assert.That(err!.Message).Contains("storage").And.Contains("Floci Azure").And.Contains("silent installation is disabled");
            await Assert.That(await File.ReadAllTextAsync(invoked)).IsEqualTo("version\n");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task CompilerPreflight_Q9_Neither_Available_Rejects_Before_Deployment()
    {
        var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));

        var ex = await Assert.ThrowsAsync<AzureBicepCompilerUnavailableException>(() =>
            preflight.EnsureCompilerAvailableAsync("storage", "Floci Azure", CancellationToken.None));

        await Assert.That(ex!.Message)
            .Contains("storage")
            .And.Contains("Floci Azure")
            .And.Contains("neither standalone 'bicep' nor 'az'");
    }

    [Test]
    [NotInParallel("ProcessPath")]
    public async Task CompilerPreflight_Q9_Invalid_Template_Fails_With_Standalone_Bicep_And_Never_Retries_With_Az()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("The invalid-template fixture uses Unix executable shims for bicep and az.");
            return;
        }

        var tempDir = Directory.CreateTempSubdirectory("az-q9-invalid-");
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
    public async Task CompilerPreflight_Q9_Disabled_And_NonBicep_Paths_Never_Invoke_Compiler()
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

        // Case 1: disabled emulator -> observer resolves null enabled backend and skips preflight.
        var disabledBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        var disabledStorage = disabledBuilder.AddAzureStorage("storage");
        disabledBuilder.AddFlociForAzure("floci-disabled", options => options.WithEnabled(false));
        await using var disabledApp = disabledBuilder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(disabledApp);

        using var disabledObserver = new AzureProvisioningObserver(() => null, preflight);
        await disabledObserver.OnBeforeResourceStartedAsync(
            new BeforeResourceStartedEvent(disabledStorage.Resource, disabledApp.Services),
            CancellationToken.None);

        // Case 2: enabled emulator + non-Bicep container resource -> observer skips preflight.
        var enabledBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = enabledBuilder.AddFlociForAzure("floci-az");
        var container = enabledBuilder.AddContainer("redis", "redis:7");
        await using var enabledApp = enabledBuilder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(enabledApp);

        using var enabledObserver = new AzureProvisioningObserver(() => floci.Resource, preflight);
        await enabledObserver.OnBeforeResourceStartedAsync(
            new BeforeResourceStartedEvent(container.Resource, enabledApp.Services),
            CancellationToken.None);

        await Assert.That(preflightCalls).IsEqualTo(0);
    }

    [Test]
    public async Task Current_Provisioning_Task_Identity_Is_Distinct_From_Earlier_Completed_Task_AZ8()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var storage = builder.AddAzureStorage("storage-az8");
        var blobs = storage.AddBlobs("blobs");
        builder.AddFlociForAzure("floci-az");

        // Simulate X14b stale completed task + stale output before provisioning assigns the current task.
        var earlierTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        earlierTcs.TrySetResult();
        storage.Resource.Outputs["blobEndpoint"] = "https://stale-before-start.invalid/";
        storage.Resource.ProvisioningTaskCompletionSource = earlierTcs;

        // Replace completed TCS with a fresh incomplete current TCS (matching AzureProvisioningController.cs:1096-1099).
        var currentTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Resource.ProvisioningTaskCompletionSource = currentTcs;

        await Assert.That(ReferenceEquals(earlierTcs, currentTcs)).IsFalse();
        await Assert.That(ReferenceEquals(earlierTcs.Task, currentTcs.Task)).IsFalse();
        await Assert.That(earlierTcs.Task.IsCompletedSuccessfully).IsTrue();
        await Assert.That(currentTcs.Task.IsCompleted).IsFalse();

        // A consumer reading the unmodified typed Blob reference must wait on currentTcs, not earlierTcs.
        var resolveTask = blobs.Resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None).AsTask();
        await Assert.That(resolveTask.IsCompleted).IsFalse();

        storage.Resource.Outputs["blobEndpoint"] = "https://127.0.0.1:41234/flocistorage01";
        currentTcs.TrySetResult();

        var resolvedUri = await resolveTask;
        await Assert.That(resolvedUri).IsEqualTo("https://127.0.0.1:41234/flocistorage01");
    }

    [Test]
    [NotInParallel("ProcessExitCode")]
    public async Task Rejected_Deployment_Sanitizes_Canaries_Stops_Host_And_Preserves_Earlier_Outputs_Q50_Q52_Q53()
    {
        var previousExitCode = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;

            var builder = AzureTestApplicationBuilder.CreateRunBuilder();
            var floci = builder.AddFlociForAzure("floci-az");
            var storage1 = builder.AddAzureStorage("storage-one");
            var storage2 = builder.AddAzureStorage("storage-two");

            var capturedLogs = new ConcurrentQueue<(LogLevel Level, string Message)>();
            builder.Services.AddLogging(logging => logging.AddProvider(new CapturingLoggerProvider(capturedLogs)));

            await using var app = builder.Build();
            await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

            var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
            var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stopReg = lifetime.ApplicationStopping.Register(() => stopObserved.TrySetResult());

            // Earlier resource already succeeded and published outputs (Q52).
            var tcs1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            storage1.Resource.Outputs["blobEndpoint"] = "https://127.0.0.1:41234/storageone";
            storage1.Resource.ProvisioningTaskCompletionSource = tcs1;
            tcs1.TrySetResult();

            var tcs2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            storage2.Resource.ProvisioningTaskCompletionSource = tcs2;

            var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));
            using var observer = new AzureProvisioningObserver(() => floci.Resource, preflight);

            await Assert.ThrowsAsync<AzureBicepCompilerUnavailableException>(() =>
                observer.OnBeforeResourceStartedAsync(
                    new BeforeResourceStartedEvent(storage2.Resource, app.Services),
                    CancellationToken.None));

            var canaryException = new RequestFailedException(
                status: 400,
                message: "Deployment failed: CANARY_MSG_SECRET_111 CANARY_BODY_SECRET_222",
                errorCode: "CANARY_CODE_SECRET_333",
                innerException: null);
            tcs2.TrySetException(new InvalidOperationException("Unable to provision storage-two.", canaryException));

            await stopObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await Assert.That(lifetime.ApplicationStopping.IsCancellationRequested).IsTrue();
            await Assert.That(Environment.ExitCode).IsEqualTo(1);
            await Assert.That(storage1.Resource.Outputs["blobEndpoint"]?.ToString()).IsEqualTo("https://127.0.0.1:41234/storageone");
            await Assert.That(storage2.Resource.Outputs).IsEmpty();

            var errorLogs = capturedLogs.Where(static entry => entry.Level == LogLevel.Error).Select(static entry => entry.Message).ToArray();
            await Assert.That(errorLogs).HasSingleItem();
            await Assert.That(errorLogs[0]).Contains("storage-two").And.Contains("Floci Azure").And.Contains("HTTP 400");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_CODE_SECRET_333");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_MSG_SECRET_111");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_BODY_SECRET_222");
        }
        finally
        {
            Environment.ExitCode = previousExitCode;
        }
    }

    [Test]
    public async Task FormatSanitizedCause_Covers_All_AZ9_Rejection_Categories_And_Cancellation_Does_Not_Reject_Q51()
    {
        var missingCompiler = new AzureBicepCompilerUnavailableException("storage", "Floci Azure", "neither standalone 'bicep' nor 'az' was found");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(missingCompiler))
            .Contains("neither standalone 'bicep' nor 'az'");

        var badOutput = new AzureOutputValidationException("Floci Azure rejected unrecognized public host 'evil.example.com'");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(badOutput))
            .Contains("evil.example.com");

        var invalidTemplate = new InvalidOperationException("Failed to compile bicep file: /tmp/secret.bicep\nBCP007");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(invalidTemplate))
            .IsEqualTo("Bicep template compilation failed");

        // Q51: cancellation during pending deployment does not log a rejection error.
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage-cancel");

        var capturedLogs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.Services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Debug);
            logging.AddProvider(new CapturingLoggerProvider(capturedLogs, message =>
            {
                if (message.Contains("cancellation or host shutdown", StringComparison.Ordinal))
                {
                    cancelObserved.TrySetResult();
                }
            }));
        });

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Resource.ProvisioningTaskCompletionSource = tcs;

        var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));
        using var observer = new AzureProvisioningObserver(() => floci.Resource, preflight);
        await Assert.ThrowsAsync<AzureBicepCompilerUnavailableException>(() =>
            observer.OnBeforeResourceStartedAsync(
                new BeforeResourceStartedEvent(storage.Resource, app.Services),
                CancellationToken.None));

        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.StopApplication();
        await cancelObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(storage.Resource.Outputs).IsEmpty();
        await Assert.That(capturedLogs.Where(static entry => entry.Level == LogLevel.Error)).IsEmpty();
    }

    [Test]
    public async Task AddFlociForAzure_Automatically_Isolates_Adopted_Storage_Child_HealthChecks_Preserving_Azurite_And_User_Checks_AZ7()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var userCheckCalls = 0;
        builder.Services.AddHealthChecks().AddCheck("neighbor-user-check", () =>
        {
            Interlocked.Increment(ref userCheckCalls);
            return HealthCheckResult.Healthy("neighbor-ok");
        });

        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        var adoptedQueues = adoptedStorage.AddQueues("adopted-queues");
        var azuriteStorage = builder.AddAzureStorage("azurite-storage").RunAsEmulator();
        var azuriteBlobs = azuriteStorage.AddBlobs("azurite-blobs");
        builder.AddFlociForAzure("floci-az");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        // Adopted Storage children are automatically replaced with FlociStorageChildHealthCheck (no DefaultAzureCredential).
        var adoptedBlobReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        var adoptedQueueReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedQueues.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.That(adoptedBlobReg.Factory(app.Services)).IsTypeOf<FlociStorageChildHealthCheck>();
        await Assert.That(adoptedQueueReg.Factory(app.Services)).IsTypeOf<FlociStorageChildHealthCheck>();

        // Running the replaced check before Floci endpoint allocation returns Unhealthy cleanly (no DefaultAzureCredential).
        var healthService = app.Services.GetRequiredService<HealthCheckService>();
        var adoptedReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.That(adoptedReport.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(adoptedReport.Entries[$"{adoptedBlobs.Resource.Name}_check"].Description)
            .Contains("floci-az");

        // Neighbor user check remains untouched and healthy.
        var userReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, "neighbor-user-check", StringComparison.Ordinal));
        await Assert.That(userReport.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(userCheckCalls).IsEqualTo(1);

        // Azurite's stock check registration remains untouched (throws uninitialized connection string).
        var azuriteReg = registrations.Single(reg => string.Equals(reg.Name, $"{azuriteBlobs.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(azuriteReg.Factory(app.Services)));
    }

    [Test]
    public async Task AddLocalStackForAzure_Isolates_Adopted_Storage_Child_HealthCheck_Without_DefaultAzureCredential_Fallback()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        builder.AddLocalStackForAzure("ls-az");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var adoptedBlobReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        var check = adoptedBlobReg.Factory(app.Services);
        await Assert.That(check).IsTypeOf<LocalStackAzureUnsupportedHealthCheck>();

        var result = await check.CheckHealthAsync(new HealthCheckContext());
        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("DefaultAzureCredential fallback is blocked");
    }

    [Test]
    public async Task PreOrchestrator_Adopts_Generated_RoleAssignment_Child_While_Still_Rejecting_Standalone_Unadopted_Bicep()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage");
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var generatedRoles = new AzureRoleAssignmentResource(
            "storage-roles",
            storage.Resource,
            ownerResource: null,
            identityResource: null,
            static _ => { });
        model.Resources.Add(generatedRoles);

        var guard = app.Services.GetRequiredService<AzurePreOrchestratorGuard>();
        await guard.StartAsync(CancellationToken.None);

        await Assert.That(generatedRoles.Annotations.OfType<AzureAdoptedResourceAnnotation>()
            .Any(annotation => ReferenceEquals(annotation.Emulator, floci.Resource))).IsTrue();

        // Adding a standalone unadopted Bicep resource afterwards must still be rejected (AZ-4).
        model.Resources.Add(new AzureBicepResource("rogue-bicep", templateString: "param location string"));
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => guard.StartAsync(CancellationToken.None));
        await Assert.That(error!.Message).Contains("'rogue-bicep'").And.DoesNotContain("'storage-roles'");
    }

    private static AzureBicepCompilerPreflight CreatePreflightWithSearchPath(string searchPath)
    {
        var probeMethod = typeof(AzureBicepCompilerPreflight)
            .GetMethod("ProbeAzureCliBicepWithoutInstallAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        return new AzureBicepCompilerPreflight(
            cmd => AzureBicepCompilerPreflight.FindExecutableInSearchPath(cmd, searchPath, OperatingSystem.IsWindows()),
            (azPath, ct) => (Task<bool>)probeMethod.Invoke(null, [azPath, ct])!);
    }

    private static async Task<T> RunWithProbeProxyAsync<T>(string proxy, string noProxy, Func<Task<T>> probe)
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

            return await probe();
        }
        finally
        {
            foreach (var (name, value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private sealed class RecordingDeploymentStateManager : IDeploymentStateManager
    {
        private readonly Dictionary<string, DeploymentStateSection> _store = [with(StringComparer.OrdinalIgnoreCase)];
        public List<string> RecordedOperations { get; } = [];
        public string? StateFilePath => "/tmp/unused-state.json";

        public Task<DeploymentStateSection> AcquireSectionAsync(string sectionName, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"read:{sectionName}");
            _store.TryGetValue(sectionName, out var existing);
            return Task.FromResult(new DeploymentStateSection(sectionName, existing?.Data.DeepClone().AsObject(), existing?.Version ?? 0));
        }

        public Task<DeploymentStateSection> AcquireCurrentSectionAsync(string sectionName, CancellationToken cancellationToken = default) =>
            AcquireSectionAsync(sectionName, cancellationToken);

        public Task SaveSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"write:{section.SectionName}");
            section.Version++;
            _store[section.SectionName] = new DeploymentStateSection(section.SectionName, section.Data.DeepClone().AsObject(), section.Version);
            return Task.CompletedTask;
        }

        public Task DeleteSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"delete:{section.SectionName}");
            _store.Remove(section.SectionName);
            return Task.CompletedTask;
        }

        public Task ClearAllStateAsync(CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add("clear-all");
            _store.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLoggerProvider(
        ConcurrentQueue<(LogLevel Level, string Message)> sink,
        Action<string>? onMessage = null) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(sink, onMessage);
        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(
        ConcurrentQueue<(LogLevel Level, string Message)> sink,
        Action<string>? onMessage) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            if (exception is not null)
            {
                message = $"{message} | EX={exception}";
            }

            sink.Enqueue((logLevel, message));
            onMessage?.Invoke(message);
        }
    }
}
